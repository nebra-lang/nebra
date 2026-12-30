using System.Text.RegularExpressions;
using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// A Nebra program that says itself what it does. <c>--> text</c> at the end of a line is a line it
/// prints, <c>--!! E2001</c> a diagnostic reported there, <c>--!!5.1,jit: E1012</c> one reported only
/// on these targets. Lines starting with <c>--! </c> at the top are its <c>nebra.toml</c>.
/// </summary>
internal sealed partial class LuaProgram
{
    private readonly string _configuration;
    private readonly List<(string Name, string Source)> _files;
    private readonly string? _output;

    private LuaProgram(string configuration, List<(string Name, string Source)> files, string? output = null)
    {
        _configuration = configuration;
        _files = files;
        _output = output;
    }

    /// <summary>The program in the file <paramref name="path"/>, or in the directory with its <c>main.neb</c> and the modules it imports.</summary>
    public static LuaProgram Load(string path)
    {
        return Create(Directory.Exists(path) ? ReadFiles(path) : [("main.neb", File.ReadAllText(path))]);
    }

    /// <summary>The project in <paramref name="directory"/>, with its own <c>nebra.toml</c>, that prints <paramref name="output"/>.</summary>
    public static LuaProgram LoadProject(string directory, string output) =>
        new(File.ReadAllText(Path.Combine(directory, "nebra.toml")), ReadFiles(Path.Combine(directory, "src")), output);

    /// <summary>The program made of one file with the text <paramref name="source"/>.</summary>
    public static LuaProgram Of(string source) => Create([("main.neb", source)]);

    /// <summary>The program made of <paramref name="files"/>, which starts with <c>main.neb</c>.</summary>
    public static LuaProgram Of(params (string Name, string Source)[] files) => Create([.. files]);

    private static List<(string Name, string Source)> ReadFiles(string directory) =>
        Directory.EnumerateFiles(directory, "*.neb", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(file => (Path.GetRelativePath(directory, file), File.ReadAllText(file))).ToList();

    private static LuaProgram Create(List<(string Name, string Source)> files)
    {
        var header = files.First(file => file.Name == "main.neb").Source.Split('\n').TakeWhile(line => line.StartsWith("--! ", StringComparison.Ordinal));
        return new LuaProgram(string.Join("\n", header.Select(line => line[4..])) + "\n", files);
    }

    /// <summary>
    /// Compiles the program for <paramref name="target"/> as written, with mangling and minified, runs
    /// each and returns what is different from what the program says, or nothing. Diagnostics with the
    /// code <paramref name="ignored"/> may be reported without being announced.
    /// </summary>
    public string Check(string target, string? ignored = null) => Check(["plain", "mangled", "minified"], target, target, ignored);

    /// <summary>The same for the program compiled as written for <paramref name="target"/> and run by the Lua version <paramref name="interpreter"/>.</summary>
    public string CheckOn(string interpreter, string target) => Check(["plain"], target, interpreter, null);

    private string Check(IEnumerable<string> variants, string target, string interpreter, string? ignored)
    {
        var problems = new List<string>();
        foreach (var variant in variants)
        {
            var root = Directory.CreateTempSubdirectory("nebra-program").FullName;
            try
            {
                CheckVariant(target, interpreter, variant, root, ignored, problem => problems.Add($"{variant}: {problem}"));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        return string.Join("\n", problems);
    }

    private void CheckVariant(string target, string interpreter, string variant, string root, string? ignored, Action<string> report)
    {
        var compiler = Compile(target, variant, root);
        var reported = compiler.Diagnostics.Diagnostics.Select(Describe).Where(actual => ignored == null || !actual.StartsWith(ignored, StringComparison.Ordinal)).ToList();
        foreach (var expected in ExpectedDiagnostics(target))
            if (!reported.Remove(reported.Find(actual => actual.StartsWith(expected, StringComparison.Ordinal)) ?? "")) report($"{expected} is not reported");
        foreach (var unexpected in reported) report($"unexpected {unexpected}");
        if (compiler.Diagnostics.HasErrors) return;

        if (LuaInterpreter.Run(ParseTarget(interpreter), root) is not { } output) return;

        var expectedLines = ExpectedOutput().ToList();
        var actualLines = output.TrimEnd('\n').Split('\n').Select(line => line.TrimEnd()).ToList();
        for (var index = 0; index < Math.Max(expectedLines.Count, actualLines.Count); index++)
        {
            var expected = expectedLines.ElementAtOrDefault(index) ?? "nothing";
            var actual = actualLines.ElementAtOrDefault(index) ?? "nothing";
            if (Normalize(expected) == Normalize(actual)) continue;

            report($"line {index + 1} of the output is `{actual}` instead of `{expected}`");
            return;
        }
    }

    /// <summary>
    /// Writes the program and its <c>nebra.toml</c> below <paramref name="root"/> and returns the
    /// configuration with the files the compiler is given; it finds the others itself.
    /// </summary>
    internal (Config Config, List<(string Path, string Source)> Sources) Place(string root)
    {
        var file = Path.Combine(root, "nebra.toml");
        File.WriteAllText(file, _configuration);
        var config = Config.LoadFromFile(file)!;
        var sources = Path.Combine(root, config.Source);
        Directory.CreateDirectory(sources);
        foreach (var (name, source) in _files)
        {
            var path = Path.Combine(IsAnnotation(name) ? root : sources, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, source);
        }

        return (config, _files.Where(entry => !entry.Name.EndsWith(".d.neb", StringComparison.Ordinal) && !IsAnnotation(entry.Name))
            .Select(entry => (Path.Combine(sources, entry.Name), entry.Source)).ToList());
    }

    private NebraCompiler Compile(string target, string variant, string root)
    {
        var (config, files) = Place(root);
        config.Target = ParseTarget(target);
        if (variant == "mangled" && !config.Mangle.Enabled)
            config.Mangle = new MangleSection { Enabled = true, MangleTopLevel = true, KeepFunctionNames = false };
        config.Minify |= variant == "minified";

        var compiler = new NebraCompiler { Config = config };
        foreach (var (path, source) in files) compiler.AddSource(path, source);
        if (!compiler.Compile()) return compiler;

        foreach (var module in compiler.Packages.Values.SelectMany(package => package.Files).Where(module => module.GeneratedLua != null))
        {
            var path = Path.Combine(root, Path.ChangeExtension(Path.GetRelativePath(Path.Combine(root, config.Source), module.Filename!), ".lua"));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, module.GeneratedLua);
        }

        return compiler;
    }

    /// <summary>Whether the file defines an annotation, which belongs beside the sources: the compiler runs it.</summary>
    private static bool IsAnnotation(string name) => name.StartsWith("annotations" + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private IEnumerable<string> ExpectedOutput()
    {
        if (_output != null) return _output.TrimEnd('\n').Split('\n').Select(line => line.TrimEnd());

        return _files.SelectMany(file => file.Source.Split('\n'))
            .Select(line => OutputMarker().Match(line))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value.TrimEnd());
    }

    private IEnumerable<string> ExpectedDiagnostics(string target)
    {
        foreach (var (name, source) in _files)
        {
            var lines = source.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                foreach (Match match in DiagnosticMarker().Matches(lines[index]))
                {
                    if (match.Groups[1].Length > 0 && !match.Groups[1].Value.Split(',').Contains(target)) continue;

                    foreach (var code in match.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        yield return $"{code} in {Path.GetFileName(name)}:{index + 1}:";
                }
            }
        }
    }

    private static string Describe(Diagnostic diagnostic)
    {
        var level = diagnostic.Level == DiagnosticLevel.Error ? "E" : diagnostic.Level == DiagnosticLevel.Warning ? "W" : "I";
        return $"{level}{(int)diagnostic.Code:X4} in {Path.GetFileName(diagnostic.Span.File)}:{diagnostic.Span.StartLn}: {diagnostic.Message}";
    }

    private static LuaVersion ParseTarget(string target) => target switch
    {
        "5.1" => LuaVersion.Lua51,
        "5.2" => LuaVersion.Lua52,
        "5.3" => LuaVersion.Lua53,
        "5.4" => LuaVersion.Lua54,
        "jit" => LuaVersion.LuaJIT,
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, null),
    };

    /// <summary>Lua 5.1, 5.2 and LuaJIT print the number <c>2.0</c> as <c>2</c>, which is no difference in behavior.</summary>
    private static string Normalize(string line) => WholeFloat().Replace(line, "$1");

    [GeneratedRegex(@"--> ?(.*)$")]
    private static partial Regex OutputMarker();

    [GeneratedRegex(@"--!!(?:([\w.,]+):)?((?: [EWI][0-9A-F]{4})+)")]
    private static partial Regex DiagnosticMarker();

    [GeneratedRegex(@"(?<![\d.])(\d+)\.0\b(?!\.)")]
    private static partial Regex WholeFloat();
}
