namespace Nebra.PackageManager;

/// <summary>
/// The <c>nebra_modules/</c> directory of a project, as the installer changes it. Whatever is
/// created or deleted here stays inside of the directory: names are checked, and neither the
/// directory itself nor a scope in it may be a link to somewhere else.
/// </summary>
public sealed class ModulesDirectory(string projectDirectory)
{
    private readonly string _path = Path.Combine(projectDirectory, InstalledPackages.ModulesDirName);

    /// <summary>Creates the directory, and refuses one that is a link, since its target belongs to someone else.</summary>
    public void Prepare()
    {
        if (IsLink(_path))
        {
            throw new PackageManagerException(
                $"'{_path}' is a symbolic link; installing would delete and replace files where it points to. Remove the link and install again.");
        }

        Directory.CreateDirectory(_path);
    }

    /// <summary>
    /// The path the package <paramref name="name"/> is linked at. The directory of its scope is
    /// created, and replaces a link of that name.
    /// </summary>
    public string PathFor(string name)
    {
        PackageName.Require(name);
        var slash = name.IndexOf('/');
        if (slash < 0) return Path.Combine(_path, name);

        var scope = Path.Combine(_path, name[..slash]);
        if (IsLink(scope)) Delete(scope);
        Directory.CreateDirectory(scope);
        return Path.Combine(scope, name[(slash + 1)..]);
    }

    /// <summary>Deletes every package that is not named in <paramref name="installed"/>, and scopes left empty.</summary>
    public void Prune(IEnumerable<string> installed)
    {
        var kept = installed.ToHashSet(StringComparer.Ordinal);
        foreach (var entry in Directory.GetFileSystemEntries(_path))
        {
            var name = Path.GetFileName(entry);
            if (name.StartsWith('.') || kept.Contains(name)) continue;

            if (name.StartsWith('@') && Directory.Exists(entry) && !IsLink(entry))
            {
                PruneScope(entry, name, kept);
                continue;
            }

            Delete(entry);
        }
    }

    private static void PruneScope(string scopeDirectory, string scope, HashSet<string> kept)
    {
        foreach (var entry in Directory.GetFileSystemEntries(scopeDirectory))
        {
            if (!kept.Contains($"{scope}/{Path.GetFileName(entry)}")) Delete(entry);
        }

        if (!Directory.EnumerateFileSystemEntries(scopeDirectory).Any()) Directory.Delete(scopeDirectory);
    }

    /// <summary>Deletes a file, a directory, or a link without touching what it points to.</summary>
    internal static void Delete(string path)
    {
        if (IsLink(path))
        {
            if (OperatingSystem.IsWindows() && Directory.Exists(path)) Directory.Delete(path);
            else File.Delete(path);
        }
        else if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        else if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Whether <paramref name="path"/> is a symbolic link or junction, also one whose target is gone.</summary>
    internal static bool IsLink(string path)
    {
        return new FileInfo(path).LinkTarget != null || new DirectoryInfo(path).LinkTarget != null;
    }
}
