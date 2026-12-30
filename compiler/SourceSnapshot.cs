using Nebra.LPS;

namespace Nebra;

/// <summary>
/// The <c>nebra.toml</c> and the source files of a project at one moment, to find out what has
/// changed since. Events of the file system only tell that something happened: a directory moved
/// into the tree arrives as a single event that does not name the files in it.
/// </summary>
internal sealed class SourceSnapshot
{
    private readonly (DateTime Written, long Length)? _configuration;
    private readonly Dictionary<string, (DateTime Written, long Length)> _files = new(StringComparer.Ordinal);

    /// <summary>Looks at the project now.</summary>
    /// <exception cref="UnauthorizedAccessException">A directory may not be read, so nobody knows what is in it.</exception>
    public SourceSnapshot(string configurationPath, string sourceDirectory)
    {
        _configuration = StateOf(configurationPath);
        HasSourceDirectory = Directory.Exists(sourceDirectory);
        if (!HasSourceDirectory) return;

        foreach (var path in ProjectFiles.Files(sourceDirectory, "*.neb", mustBeReadable: true))
        {
            if (StateOf(path) is { } state) _files[Path.GetRelativePath(sourceDirectory, path).Replace('\\', '/')] = state;
        }
    }

    public bool HasConfiguration => _configuration != null;

    public bool HasSourceDirectory { get; }

    /// <summary>The source files, relative to the source directory.</summary>
    public IEnumerable<string> Files => _files.Keys;

    /// <summary>
    /// Describes what is different from <paramref name="earlier"/>, such as <c>main.neb changed</c>,
    /// or returns <c>null</c> when nothing is.
    /// </summary>
    public string? ChangesSince(SourceSnapshot earlier)
    {
        if (_configuration != earlier._configuration) return "nebra.toml " + ChangeOf(earlier.HasConfiguration, HasConfiguration);
        if (HasSourceDirectory != earlier.HasSourceDirectory) return "the source directory was " + ChangeOf(earlier.HasSourceDirectory, HasSourceDirectory);

        var changes = _files.Keys.Union(earlier._files.Keys)
            .Where(file => StateIn(_files, file) != StateIn(earlier._files, file))
            .Order(StringComparer.Ordinal)
            .Select(file => $"{file} {ChangeOf(earlier._files.ContainsKey(file), _files.ContainsKey(file))}")
            .ToList();

        return changes.Count switch
        {
            0 => null,
            1 => changes[0],
            _ => $"{changes[0]} and {changes.Count - 1} more",
        };
    }

    private static string ChangeOf(bool existed, bool exists) => (existed, exists) switch
    {
        (false, _) => "created",
        (_, false) => "deleted",
        _ => "changed",
    };

    private static (DateTime Written, long Length)? StateIn(Dictionary<string, (DateTime Written, long Length)> files, string file)
    {
        return files.TryGetValue(file, out var state) ? state : null;
    }

    private static (DateTime Written, long Length)? StateOf(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
    }
}
