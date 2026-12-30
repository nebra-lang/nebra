using Nebra.LPS;

namespace Nebra;

/// <summary>
/// The source files of a directory at one moment, to find out what has changed since. Events of
/// the file system only tell that something happened: a directory moved into the tree arrives as a
/// single event that does not name the files in it.
/// </summary>
internal sealed class SourceSnapshot
{
    private readonly string _directory;
    private readonly Dictionary<string, (DateTime Written, long Length)> _files = [];

    public SourceSnapshot(string directory)
    {
        _directory = directory;
        foreach (var path in ProjectFiles.Files(directory, "*.neb"))
        {
            var file = new FileInfo(path);
            if (file.Exists) _files[path] = (file.LastWriteTimeUtc, file.Length);
        }
    }

    /// <summary>The paths of the files that existed in <paramref name="earlier"/> and are gone, relative to the directory.</summary>
    public IEnumerable<string> RemovedSince(SourceSnapshot earlier) =>
        earlier._files.Keys.Where(path => !_files.ContainsKey(path)).Select(Relative);

    /// <summary>
    /// Describes what is different from <paramref name="earlier"/>, such as <c>main.neb changed</c>,
    /// or returns <c>null</c> when nothing is.
    /// </summary>
    public string? ChangesSince(SourceSnapshot earlier)
    {
        var changes = _files
            .Where(file => !earlier._files.TryGetValue(file.Key, out var before) || before != file.Value)
            .Select(file => Relative(file.Key) + (earlier._files.ContainsKey(file.Key) ? " changed" : " created"))
            .Concat(RemovedSince(earlier).Select(path => path + " deleted"))
            .Order(StringComparer.Ordinal)
            .ToList();

        return changes.Count switch
        {
            0 => null,
            1 => changes[0],
            _ => $"{changes[0]} and {changes.Count - 1} more",
        };
    }

    private string Relative(string path) => Path.GetRelativePath(_directory, path).Replace('\\', '/');
}
