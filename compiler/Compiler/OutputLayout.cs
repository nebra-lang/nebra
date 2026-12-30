using Nebra.Compiler.Passes;
using Nebra.Configuration;
using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>
/// Where the Lua of a build is written. The output directory mirrors <see cref="BaseDirectory"/>,
/// and <c>require</c> looks modules up from what became of the search roots.
/// </summary>
public sealed class OutputLayout
{
    private const string CacheKey = "output_layout";

    private readonly string? _sourceDirectory;
    private readonly IReadOnlyList<string>? _files;
    private readonly string? _projectDirectory;
    private bool _isInPlace;

    private OutputLayout(string baseDirectory, string? sourceDirectory, IReadOnlyList<string>? files = null, string? projectDirectory = null)
    {
        BaseDirectory = baseDirectory;
        _sourceDirectory = sourceDirectory;
        _files = files;
        _projectDirectory = projectDirectory;
    }

    /// <summary>The directory whose files are written, at the same path below the output directory.</summary>
    public string BaseDirectory { get; private set; }

    /// <summary>Whether the output is run by the interpreter that comes with Nebra, whatever the target is.</summary>
    public bool IsRunHere { get; private set; }

    /// <summary>The same layout for a build whose output Nebra runs itself.</summary>
    public OutputLayout RunHere()
    {
        IsRunHere = true;
        return this;
    }

    /// <summary>The directories modules are named from, the first one a file lies in counts.</summary>
    private IEnumerable<string> Roots => _sourceDirectory != null && SourcePaths.IsInside(_sourceDirectory, BaseDirectory)
        ? [_sourceDirectory, BaseDirectory]
        : [BaseDirectory];

    /// <summary>A build of a project, which writes its source directory.</summary>
    public static OutputLayout OfProject(Config config) => new(SourceDirectoryOf(config), SourceDirectoryOf(config));

    /// <summary>
    /// A build of single files: like that of the project when all of them lie in its source directory,
    /// otherwise the deepest directory they share with the files of the project they import.
    /// </summary>
    /// <param name="config">The configuration in use.</param>
    /// <param name="files">The files to build.</param>
    /// <param name="projectDirectory">The directory of the project they belong to, or <c>null</c> for loose files.</param>
    public static OutputLayout OfFiles(Config config, IReadOnlyList<string> files, string? projectDirectory)
    {
        return projectDirectory != null && files.All(file => SourcePaths.IsInside(file, SourceDirectoryOf(config)))
            ? OfProject(config)
            : new OutputLayout(SourcePaths.CommonDirectory(files), null, files, projectDirectory);
    }

    /// <summary>
    /// The sources of a project together with files next to them, such as tests. The modules of the
    /// project keep the names they have in a build of it.
    /// </summary>
    public static OutputLayout OfProjectWith(Config config, IEnumerable<string> files) =>
        new(SourcePaths.CommonDirectory([.. files, Path.Combine(SourceDirectoryOf(config), "main.neb")]), SourceDirectoryOf(config));

    /// <summary>Code that runs where its sources are, without an output: a module is named by its full path.</summary>
    public static OutputLayout InPlace(Config config) => new(SourceDirectoryOf(config), SourceDirectoryOf(config)) { _isInPlace = true };

    /// <summary>The layout of the running build, by default that of its project.</summary>
    internal static OutputLayout Of(PassContext context)
    {
        if (context.Cache.TryGetValue(CacheKey, out var cached) && cached is OutputLayout layout) return layout;

        layout = OfProject(context.Config);
        context.Cache[CacheKey] = layout;
        return layout;
    }

    internal void Use(Dictionary<string, object> cache) => cache[CacheKey] = this;

    /// <summary>Widens a layout of single files to the files they import, once these are known.</summary>
    internal void Include(IEnumerable<string> modules)
    {
        if (_files == null) return;

        BaseDirectory = SourcePaths.CommonDirectory(_files.Concat(modules
            .Where(module => !SourcePaths.IsInstalled(module))
            .Where(module => _projectDirectory == null || SourcePaths.IsInside(module, _projectDirectory))));
    }

    /// <summary>
    /// The path <c>require</c> finds the module in <paramref name="file"/> by, such as
    /// <c>model/entity</c>, or <c>null</c> when the build does not write it.
    /// </summary>
    public string? ModuleOf(string file)
    {
        if (_isInPlace) return SourcePaths.IsInstalled(file) ? null : SourcePaths.WithoutExtension(Path.GetFullPath(file)).Replace('\\', '/');

        return Roots.Select(root => SourcePaths.ModuleBelow(root, file)).FirstOrDefault(module => module != null);
    }

    /// <summary>
    /// Where the Lua of <paramref name="file"/> is written, or <c>null</c> for a file that is not.
    /// What an import pulls in from elsewhere, a dependency's sources below <c>nebra_modules/</c> or
    /// a path from <c>[code] libs</c>, gives types only: its path would lead out of
    /// <paramref name="outputDirectory"/> and back into the dependency.
    /// </summary>
    public string? OutputPathOf(PreparsedFile file, string outputDirectory)
    {
        if (file.GeneratedLua == null || file.IsDeclarationFile) return null;

        return OutputPathOf(string.IsNullOrEmpty(file.Filename) ? Path.Combine(BaseDirectory, "output.neb") : file.Filename, outputDirectory);
    }

    /// <summary>Where the Lua of the source at <paramref name="file"/> is written, or <c>null</c> outside of <see cref="BaseDirectory"/>.</summary>
    public string? OutputPathOf(string file, string outputDirectory) =>
        SourcePaths.ModuleBelow(BaseDirectory, file) is { } module ? Path.GetFullPath(Path.Combine(outputDirectory, module + ".lua")) : null;

    /// <summary>The Lua file of the <c>entry</c> of <paramref name="config"/>, relative to the output directory, or <c>null</c> without one.</summary>
    public static string? EntryOf(Config config) => config.Entry switch
    {
        null or "" => null,
        var entry when entry.EndsWith(".neb", StringComparison.OrdinalIgnoreCase) => Path.ChangeExtension(entry, ".lua"),
        var entry when entry.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) => entry,
        var entry => entry + ".lua",
    };

    /// <summary>What became of <paramref name="directories"/> in <paramref name="outputDirectory"/>, for those that are written.</summary>
    public IEnumerable<string> WrittenTo(string outputDirectory, params IEnumerable<string> directories) => directories
        .Select(Path.GetFullPath)
        .Where(directory => SourcePaths.IsInside(directory, BaseDirectory))
        .Select(directory => Path.GetFullPath(Path.Combine(outputDirectory, Path.GetRelativePath(BaseDirectory, directory))));

    /// <summary>The directories of the output modules are looked up in, in this order.</summary>
    public IEnumerable<string> SearchRoots(string outputDirectory) => WrittenTo(outputDirectory, Roots);

    private static string SourceDirectoryOf(Config config) => Path.GetFullPath(Path.Combine(config.ProjectRoot, config.Source));
}
