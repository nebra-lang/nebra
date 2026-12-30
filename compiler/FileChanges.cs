namespace Nebra;

/// <summary>
/// The changes a command makes to several files that only belong together. When one of them fails, those before it are
/// undone, so that the command can be run again once its cause is gone.
/// </summary>
internal sealed class FileChanges : IDisposable
{
    private readonly Stack<Action> _undo = [];
    private bool _isFinished;

    /// <summary>What kept the changes from being undone, or <c>null</c>.</summary>
    public string? Problem { get; private set; }

    /// <summary>Creates a file or replaces its content.</summary>
    public void Write(string path, byte[] content)
    {
        if (File.Exists(path))
        {
            var before = File.ReadAllBytes(path);
            _undo.Push(() =>
            {
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(before)) File.WriteAllBytes(path, before);
            });
        }
        else
        {
            _undo.Push(() => File.Delete(path));
        }

        File.WriteAllBytes(path, content);
    }

    /// <summary>Creates a directory with the missing ones above it. Undone, they are gone with everything in them.</summary>
    /// <exception cref="IOException">There is a file at the path or in its way.</exception>
    public void CreateDirectory(string path)
    {
        if (Directory.Exists(path)) return;

        var topmost = path;
        while (Path.GetDirectoryName(topmost) is { Length: > 0 } parent && !Directory.Exists(parent)) topmost = parent;
        if (File.Exists(topmost)) throw new IOException($"'{topmost}' is a file, not a directory");

        _undo.Push(() =>
        {
            if (Directory.Exists(topmost)) Directory.Delete(topmost, recursive: true);
        });
        Directory.CreateDirectory(path);
    }

    public void Move(string from, string to)
    {
        File.Move(from, to);
        _undo.Push(() => File.Move(to, from));
    }

    /// <summary>Lets the changes stay.</summary>
    public void Finish() => _isFinished = true;

    public void Dispose()
    {
        if (_isFinished) return;

        try
        {
            while (_undo.TryPop(out var undo)) undo();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Problem = exception.Message;
        }
    }
}
