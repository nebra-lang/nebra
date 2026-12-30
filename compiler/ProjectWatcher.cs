using Nebra.Compiler;
using Nebra.Configuration;

namespace Nebra;

/// <summary>
/// Builds a project again whenever its <c>nebra.toml</c> or its sources change. Both may disappear
/// and come back, as they do when a branch is checked out: what is there no more is waited for, and
/// the output of the last build stays until there is something to replace it with.
/// </summary>
internal sealed class ProjectWatcher : IDisposable
{
    private readonly string _root;
    private readonly string _configurationPath;
    private readonly Func<Config?> _load;
    private readonly Func<Config, IReadOnlyCollection<string>, Task<bool>> _build;
    private readonly Debouncer _debouncer;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly HashSet<string> _removed = new(StringComparer.Ordinal);

    private string _sourceDirectory;
    private SourceSnapshot _seen;
    private List<string> _built = [];
    private string? _reportedError;
    private volatile bool _isOutdated;

    /// <summary>Watches the project <paramref name="config"/> was loaded from.</summary>
    /// <param name="config">The settings the project has now.</param>
    /// <param name="delay">How long there must be no further change before the project is built.</param>
    /// <param name="load">Loads the settings again. It reports what is wrong with them and returns <c>null</c> then.</param>
    /// <param name="build">
    /// Builds the project, deletes the output of the sources it is given, which are gone, and
    /// returns whether that succeeded.
    /// </param>
    public ProjectWatcher(Config config, TimeSpan delay, Func<Config?> load, Func<Config, IReadOnlyCollection<string>, Task<bool>> build)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.CurrentDirectory));
        _configurationPath = Path.Combine(_root, ProjectDirectory.ConfigFileName);
        _load = load;
        _build = build;
        _debouncer = new Debouncer(delay, CheckAsync);
        _sourceDirectory = SourceDirectoryOf(config);
        _seen = Look();
    }

    /// <summary>Builds the project and watches it from then on.</summary>
    public async Task StartAsync()
    {
        await RebuildAsync("initial build");
        WatchDirectories();
        _debouncer.Trigger();
    }

    public void Dispose()
    {
        _debouncer.Dispose();
        lock (_watchers) StopWatching();
    }

    private string SourceDirectoryOf(Config config)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(_root, config.Source)));
    }

    private SourceSnapshot Look() => new(_configurationPath, _sourceDirectory);

    /// <summary>
    /// Builds the project when it is not what was built last. A directory that cannot be read is
    /// reported once and changes nothing: the sources in it are not gone.
    /// </summary>
    private async Task CheckAsync()
    {
        if (_isOutdated) WatchDirectories();

        SourceSnapshot current;
        try
        {
            current = Look();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _isOutdated = true;
            if (exception.Message != _reportedError) await Console.Error.WriteLineAsync($"error: {exception.Message}");
            _reportedError = exception.Message;
            return;
        }

        _reportedError = null;
        if (current.ChangesSince(_seen) is not { } changes) return;

        _seen = current;
        if (current.HasConfiguration) await RebuildAsync(changes);
        else Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] {changes}, waiting for it to come back...");
    }

    private async Task RebuildAsync(string reason)
    {
        Console.WriteLine($"\n[{DateTime.Now:HH:mm:ss}] {reason}, rebuilding...");
        try
        {
            if (_load() is { } config) await BuildAsync(config);
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync($"Build FAILED: {exception.Message}");
        }

        Console.WriteLine("Watching for changes… (Ctrl+C to stop)");
    }

    private async Task BuildAsync(Config config)
    {
        if (SourceDirectoryOf(config) is var directory && directory != _sourceDirectory)
        {
            _sourceDirectory = directory;
            _seen = Look();
            WatchDirectories();
        }

        if (_seen.HasSourceDirectory)
        {
            var files = _seen.Files.ToList();
            _removed.UnionWith(_built);
            _removed.ExceptWith(files);
            _built = files;
        }

        if (await _build(config, _removed)) _removed.Clear();
    }

    /// <summary>
    /// Watches the source directory with everything in it, and the directories on the way there for
    /// the next one on it. A watcher stays with a directory that was moved away and says nothing
    /// about one that takes its place, so they are all set up anew when something on the way changes.
    /// </summary>
    private void WatchDirectories()
    {
        lock (_watchers)
        {
            StopWatching();
            _isOutdated = false;
            foreach (var directory in DirectoriesOnTheWay().Where(Directory.Exists))
            {
                Watch(directory, isRecursive: false, IsOnTheWay);
            }

            if (Directory.Exists(_sourceDirectory)) Watch(_sourceDirectory, isRecursive: true, _ => true);
        }
    }

    private void StopWatching()
    {
        foreach (var watcher in _watchers) watcher.Dispose();
        _watchers.Clear();
    }

    /// <summary>The project directory and those below it that hold the source directory, from the top.</summary>
    private IEnumerable<string> DirectoriesOnTheWay()
    {
        var parents = new List<string>();
        for (var parent = Path.GetDirectoryName(_sourceDirectory); parent != null; parent = Path.GetDirectoryName(parent))
        {
            if (parents.Count > 0 && !SourcePaths.IsInside(parent, _root)) break;
            parents.Add(parent);
        }

        return Enumerable.Reverse(parents).Prepend(_root).Distinct(SourcePaths.Comparer);
    }

    private bool IsOnTheWay(string path)
    {
        return SourcePaths.Comparer.Equals(path, _configurationPath) || SourcePaths.IsInside(_sourceDirectory, path);
    }

    private void Watch(string directory, bool isRecursive, Func<string, bool> isRelevant)
    {
        var watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = isRecursive,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.Attributes,
        };
        _watchers.Add(watcher);

        void Notice(params string[] paths)
        {
            if (!paths.Any(isRelevant)) return;
            if (paths.Any(path => SourcePaths.IsInside(_sourceDirectory, path))) _isOutdated = true;
            _debouncer.Trigger();
        }

        watcher.Changed += (_, change) => Notice(change.FullPath);
        watcher.Created += (_, change) => Notice(change.FullPath);
        watcher.Deleted += (_, change) => Notice(change.FullPath);
        watcher.Renamed += (_, change) => Notice(change.OldFullPath, change.FullPath);
        watcher.Error += (_, _) =>
        {
            _isOutdated = true;
            _debouncer.Trigger();
        };
        watcher.EnableRaisingEvents = true;
    }
}
