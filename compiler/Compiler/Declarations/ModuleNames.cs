using Nebra.Compiler.Passes;
using Nebra.IR;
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
    private readonly string _extension;
    private readonly string _modulesDirectory;

    public ModuleNames(PassContext context)
    {
        var config = context.Config;
        _layout = OutputLayout.Of(context);
        _importPath = config.Code.ImportPath;
        _extension = config.Code.ImportExtension;
        _modulesDirectory = Path.GetFullPath(Path.Combine(config.ProjectRoot, InstalledPackages.ModulesDirName));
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

    /// <summary>The file of the module other projects import by the name of the package alone.</summary>
    public string RootModule => Path.Combine(_sourceRoot, "init.neb");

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
    /// The path the Lua of <paramref name="importer"/> loads the module of <paramref name="import"/> by.
    /// It is the same for every way to write the import, so a module is loaded once.
    /// </summary>
    public string PathOf(ImportStmt import, ResolvedModule? resolved, string importer)
    {
        var name = import.Module.Name.EndsWith(".neb", StringComparison.Ordinal) ? import.Module.Name[..^".neb".Length] : import.Module.Name;
        if (resolved?.DeclareModule is { } declared) return PathOfDeclared(declared.ModuleName.Name);
        if (resolved?.FilePath is not { } file) return name;
        if (OwnPathOf(file) is not { } own) return AsLoaded(name, file);
        if (_importPath != "relative") return own;
        if (import.IsAutomatic) return RelativePathOf(file, importer);

        return _extension.Length > 0 && IsInit(file) && name.Split('/')[^1] != "init" ? name + "/init" : name;
    }

    /// <summary>The path the module a <c>declare module</c> describes as <paramref name="name"/> is loaded by.</summary>
    public string PathOfDeclared(string name) =>
        _extension.Length > 0 && !HasLua(name) && HasLua(name + "/init") ? name + "/init" : name;

    /// <summary>Whether an installed package comes with the Lua <c>require</c> would load for <paramref name="path"/>.</summary>
    public bool ShipsLuaOf(string path) => HasLua(path) || HasLua(path + "/init");

    /// <summary>
    /// The path this project loads one of its own modules by, or <c>null</c> for any other module:
    /// the path from the output directory, below the name of the package with <c>import_path = "package"</c>.
    /// </summary>
    public string? OwnPathOf(string file)
    {
        if (_layout.ModuleOf(file) is not { } module) return null;

        return _importPath == "package" && SourcePaths.ModuleBelow(_sourceRoot, file) != null ? NamedPathOf(file) : module;
    }

    /// <summary>The path the module in <paramref name="importer"/> loads the one in <paramref name="file"/> by, or <c>null</c> when it cannot.</summary>
    public string? PathOf(string file, string importer) =>
        _importPath != "relative" || _layout.ModuleOf(file) == null ? OwnPathOf(file) ?? NamedPathOf(file) : RelativePathOf(file, importer);

    private string? NamedPathOf(string file) => Of(file) is { } name ? AsLoaded(name, file) : null;

    /// <summary>
    /// The path of a module known as <paramref name="name"/>: <c>require</c> finds the <c>init</c> of
    /// a directory by the directory, while a path with an extension has to name the file.
    /// </summary>
    private string AsLoaded(string name, string file)
    {
        if (!IsInit(file) || name == "init") return name;

        var directory = name.EndsWith("/init", StringComparison.Ordinal) ? name[..^"/init".Length] : name;
        return _extension.Length > 0 ? directory + "/init" : directory;
    }

    private static string RelativePathOf(string file, string importer)
    {
        var path = SourcePaths.WithoutExtension(Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(importer))!, Path.GetFullPath(file))).Replace('\\', '/');
        return path.StartsWith("../", StringComparison.Ordinal) ? path : "./" + path;
    }

    private static bool IsInit(string file) => Path.GetFileName(file) is "init.neb" or "init.d.neb";

    private bool HasLua(string module) => File.Exists(Path.Combine(_modulesDirectory, module + ".lua"));
}
