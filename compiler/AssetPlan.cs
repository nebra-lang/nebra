using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Runtime;

namespace Nebra;

/// <summary>
/// What the files and directories listed in <c>[assets]</c> put into the output, checked against
/// everything else the build writes there. A target ending in a slash is a directory the file is put
/// into under its own name.
/// </summary>
internal sealed class AssetPlan
{
    private readonly string _projectRoot;
    private readonly string _output;
    private readonly bool _isEmpty;
    private readonly Dictionary<string, string?> _writers = new(SourcePaths.Comparer);
    private readonly HashSet<string> _directories = new(SourcePaths.Comparer);
    private readonly List<Entry> _entries = [];

    private AssetPlan(string projectRoot, string outputDirectory, bool isEmpty)
    {
        _projectRoot = projectRoot;
        _output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        _isEmpty = isEmpty;
    }

    /// <summary>What keeps assets from being copied, a message for each of them. Such an asset is left out.</summary>
    public List<string> Problems { get; } = [];

    /// <summary>
    /// Plans the assets of the project at <paramref name="projectRoot"/>, whose build writes
    /// <paramref name="writtenFiles"/>. What lies in <paramref name="outputDirectory"/> already counts
    /// unless it <paramref name="isEmpty"/>, as it is once the build has cleaned it.
    /// </summary>
    public static AssetPlan Of(Config config, string projectRoot, string outputDirectory, IEnumerable<string> writtenFiles, bool isEmpty = false)
    {
        var plan = new AssetPlan(projectRoot, outputDirectory, isEmpty);
        foreach (var file in writtenFiles) plan.Add(new Entry("", file, IsDirectory: false), writer: null);
        foreach (var (asset, target) in config.Assets) plan.Add(asset, target);
        return plan;
    }

    /// <summary>The files the assets put into the output.</summary>
    public IEnumerable<string> Files => _entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Destination);

    /// <summary>Copies every asset that has none of the <see cref="Problems"/>.</summary>
    public void Copy()
    {
        foreach (var entry in _entries)
        {
            if (entry.IsDirectory) Directory.CreateDirectory(entry.Destination);
            else CopyFile(entry.Source, entry.Destination);
        }
    }

    private void Add(string asset, string target)
    {
        var source = Path.GetFullPath(Path.Combine(_projectRoot, asset));
        var destination = Path.GetFullPath(Path.Combine(_output, target));
        var isDirectory = Directory.Exists(source);
        if (!isDirectory && !File.Exists(source))
        {
            Problems.Add($"asset '{asset}' not found");
            return;
        }

        if (!SourcePaths.IsInside(destination, _output))
        {
            Problems.Add($"the target '{target}' of asset '{asset}' is outside of the output directory");
            return;
        }

        if (!isDirectory && IsDirectoryTarget(target)) destination = Path.Combine(destination, Path.GetFileName(source));
        var entries = isDirectory ? [] : new List<Entry> { new(source, destination, IsDirectory: false) };
        try
        {
            if (isDirectory) entries.AddRange(EntriesOf(source, destination));
            foreach (var entry in entries.Where(entry => !entry.IsDirectory)) File.OpenHandle(entry.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).Dispose();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Problems.Add($"asset '{asset}' cannot be read: {exception.Message.TrimEnd('.')}");
            return;
        }

        if (entries.Select(entry => ProblemOf(entry, asset, target, isDirectory)).FirstOrDefault(problem => problem != null) is { } found)
        {
            Problems.Add(found);
            return;
        }

        foreach (var entry in entries) Add(entry, asset);
        _entries.AddRange(entries);
    }

    private void Add(Entry entry, string? writer)
    {
        if (entry.IsDirectory) _directories.Add(entry.Destination);
        else _writers[entry.Destination] = writer;
        _directories.UnionWith(DirectoriesAbove(entry.Destination));
    }

    private string? ProblemOf(Entry entry, string asset, string target, bool isDirectory)
    {
        if (entry.Source == entry.Destination) return null;

        var directories = entry.IsDirectory ? DirectoriesAbove(entry.Destination).Append(entry.Destination) : DirectoriesAbove(entry.Destination);
        if (directories.FirstOrDefault(IsFile) is { } file) return $"asset '{asset}' needs the directory '{Shown(file)}' in the output, which is a file there";
        if (entry.IsDirectory) return null;

        if (_directories.Contains(entry.Destination) || !_isEmpty && Directory.Exists(entry.Destination))
        {
            return isDirectory
                ? $"asset '{asset}' writes the file '{Shown(entry.Destination)}', which is a directory in the output"
                : $"the target '{target}' of asset '{asset}' is a directory; end it with a slash to put the file into it";
        }

        if (!_writers.TryGetValue(entry.Destination, out var writer)) return null;
        return writer == null
            ? $"asset '{asset}' would replace '{Shown(entry.Destination)}', which the build writes itself"
            : $"the assets '{writer}' and '{asset}' both write '{Shown(entry.Destination)}'";
    }

    private bool IsFile(string path) => _writers.ContainsKey(path) || !_isEmpty && File.Exists(path);

    private string Shown(string path) => Path.GetRelativePath(_output, path).Replace('\\', '/');

    /// <summary>The directories of the output <paramref name="path"/> lies in, without the output itself.</summary>
    private IEnumerable<string> DirectoriesAbove(string path)
    {
        for (var directory = Path.GetDirectoryName(path); directory != null && directory.Length > _output.Length; directory = Path.GetDirectoryName(directory))
            yield return directory;
    }

    private static bool IsDirectoryTarget(string target)
    {
        return Path.EndsInDirectorySeparator(target) || target.Length == 0 || Path.GetFileName(target) is "." or "..";
    }

    /// <summary>
    /// The files and directories of an asset without the output, which may lie in it, and without
    /// links that lead back to a directory they are in. A link to nothing cannot be read.
    /// </summary>
    private IEnumerable<Entry> EntriesOf(string source, string destination)
    {
        yield return new Entry(source, destination, IsDirectory: true);
        foreach (var entry in DirectoryTree.Of(source, directory => directory == _output).Entries)
        {
            if (entry.Kind != TreeEntryKind.Link) yield return new Entry(entry.Path, Path.Combine(destination, entry.Name), entry.Kind == TreeEntryKind.Directory);
            else if (!Directory.Exists(entry.Path)) throw new IOException($"'{entry.Name}' is a link to a file that does not exist");
        }
    }

    private static void CopyFile(string source, string destination)
    {
        if (source == destination) return;

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Delete(destination);
        File.Copy(source, destination);
    }

    private sealed record Entry(string Source, string Destination, bool IsDirectory);
}
