using System.Runtime.CompilerServices;
using Nebra.Compiler;
using Nebra.Compiler.Passes;
using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// The library in <c>test/library/toolbox</c>, built into a temporary directory, and projects using
/// it: installed either with its sources beside its Lua or as its build output, which holds only Lua
/// and the generated declarations.
/// </summary>
internal sealed class LibraryProject : IDisposable
{
    private const string Loader = """
        package.path = package.path .. ";" .. package.path:gsub("%?%.lua", "?/init.lua")
        package.loaded["engine/core"] = { root = function() return { name = "root" } end }
        local load = require
        function require(name)
            if name == "toolbox" then name = "init" end
            return load((name:gsub("^toolbox/", "")))
        end
        require("program")
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("nebra-library").FullName;
    private readonly string _settings;
    private readonly LuaVersion _target;

    public LibraryProject(string target, bool mangled)
    {
        _settings = $"target = \"{target}\"\n";
        _target = target == "5.1" ? LuaVersion.Lua51 : LuaVersion.Lua54;

        foreach (var file in Directory.EnumerateFiles(Path.Combine(Fixtures(), "toolbox"), "*", SearchOption.AllDirectories))
            Write(Path.Combine("toolbox", Path.GetRelativePath(Path.Combine(Fixtures(), "toolbox"), file)), File.ReadAllText(file));

        var configuration = Path.Combine(_root, "toolbox", "nebra.toml");
        var mangling = mangled ? "[mangle]\nenabled = true\n" : "";
        File.WriteAllText(configuration, _settings + File.ReadAllText(configuration) + mangling);

        Library = Compile("toolbox", Path.Combine("toolbox", "out"));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(_root, "toolbox", "out"), "*.lua", SearchOption.AllDirectories))
            Write(Path.Combine("toolbox", Path.GetRelativePath(Path.Combine(_root, "toolbox", "out"), file)), File.ReadAllText(file));

        Declarations = DeclarationsOf(Library);
        Write(Path.Combine("toolbox", "out", DeclGenPass.FileNameOf(Library.Config)), Declarations);
    }

    public NebraCompiler Library { get; }

    /// <summary>The text of the declaration file generated for the library.</summary>
    public string Declarations { get; }

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(Fixtures(), name));

    public static string DeclarationsOf(NebraCompiler compiler) => (string)compiler.Cache["GeneratedDeclarations"]!;

    /// <summary>Builds the library once more from the same files.</summary>
    public NebraCompiler Rebuild() => Compile("toolbox", "again");

    /// <summary>Compiles <paramref name="program"/> as a project that has the library installed.</summary>
    public NebraCompiler Use(string program, bool fromSource)
    {
        var project = ProjectName(fromSource);
        Write(Path.Combine(project, "nebra.toml"), _settings + "name = \"app\"\nsource = \"src\"\n[sides]\n\"src/**\" = [\"client\"]\n");
        Write(Path.Combine(project, "src", "main.neb"), program);
        Directory.CreateDirectory(Path.Combine(_root, project, "nebra_modules"));
        Directory.CreateSymbolicLink(Path.Combine(_root, project, "nebra_modules", "toolbox"), Path.Combine(_root, "toolbox", fromSource ? "" : "out"));
        return Compile(project, Path.Combine(project, "out"));
    }

    /// <summary>What the program compiled last by <see cref="Use"/> prints, or <c>null</c> without an interpreter for the target.</summary>
    public string? Run(bool fromSource)
    {
        var output = Path.Combine(_root, "toolbox", "out");
        File.Copy(Path.Combine(_root, ProjectName(fromSource), "out", "main.lua"), Path.Combine(output, "program.lua"), true);
        File.WriteAllText(Path.Combine(output, "main.lua"), Loader);
        return LuaInterpreter.Run(_target, output);
    }

    /// <summary>The diagnostics of <paramref name="compiler"/> as text, with the file named by its path in its project.</summary>
    public List<string> Reported(NebraCompiler compiler)
    {
        return compiler.Diagnostics.Diagnostics.Select(diagnostic => Describe(diagnostic, compiler.Config.ProjectRoot)).ToList();
    }

    public void Dispose() => Directory.Delete(_root, true);

    private static string Describe(Diagnostic diagnostic, string root)
    {
        var span = diagnostic.Span;
        return $"{diagnostic.Level} {(int)diagnostic.Code:X4} in {Path.GetRelativePath(root, span.File ?? root)}:{span.StartLn}:{span.StartCol}: {diagnostic.Message}";
    }

    private static string ProjectName(bool fromSource) => fromSource ? "source" : "declarations";

    private static string Fixtures([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../../test/library"));

    private NebraCompiler Compile(string project, string output)
    {
        var config = Config.LoadFromFile(Path.Combine(_root, project, "nebra.toml"))!;
        var compiler = new NebraCompiler { Config = config };
        var sources = Path.Combine(_root, project, config.Source);
        foreach (var file in Directory.EnumerateFiles(sources, "*.neb", SearchOption.AllDirectories).Where(file => !file.EndsWith(".d.neb", StringComparison.Ordinal) == true))
            compiler.AddSource(file, File.ReadAllText(file));
        compiler.Compile();

        foreach (var module in compiler.Packages.Values.SelectMany(package => package.Files).Where(module => module.GeneratedLua != null && module.Filename?.StartsWith(sources + Path.DirectorySeparatorChar, StringComparison.Ordinal) == true))
            Write(Path.Combine(output, Path.ChangeExtension(Path.GetRelativePath(sources, module.Filename!), ".lua")), module.GeneratedLua!);

        return compiler;
    }

    private void Write(string name, string text)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
