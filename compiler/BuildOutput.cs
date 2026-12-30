using Nebra.Compiler;
using Nebra.Compiler.Declarations;
using Nebra.Compiler.Passes;
using Nebra.Configuration;

namespace Nebra;

/// <summary>
/// Everything a build puts into its output directory, known before any of it is written: the Lua of
/// the project's files, the modules they import included, with its source maps, the declarations and
/// the documentation of the project, and its assets.
/// </summary>
internal sealed class BuildOutput
{
    private readonly string _directory;
    private readonly Dictionary<string, string> _generated;
    private readonly AssetPlan _assets;

    private BuildOutput(string directory, Dictionary<string, string> generated, AssetPlan assets, IReadOnlyCollection<string> problems)
    {
        Problems = problems;
        _directory = directory;
        _generated = generated;
        _assets = assets;
    }

    /// <summary>The directory of the output <c>generate_docs</c> puts the documentation into.</summary>
    public const string DocumentationDirectory = "docs";

    /// <summary>What keeps files from being written and assets from being copied, a message for each of them. They are left out.</summary>
    public IReadOnlyCollection<string> Problems { get; }

    /// <summary>The full paths of all files.</summary>
    public HashSet<string> Files => new([.. _generated.Keys, .. _assets.Files], SourcePaths.Comparer);

    /// <summary>
    /// Collects what the successful build of <paramref name="compiler"/> writes to
    /// <paramref name="directory"/>, with the declarations unless <paramref name="declarations"/> is
    /// <c>false</c>, and with the pages of <paramref name="documentation"/>. What
    /// <paramref name="cleaner"/> removes is in the way of nothing.
    /// </summary>
    public static BuildOutput Of(NebraCompiler compiler, string directory, bool declarations = true, OutputCleaner? cleaner = null,
        IReadOnlyDictionary<string, string>? documentation = null)
    {
        var config = compiler.Config;
        var problems = new List<string>();
        var generated = new Dictionary<string, string>(SourcePaths.Comparer);
        foreach (var file in compiler.AllPackages.SelectMany(package => package.Files))
        {
            if (compiler.Layout.OutputPathOf(file, directory) is not { } path) continue;

            generated[path] = file.GeneratedLua!;
            if (config.SourceMaps && file.GeneratedLineSources != null && file.Filename != null)
                generated[path + ".map"] = SourceMapFile.Render(path, file.Filename, file.GeneratedLineSources);
        }

        if (declarations && compiler.Cache.TryGetValue("GeneratedDeclarations", out var declared) && declared is string content)
        {
            var path = Path.GetFullPath(Path.Combine(directory, DeclGenPass.FileNameOf(config)));
            if (HandwrittenDeclarations.Are(path)) problems.Add($"the declarations generated for the project would replace '{Path.GetFileName(path)}', which is written by hand; give the project or the file another name");
            else generated[path] = content;
        }

        foreach (var (page, text) in documentation ?? new Dictionary<string, string>())
            generated[Path.GetFullPath(Path.Combine(directory, DocumentationDirectory, page))] = text;

        var assets = AssetPlan.Of(config, directory, BuildInputs.Of(compiler), generated.Keys, cleaner);
        foreach (var path in assets.Unwritable) generated.Remove(path);
        return new BuildOutput(directory, generated, assets, [.. problems, .. assets.Problems]);
    }

    /// <summary>
    /// Writes the files. One with nothing in it is written as well: a module holding only types
    /// compiles to nothing, and importers load it regardless.
    /// </summary>
    public async Task WriteAsync()
    {
        Directory.CreateDirectory(_directory);
        foreach (var (path, content) in _generated)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content);
        }

        _assets.Copy();
    }

    /// <summary>Remembers in <paramref name="record"/> what was written, so that a later build can remove it.</summary>
    public async Task RecordAsync(BuildRecord record)
    {
        record.Add([.. _generated.Keys, .. _assets.Copies], _assets.Directories);
        if (record.Save() is { } problem)
            await Console.Error.WriteLineAsync($"warning: what this build wrote cannot be recorded, so later ones will leave it alone: {problem}");
    }
}
