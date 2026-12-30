using System.Security.Cryptography;
using System.Text.Json;

namespace Nebra.Compiler;

/// <summary>
/// What builds of a project wrote to its output, so a later one can tell what became of a deleted
/// source from what somebody else put there. It lies in <c>.nebra/</c> in the directory of the
/// project, which git ignores and which is never a part of the output.
/// </summary>
public sealed class BuildRecord
{
    /// <summary>The directory of the project Nebra keeps its own files in.</summary>
    public const string DirectoryName = ".nebra";

    private const string FileName = "output.json";

    /// <summary>What is recorded for a directory, which has no content of its own.</summary>
    private const string DirectoryMark = "";

    private readonly string _projectRoot;
    private readonly Dictionary<string, string> _entries = new(SourcePaths.Comparer);

    private BuildRecord(string projectRoot) => _projectRoot = Path.GetFullPath(projectRoot);

    private string FilePath => Path.Combine(_projectRoot, DirectoryName, FileName);

    /// <summary>
    /// The record of the project in <paramref name="projectRoot"/>. It is empty when there is none or
    /// it cannot be read: nothing counts as written by a build then.
    /// </summary>
    public static BuildRecord Of(string projectRoot)
    {
        var record = new BuildRecord(projectRoot);
        try
        {
            if (!File.Exists(record.FilePath)) return record;

            foreach (var (path, content) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(record.FilePath)) ?? [])
                record._entries[Path.GetFullPath(Path.Combine(record._projectRoot, path))] = content;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            record._entries.Clear();
        }

        return record;
    }

    /// <summary>The files and directories below <paramref name="directory"/> builds wrote, whether they are still there or not.</summary>
    public IEnumerable<string> EntriesIn(string directory)
    {
        return _entries.Keys.Where(path => SourcePaths.IsInside(path, directory) && !SourcePaths.Comparer.Equals(path, directory));
    }

    /// <summary>Whether <paramref name="path"/> is a file that is still as a build left it.</summary>
    public bool HoldsFile(string path)
    {
        return _entries.TryGetValue(path, out var content) && content != DirectoryMark && content == ContentOf(path);
    }

    /// <summary>Whether <paramref name="path"/> is a directory a build created for itself, not for a file in it.</summary>
    public bool HoldsDirectory(string path) => _entries.GetValueOrDefault(path) == DirectoryMark && Directory.Exists(path);

    /// <summary>Remembers that a build wrote <paramref name="files"/> and created <paramref name="directories"/>, as they are now.</summary>
    public void Add(IEnumerable<string> files, IEnumerable<string> directories)
    {
        foreach (var directory in directories) Set(Path.GetFullPath(directory), DirectoryMark);
        foreach (var file in files) Set(Path.GetFullPath(file), ContentOf(file));
    }

    /// <summary>The entry is removed first, so that it is named as it is written now where only the case differs.</summary>
    private void Set(string path, string? content)
    {
        _entries.Remove(path);
        if (content != null) _entries[path] = content;
    }

    /// <summary>Saves the record without what is gone. Returns what kept it from being saved, or <c>null</c>.</summary>
    public string? Save()
    {
        var present = _entries.Where(entry => entry.Value == DirectoryMark ? Directory.Exists(entry.Key) : File.Exists(entry.Key))
            .Select(entry => KeyValuePair.Create(Path.GetRelativePath(_projectRoot, entry.Key).Replace(Path.DirectorySeparatorChar, '/'), entry.Value))
            .OrderBy(entry => entry.Key, StringComparer.Ordinal);
        var directory = Path.GetDirectoryName(FilePath)!;
        try
        {
            Directory.CreateDirectory(directory);
            var ignored = Path.Combine(directory, ".gitignore");
            if (!File.Exists(ignored)) File.WriteAllText(ignored, "*\n");
            var unfinished = $"{FilePath}.{Environment.ProcessId}";
            File.WriteAllText(unfinished, JsonSerializer.Serialize(new Dictionary<string, string>(present), new JsonSerializerOptions { WriteIndented = true }));
            File.Move(unfinished, FilePath, overwrite: true);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return exception.Message;
        }
    }

    /// <summary>A hash of the file at <paramref name="path"/>, or <c>null</c> when it is no file, a link or cannot be read. No build writes links.</summary>
    private static string? ContentOf(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null) return null;

        try
        {
            using var stream = file.OpenRead();
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
