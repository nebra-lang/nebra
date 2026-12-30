using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Nebra.PackageManager;

namespace Nebra.Compiler;

/// <summary>
/// The settings the files of a build are read with. The files of an installed package follow the
/// <c>nebra.toml</c> of its author, or the defaults, in everything that decides what they mean, and
/// what is wrong in the code of a package is left to its author as well.
/// </summary>
internal sealed class PackageSettings
{
    private const string CacheKey = "package_settings";

    private readonly Config _project;
    private readonly Dictionary<InstalledPackage, Config> _settings = new(ReferenceEqualityComparer.Instance);
    private readonly List<(string Directory, InstalledPackage Package)> _directories;

    private PackageSettings(Config project, IReadOnlyList<InstalledPackage> packages)
    {
        _project = project;
        _directories = packages.Select(package => (Path.GetFullPath(package.RootPath), package)).ToList();
        Packages = packages;
    }

    /// <summary>The packages installed in the project.</summary>
    public IReadOnlyList<InstalledPackage> Packages { get; }

    /// <summary>The settings of the build <paramref name="cache"/> belongs to, for the project of <paramref name="config"/>.</summary>
    public static PackageSettings Of(Dictionary<string, object> cache, Config config)
    {
        if (cache.TryGetValue(CacheKey, out var cached) && cached is PackageSettings settings) return settings;

        settings = new PackageSettings(config, InstalledPackages.Of(cache, config));
        cache[CacheKey] = settings;
        return settings;
    }

    /// <summary>The installed package <paramref name="file"/> belongs to, or <c>null</c> for one of the project or the compiler.</summary>
    public InstalledPackage? PackageOf(string? file)
    {
        if (_directories.Count == 0 || string.IsNullOrEmpty(file) || !Path.IsPathRooted(file)) return null;

        var path = Path.GetFullPath(file);
        return _directories.Where(entry => SourcePaths.IsInside(path, entry.Directory)).OrderByDescending(entry => entry.Directory.Length).FirstOrDefault().Package;
    }

    /// <summary>The settings <paramref name="file"/> is read with.</summary>
    public Config For(string? file)
    {
        if (PackageOf(file) is not { } package) return _project;
        if (_settings.TryGetValue(package, out var settings)) return settings;

        return _settings[package] = _project.WithLanguageOf(package.Manifest ?? new Config());
    }

    /// <summary>
    /// Whether <paramref name="file"/> is a source of an installed package, which is compiled where
    /// the package is made. An annotation file is compiled together with what it imports.
    /// </summary>
    public bool BringsItsLua(string? file) => !_project.AnnotationFile && PackageOf(file) != null;

    /// <summary>
    /// Whether <paramref name="diagnostic"/> is about code of a package, which the project cannot
    /// repair and does not compile. What keeps the package from giving its types counts all the
    /// same: a syntax error and an import that leads nowhere.
    /// </summary>
    public bool Conceals(Diagnostic diagnostic)
    {
        if (!BringsItsLua(diagnostic.Span.File) || PreparsedFile.IsDeclarationPath(diagnostic.Span.File)) return false;

        var isEssential = diagnostic.Category == DiagnosticCategory.Syntax
            || diagnostic.Code is DiagnosticCode.ErrModuleNotFound or DiagnosticCode.ErrSymbolNotExported or DiagnosticCode.ErrSymbolNotFound;
        return !isEssential || diagnostic.Level != DiagnosticLevel.Error;
    }
}
