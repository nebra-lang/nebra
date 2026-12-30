using Nebra.Compiler.Passes;
using Nebra.PackageManager;

namespace Nebra.Compiler.Declarations;

/// <summary>
/// The names other projects import modules by. A module of this project is found below the name of
/// its package, as the installer puts the package into a directory of that name.
/// </summary>
internal sealed class ModuleNames
{
    private readonly List<(string Directory, string? Package)> _roots = [];
    private readonly string _sourceRoot;

    public ModuleNames(PassContext context)
    {
        var config = context.Config;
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
        var path = Path.GetFullPath(file);
        foreach (var (directory, package) in _roots)
        {
            var relative = Path.GetRelativePath(directory, path);
            if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)) continue;

            var name = WithoutExtension(relative).Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(package)) return name;
            if (name == "init") return package;

            return $"{package}/{(name.EndsWith("/init", StringComparison.Ordinal) ? name[..^"/init".Length] : name)}";
        }

        return null;
    }

    /// <summary>
    /// The name code of this project loads the module in <paramref name="file"/> by: one of its own
    /// by the path below the output directory, any other as <see cref="Of"/> names it.
    /// </summary>
    public string? PathOf(string file)
    {
        var relative = Path.GetRelativePath(_sourceRoot, Path.GetFullPath(file));
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? Of(file) : WithoutExtension(relative).Replace('\\', '/');
    }

    private static string WithoutExtension(string path)
    {
        var extension = IR.PreparsedFile.IsDeclarationPath(path) ? ".d.neb" : Path.GetExtension(path);
        return path[..^extension.Length];
    }
}
