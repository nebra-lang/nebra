namespace Nebra.Runtime;

/// <summary>What an entry of a <see cref="DirectoryTree"/> is.</summary>
public enum TreeEntryKind
{
    Directory,
    File,

    /// <summary>A link that is not followed: it leads back to where it was found, or to nothing.</summary>
    Link,
}

/// <summary>A file or directory below the root of a <see cref="DirectoryTree"/>.</summary>
/// <param name="Path">Where it is.</param>
/// <param name="Name">The same from the root of the tree.</param>
/// <param name="Kind">What it is. A link that is followed counts as what it leads to.</param>
public sealed record TreeEntry(string Path, string Name, TreeEntryKind Kind);

/// <summary>
/// Everything in a directory, listed before anybody writes to it. Links are followed, except those
/// that lead back to a directory they are in, which would never come to an end.
/// </summary>
public sealed class DirectoryTree
{
    private const int MostLinks = 64;

    private readonly List<TreeEntry> _entries = [];
    private readonly Func<string, bool> _isSkipped;

    private DirectoryTree(string root, Func<string, bool> isSkipped)
    {
        Root = root;
        _isSkipped = isSkipped;
        Add(root, "", [RealPath(root)]);
    }

    public string Root { get; }

    /// <summary>The files and directories, every directory before what is in it.</summary>
    public IReadOnlyList<TreeEntry> Entries => _entries;

    /// <summary>Lists <paramref name="root"/> without the directories <paramref name="isSkipped"/> names by their path.</summary>
    /// <exception cref="IOException">A directory cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A directory may not be read.</exception>
    public static DirectoryTree Of(string root, Func<string, bool>? isSkipped = null) => new(root, isSkipped ?? (_ => false));

    private void Add(string directory, string name, List<string> ancestors)
    {
        foreach (var path in Directory.GetFiles(directory).Order(StringComparer.Ordinal))
        {
            _entries.Add(new TreeEntry(path, NameIn(name, path), LeadsNowhere(path) ? TreeEntryKind.Link : TreeEntryKind.File));
        }

        foreach (var path in Directory.GetDirectories(directory).Order(StringComparer.Ordinal))
        {
            if (_isSkipped(path)) continue;

            var real = RealPath(path);
            var leadsBack = ancestors.Exists(ancestor => IsInside(ancestor, real));
            _entries.Add(new TreeEntry(path, NameIn(name, path), leadsBack ? TreeEntryKind.Link : TreeEntryKind.Directory));
            if (!leadsBack) Add(path, NameIn(name, path), [.. ancestors, real]);
        }
    }

    /// <summary>Whether <paramref name="file"/> is a link to something that does not exist, or to itself.</summary>
    public static bool LeadsNowhere(string file)
    {
        var link = new FileInfo(file);
        if (link.LinkTarget == null) return false;

        try
        {
            return link.ResolveLinkTarget(returnFinalTarget: true) is not { Exists: true };
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static string NameIn(string directory, string path) => Path.Combine(directory, Path.GetFileName(path));

    /// <summary>
    /// Copies the tree to <paramref name="destination"/>, over files that are there. Links that are
    /// not followed are copied as links.
    /// </summary>
    /// <exception cref="IOException">The destination is in the tree, and not in a directory that was skipped. Nothing was written then.</exception>
    public void CopyTo(string destination)
    {
        RequireOutside(destination);

        Directory.CreateDirectory(destination);
        foreach (var entry in _entries)
        {
            var target = Path.Combine(destination, entry.Name);
            switch (entry.Kind)
            {
                case TreeEntryKind.Directory:
                    Directory.CreateDirectory(target);
                    break;
                case TreeEntryKind.File:
                    File.Copy(entry.Path, target, overwrite: true);
                    break;
                default:
                    CopyLink(entry.Path, target);
                    break;
            }
        }
    }

    /// <summary>
    /// Refuses a destination in the tree, also one that gets there by a link in its path or by one
    /// among the directories it holds already.
    /// </summary>
    private void RequireOutside(string destination)
    {
        var root = RealPath(Root);
        if (IsInside(RealPath(destination), root) && !IsBelowSkipped(Path.GetRelativePath(root, RealPath(destination)))) throw IntoItself(Root, destination);

        foreach (var directory in _entries.Where(entry => entry.Kind == TreeEntryKind.Directory))
        {
            var target = Path.Combine(destination, directory.Name);
            if (Directory.Exists(target) && IsInside(RealPath(target), root)) throw IntoItself(Root, target);
        }
    }

    private bool IsBelowSkipped(string name)
    {
        for (var directory = name; !string.IsNullOrEmpty(directory); directory = Path.GetDirectoryName(directory))
        {
            if (_isSkipped(Path.Combine(Root, directory))) return true;
        }

        return false;
    }

    private static IOException IntoItself(string directory, string destination)
    {
        return new IOException($"the directory '{directory}' cannot be copied into itself, to '{destination}'");
    }

    private static void CopyLink(string source, string target)
    {
        var link = new FileInfo(source).LinkTarget ?? throw new IOException($"'{source}' cannot be read");
        if (new FileInfo(target).LinkTarget != null || File.Exists(target)) File.Delete(target);
        if (Directory.Exists(source)) Directory.CreateSymbolicLink(target, link);
        else File.CreateSymbolicLink(target, link);
    }

    /// <summary>
    /// The absolute path of <paramref name="path"/> without any link in it. The part that does not
    /// exist yet stays as it is written.
    /// </summary>
    public static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        for (var followed = 0; followed < MostLinks; followed++)
        {
            if (WithFirstLinkFollowed(full) is not { } next) break;
            full = next;
        }

        return Path.TrimEndingDirectorySeparator(full);
    }

    private static string? WithFirstLinkFollowed(string path)
    {
        var root = Path.GetPathRoot(path) ?? "";
        var names = path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        for (var index = 0; index < names.Length; index++)
        {
            var parent = current;
            current = Path.Combine(parent, names[index]);
            if (new DirectoryInfo(current).LinkTarget is not { } target) continue;

            return Path.GetFullPath(Path.Combine([parent, target, .. names[(index + 1)..]]));
        }

        return null;
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="directory"/> or lies below it, both without links.</summary>
    public static bool IsInside(string path, string directory)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var root = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        return path.Equals(directory, comparison) || path.StartsWith(root, comparison);
    }
}
