using Nebra.Compiler;
using Nebra.Compiler.Passes;
using Nebra.Configuration;
using Nebra.IR;

namespace Nebra.PackageManager;

/// <summary>
/// A package that has been materialized into <c>nebra_modules/</c> of the current project.
/// Collected by <see cref="Discover"/> and consumed by compiler passes for auto-discovery
/// of types, annotation plugins and module code.
/// </summary>
public sealed record InstalledPackage(string Name, string RootPath, Config? Manifest)
{
    /// <summary>
    /// The name of the package below <c>nebra_modules/</c>, <c>name</c> or <c>@scope/name</c>, which
    /// imports address it by. Differs from <see cref="Name"/> when the project declares it under another.
    /// </summary>
    public string InstalledName { get; init; } = Name;

    /// <summary>
    /// The package's own build output directory, as named by its manifest, or <c>null</c> when
    /// the package ships no manifest. Declaration files under it are generated from the package's
    /// own sources, so consuming them alongside those sources declares everything twice.
    /// </summary>
    public string? OutputRoot
    {
        get
        {
            if (Manifest is null || string.IsNullOrWhiteSpace(Manifest.Output)) return null;
            return Path.GetFullPath(Path.Combine(RootPath, Manifest.Output));
        }
    }

    /// <summary>
    /// Whether <paramref name="file"/> is a declaration file the package's own build generated,
    /// which restates what its sources declare. A package that ships without its sources has
    /// nothing but the generated declarations, so there none counts as a repetition.
    /// </summary>
    public bool RepeatsItsSources(string file)
    {
        if (OutputRoot is not { } output) return false;

        var root = Path.GetFullPath(RootPath);
        var path = Path.GetFullPath(file);
        var isGenerated = Path.GetRelativePath(root, output) == "."
            ? SourcePaths.IsSame(path, Path.Combine(root, DeclGenPass.FileNameOf(Manifest!)))
            : SourcePaths.IsInside(path, output);
        return isGenerated && HasSources();
    }

    /// <summary>
    /// Whether <paramref name="file"/> goes by the name a build gives the declarations it generates for
    /// the package, and lies where the package keeps its output: in its root or in the directory of its manifest.
    /// </summary>
    public bool IsGeneratedDeclaration(string file)
    {
        var path = Path.GetFullPath(file);
        return SourcePaths.Comparer.Equals(Path.GetFileName(path), DeclGenPass.FileNameOf(Manifest ?? new Config { Name = InstalledName }))
            && (SourcePaths.IsSame(Path.GetDirectoryName(path)!, RootPath) || OutputRoot is { } output && SourcePaths.IsSame(Path.GetDirectoryName(path)!, output));
    }

    /// <summary>Whether the file at <paramref name="path"/> is part of the package.</summary>
    public bool Holds(string path)
    {
        return Path.GetFullPath(path).StartsWith(Path.GetFullPath(RootPath) + Path.DirectorySeparatorChar, SourcePaths.Comparison);
    }

    private bool HasSources()
    {
        var source = Path.GetFullPath(Path.Combine(RootPath, Manifest?.Source ?? "."));
        return Directory.Exists(source) && InstalledPackages.EnumerateFilesSafely(source, "*.neb")
            .Any(file => !PreparsedFile.IsDeclarationPath(file) && !(Manifest != null && ProjectSources.IsForAnnotations(Manifest, RootPath, file)));
    }

    /// <summary>
    /// The directories under the package root that should be scanned for annotation plugins.
    /// Empty means the package root itself.
    /// </summary>
    public IReadOnlyList<string> AnnotationRoots
    {
        get
        {
            if (Manifest is null) return [];
            return Manifest.Annotations
                .Select(entry => Path.IsPathRooted(entry) ? entry : Path.Combine(RootPath, entry))
                .ToList();
        }
    }
}

public static class InstalledPackages
{
    public const string CacheKey = "installed_packages";
    public const string ModulesDirName = "nebra_modules";

    /// <summary>
    /// Recursively enumerates files under <paramref name="root"/> without descending into a
    /// nested <c>nebra_modules/</c> or following a directory symlink.
    /// </summary>
    /// <remarks>
    /// A <c>file:</c> dependency is linked in as a symlink, so a package checkout that itself
    /// contains an installed copy of the consumer forms a cycle: walking it with
    /// <see cref="SearchOption.AllDirectories"/> never terminates. A dependency's own
    /// <c>nebra_modules/</c> is not the consumer's to read either - the installer flattens every
    /// transitive package into the consumer's own tree - so skipping it is what the resolver
    /// wants regardless of symlinks.
    /// </remarks>
    public static IEnumerable<string> EnumerateFilesSafely(string root, string pattern)
    {
        var visited = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<(string Directory, string Target)>();
        pending.Push((root, TargetOf(root, Path.GetFullPath(root))));

        while (pending.Count > 0)
        {
            var (directory, target) = pending.Pop();
            if (!visited.Add(target)) continue;

            string[] files;
            try { files = Directory.GetFiles(directory, pattern); }
            catch { continue; }
            foreach (var file in files.Order(StringComparer.Ordinal)) yield return file;

            string[] children;
            try { children = Directory.GetDirectories(directory); }
            catch { continue; }

            foreach (var child in children.OrderDescending(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(child);
                if (string.Equals(name, ModulesDirName, StringComparison.OrdinalIgnoreCase)) continue;
                pending.Push((child, TargetOf(child, Path.Combine(target, name))));
            }
        }
    }

    /// <summary>Where <paramref name="directory"/> leads when it is a link, and <paramref name="own"/> otherwise.</summary>
    private static string TargetOf(string directory, string own)
    {
        try { return new DirectoryInfo(directory).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? own; }
        catch (IOException) { return own; }
    }

    /// <summary>
    /// The directories of the packages in <paramref name="modulesDirectory"/> with the names they
    /// are installed under. The packages of a scope lie one level deeper, in <c>@scope/</c>.
    /// </summary>
    public static IEnumerable<(string Name, string Directory)> PackageDirectories(string modulesDirectory)
    {
        foreach (var entry in ChildDirectories(modulesDirectory))
        {
            var name = Path.GetFileName(entry);
            if (!name.StartsWith('@'))
            {
                yield return (name, entry);
                continue;
            }

            foreach (var scoped in ChildDirectories(entry))
            {
                yield return ($"{name}/{Path.GetFileName(scoped)}", scoped);
            }
        }
    }

    private static IEnumerable<string> ChildDirectories(string directory)
    {
        try
        {
            return Directory.GetDirectories(directory).Where(child => !Path.GetFileName(child).StartsWith('.')).Order(StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The packages installed in the project of <paramref name="config"/>, read once for the build <paramref name="cache"/> belongs to.</summary>
    public static IReadOnlyList<InstalledPackage> Of(Dictionary<string, object> cache, Config config)
    {
        if (cache.TryGetValue(CacheKey, out var cached) && cached is IReadOnlyList<InstalledPackage> packages) return packages;

        packages = Discover(config.ProjectRoot);
        cache[CacheKey] = packages;
        return packages;
    }

    /// <summary>
    /// Returns one <see cref="InstalledPackage"/> per package in the <c>nebra_modules/</c> under
    /// <paramref name="projectDir"/>. Reads each package's <c>nebra.toml</c> when present; falls
    /// back to the name it is installed under.
    /// </summary>
    public static List<InstalledPackage> Discover(string projectDir)
    {
        var result = new List<InstalledPackage>();
        foreach (var (installedName, directory) in PackageDirectories(Path.Combine(projectDir, ModulesDirName)))
        {
            var manifest = PackageManifest.TryLoad(directory);
            var name = string.IsNullOrWhiteSpace(manifest?.Name) ? installedName : manifest.Name;
            result.Add(new InstalledPackage(name, directory, manifest) { InstalledName = installedName });
        }

        return result;
    }
}
