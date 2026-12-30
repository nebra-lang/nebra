using Nebra.Compiler.Passes;
using Nebra.PackageManager;

namespace Nebra.Compiler.Declarations;

/// <summary>
/// The names modules are loaded by: those other projects use, where a module of this project is
/// found below the name of its package, as the installer puts the package into a directory of that
/// name, and those the project itself uses.
/// </summary>
internal sealed class ModuleNames
{
    private readonly List<(string Directory, string? Package)> _roots = [];
    private readonly OutputLayout _layout;
    private readonly string _sourceRoot;
    private readonly string _importPath;

    public ModuleNames(PassContext context)
    {
        var config = context.Config;
        _layout = OutputLayout.Of(context);
        _importPath = config.Code.ImportPath;
        _sourceRoot = Path.GetFullPath(Path.Combine(config.ProjectRoot, config.Source));
        _roots.Add((_sourceRoot, config.Name));

        var installed = context.Cache.TryGetValue(InstalledPackages.CacheKey, out var cached) && cached is IReadOnlyList<InstalledPackage> packages ? packages : [];
        foreach (var package in installed)
        {
            _roots.Add((Path.GetFullPath(Path.Combine(package.RootPath, package.Manifest?.Source ?? ".")), package.InstalledName));
            _roots.Add((Path.GetFullPath(package.RootPath), package.InstalledName));
        }

        _roots.AddRange(config.Code.Libs.Select(library => (Path.GetFullPath(Path.Combine(config.ProjectRoot, library)), (string?)null)));
    }

    /// <summary>
    /// The name of the module in <paramref name="file"/>, or <c>null</c> for a file outside of every
    /// place imports are looked up in. The <c>init</c> module of a directory goes by the name of the
    /// directory, the one of a package by the name of the package.
    /// </summary>
    public string? Of(string file)
    {
        foreach (var (directory, package) in _roots)
        {
            if (SourcePaths.ModuleBelow(directory, file) is not { } name) continue;
            if (string.IsNullOrWhiteSpace(package)) return name;
            if (name == "init") return package;

            return $"{package}/{(name.EndsWith("/init", StringComparison.Ordinal) ? name[..^"/init".Length] : name)}";
        }

        return null;
    }

    /// <summary>
    /// The path this project loads one of its own modules by, or <c>null</c> for any other module:
    /// the path from the output directory, below the name of the package with <c>import_path = "package"</c>.
    /// </summary>
    public string? OwnPathOf(string file)
    {
        if (_layout.ModuleOf(file) is not { } module) return null;

        return _importPath == "package" && SourcePaths.ModuleBelow(_sourceRoot, file) != null ? Of(file) : module;
    }

    /// <summary>The path the module in <paramref name="importer"/> loads the one in <paramref name="file"/> by, or <c>null</c> when it cannot.</summary>
    public string? PathOf(string file, string importer)
    {
        if (_importPath != "relative" || _layout.ModuleOf(file) == null) return OwnPathOf(file) ?? Of(file);

        var path = SourcePaths.WithoutExtension(Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(importer))!, Path.GetFullPath(file))).Replace('\\', '/');
        return path.StartsWith("../", StringComparison.Ordinal) ? path : "./" + path;
    }
}
