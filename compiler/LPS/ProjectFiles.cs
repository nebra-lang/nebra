using Nebra.PackageManager;

namespace Nebra.LPS;

/// <summary>
/// Walks the directories of a project without leaving it. A link to a directory found on the
/// way is not followed: it may point anywhere, up to the root of the filesystem as the
/// <c>dosdevices/z:</c> link of a Wine prefix does. Directories that never hold sources are
/// skipped: hidden ones, <c>nebra_modules</c>, <c>node_modules</c>, and the <c>bin</c> and <c>obj</c>
/// a .NET project next to them builds into.
/// The directory a walk starts at may itself be a link, so an installed package is walked
/// through the link <c>nebra_modules</c> holds for it. Files and directories come in the order
/// of their names, so a build does not depend on how the file system lists them.
/// </summary>
public static class ProjectFiles
{
    public const string ModulesDirectory = InstalledPackages.ModulesDirName;

    private static readonly string[] Skipped = [ModulesDirectory, "node_modules"];
    private static readonly string[] DotnetOutputs = ["bin", "obj"];

    /// <summary><paramref name="root"/> and every directory beneath it the walk enters.</summary>
    public static IEnumerable<string> Directories(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            yield return directory;

            foreach (var child in Children(directory).OrderDescending(StringComparer.Ordinal))
            {
                pending.Push(child);
            }
        }
    }

    /// <summary>The files matching <paramref name="pattern"/> in the directories <see cref="Directories"/> enters.</summary>
    public static IEnumerable<string> Files(string root, string pattern)
    {
        return Directories(root).SelectMany(directory => FilesIn(directory, pattern));
    }

    /// <summary>The files matching <paramref name="pattern"/> in every package installed in <paramref name="modulesDirectory"/>.</summary>
    public static IEnumerable<string> PackageFiles(string modulesDirectory, string pattern)
    {
        return InstalledPackages.PackageDirectories(modulesDirectory).SelectMany(package => Files(package.Directory, pattern));
    }

    private static IEnumerable<string> Children(string directory)
    {
        string[] children;
        try
        {
            children = Directory.GetDirectories(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return children.Where(child => !IsSkipped(child));
    }

    private static bool IsSkipped(string directory)
    {
        var name = Path.GetFileName(directory);
        if (name.StartsWith('.') || Skipped.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;

        try
        {
            return new DirectoryInfo(directory).LinkTarget != null
                   || (DotnetOutputs.Contains(name, StringComparer.OrdinalIgnoreCase) && HasDotnetProject(Path.GetDirectoryName(directory)!));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool HasDotnetProject(string directory)
    {
        return Directory.EnumerateFiles(directory, "*.*proj").Any();
    }

    private static IEnumerable<string> FilesIn(string directory, string pattern)
    {
        try
        {
            return Directory.GetFiles(directory, pattern).Order(StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
