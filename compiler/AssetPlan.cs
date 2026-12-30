using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Runtime;

namespace Nebra;

/// <summary>
/// What the files and directories listed in <c>[assets]</c> put into the output, checked against
/// everything else the build writes there and against what the project is built from. A target
/// ending in a slash is a directory the file is put into under its own name.
/// </summary>
internal sealed class AssetPlan
{
    private readonly string _projectRoot;
    private readonly string _output;
    private readonly string _ownDirectory;
    private readonly BuildInputs _inputs;
    private readonly OutputCleaner? _cleaner;
    private readonly HashSet<string> _assets;
    private readonly Dictionary<string, string?> _writers = new(SourcePaths.Comparer);
    private readonly HashSet<string> _directories = new(SourcePaths.Comparer);
    private readonly Dictionary<string, string> _realDirectories = [];
    private readonly List<Entry> _entries = [];

    private AssetPlan(Config config, string outputDirectory, BuildInputs inputs, OutputCleaner? cleaner)
    {
        _projectRoot = config.ProjectRoot;
        _assets = config.Assets.Keys.Select(asset => Path.GetFullPath(Path.Combine(_projectRoot, asset))).ToHashSet(SourcePaths.Comparer);
        _inputs = inputs;
        _output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        _ownDirectory = Path.GetFullPath(Path.Combine(_projectRoot, BuildRecord.DirectoryName));
        _cleaner = cleaner;
    }

    /// <summary>What keeps files from being written and assets from being copied, a message for each of them. They are left out.</summary>
    public List<string> Problems { get; } = [];

    /// <summary>The files the build cannot write itself, as one of the <see cref="Problems"/> says.</summary>
    public HashSet<string> Unwritable { get; } = new(SourcePaths.Comparer);

    /// <summary>
    /// Plans the assets of the project of <paramref name="config"/>, whose build reads
    /// <paramref name="inputs"/> and writes <paramref name="writtenFiles"/>. What lies in
    /// <paramref name="outputDirectory"/> already counts unless <paramref name="cleaner"/> removes it
    /// before anything is written.
    /// </summary>
    public static AssetPlan Of(Config config, string outputDirectory, BuildInputs inputs, IEnumerable<string> writtenFiles, OutputCleaner? cleaner = null)
    {
        var plan = new AssetPlan(config, outputDirectory, inputs, cleaner);
        foreach (var file in writtenFiles) plan.AddWritten(file);
        foreach (var (asset, target) in config.Assets) plan.Add(asset, target);
        return plan;
    }

    /// <summary>The files the assets put into the output.</summary>
    public IEnumerable<string> Files => _entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Destination);

    /// <summary>The <see cref="Files"/> without those that are in the output themselves, so that nobody takes them for copies.</summary>
    public IEnumerable<string> Copies => _entries.Where(entry => !entry.IsDirectory && !entry.IsInPlace).Select(entry => entry.Destination);

    /// <summary>The directories the assets put into the output.</summary>
    public IEnumerable<string> Directories => _entries.Where(entry => entry.IsDirectory && !entry.IsInPlace).Select(entry => entry.Destination);

    /// <summary>Copies every asset that has none of the <see cref="Problems"/>.</summary>
    public void Copy()
    {
        foreach (var entry in _entries.Where(entry => !entry.IsInPlace))
        {
            if (entry.IsDirectory) Directory.CreateDirectory(entry.Destination);
            else CopyFile(entry.Source, entry.Destination);
        }
    }

    private void AddWritten(string path)
    {
        if (ProblemOfWritten(path) is { } problem)
        {
            Problems.Add(problem);
            Unwritable.Add(path);
            return;
        }

        Add(new Entry("", path), writer: null);
    }

    private string? ProblemOfWritten(string path)
    {
        if (DirectoriesAbove(path).FirstOrDefault(IsFile) is { } file) return $"'{Shown(path)}' cannot be written, as '{Shown(file)}' is a file in the output";
        return _directories.Contains(path) || Directory.Exists(path) && !IsRemoved(path) ? $"'{Shown(path)}' cannot be written, as it is a directory in the output" : null;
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

        if (!isDirectory && AssetCopies.IsDirectoryTarget(target)) destination = Path.Combine(destination, Path.GetFileName(source));
        var entries = isDirectory ? [] : new List<Entry> { new(source, destination, IsInPlace: IsSameFile(source, destination)) };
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
        var isWritten = _writers.TryGetValue(entry.Destination, out var writer) && writer == null;
        if (entry.IsInPlace) return isWritten && !isDirectory && !IsRemoved(entry.Destination) ? $"asset '{asset}' is a file the build writes itself" : null;

        var directories = entry.IsDirectory ? DirectoriesAbove(entry.Destination).Append(entry.Destination) : DirectoriesAbove(entry.Destination);
        if (directories.FirstOrDefault(IsFile) is { } file) return $"asset '{asset}' needs the directory '{Shown(file)}' in the output, which is a file there";
        if (entry.IsDirectory) return null;

        if (_directories.Contains(entry.Destination) || Directory.Exists(entry.Destination) && !IsRemoved(entry.Destination))
        {
            return isDirectory
                ? $"asset '{asset}' writes the file '{Shown(entry.Destination)}', which is a directory in the output"
                : $"the target '{target}' of asset '{asset}' is a directory; end it with a slash to put the file into it";
        }

        if (isWritten) return $"asset '{asset}' would replace '{Shown(entry.Destination)}', which the build writes itself";
        if (writer != null) return $"the assets '{writer}' and '{asset}' both write '{Shown(entry.Destination)}'";
        if (_inputs.Contain(entry.Destination)) return $"asset '{asset}' would replace '{Shown(entry.Destination)}', which the project is built from";
        return _assets.Contains(entry.Destination) ? $"asset '{asset}' would replace '{Shown(entry.Destination)}', which is an asset itself" : null;
    }

    private bool IsFile(string path) => _writers.ContainsKey(path) || File.Exists(path) && !IsRemoved(path);

    private bool IsRemoved(string path) => _cleaner?.Removes(path) == true;

    private string Shown(string path) => Path.GetRelativePath(_output, path).Replace('\\', '/');

    /// <summary>The directories of the output <paramref name="path"/> lies in, without the output itself.</summary>
    private IEnumerable<string> DirectoriesAbove(string path)
    {
        for (var directory = Path.GetDirectoryName(path); directory != null && directory.Length > _output.Length; directory = Path.GetDirectoryName(directory))
            yield return directory;
    }

    /// <summary>
    /// The files and directories of an asset without the output, which may lie in it, and without
    /// links that lead back to a directory they are in. A link to nothing cannot be read.
    /// </summary>
    private IEnumerable<Entry> EntriesOf(string source, string destination)
    {
        yield return DirectoryEntry(source, destination);
        foreach (var entry in DirectoryTree.Of(source, directory => IsSameDirectory(directory, _output) || IsSameDirectory(directory, _ownDirectory)).Entries)
        {
            var copy = Path.Combine(destination, entry.Name);
            if (entry.Kind == TreeEntryKind.Directory) yield return DirectoryEntry(entry.Path, copy);
            else if (entry.Kind == TreeEntryKind.File) yield return new Entry(entry.Path, copy, IsInPlace: IsSameFile(entry.Path, copy));
            else if (!Directory.Exists(entry.Path)) throw new IOException($"'{entry.Name}' is a link to a file that does not exist");
        }
    }

    private Entry DirectoryEntry(string source, string destination) => new(source, destination, IsDirectory: true, IsSameDirectory(source, destination));

    /// <summary>Whether two paths lead to one file, which would be lost if it was deleted to be copied onto itself.</summary>
    private bool IsSameFile(string left, string right) => SourcePaths.Comparer.Equals(RealFile(left), RealFile(right));

    private bool IsSameDirectory(string left, string right) => SourcePaths.Comparer.Equals(RealDirectory(left), RealDirectory(right));

    private string RealFile(string path)
    {
        return new FileInfo(path).LinkTarget != null ? DirectoryTree.RealPath(path) : Path.Combine(RealDirectory(Path.GetDirectoryName(path)!), Path.GetFileName(path));
    }

    private string RealDirectory(string path)
    {
        if (!_realDirectories.TryGetValue(path, out var real)) _realDirectories[path] = real = DirectoryTree.RealPath(path);
        return real;
    }

    private static void CopyFile(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Delete(destination);
        File.Copy(source, destination);
    }

    private sealed record Entry(string Source, string Destination, bool IsDirectory = false, bool IsInPlace = false);
}
