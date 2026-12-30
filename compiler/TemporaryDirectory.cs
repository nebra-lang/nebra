using System.Runtime.InteropServices;

namespace Nebra;

/// <summary>
/// A new directory for temporary files. It is deleted when it is disposed, and when a signal such
/// as the one of Ctrl+C ends the process before that.
/// </summary>
internal sealed class TemporaryDirectory : IDisposable
{
    private readonly List<PosixSignalRegistration> _signals = [];

    public string Path { get; }

    /// <summary>Creates a directory whose name starts with <paramref name="prefix"/>.</summary>
    public TemporaryDirectory(string prefix)
    {
        Path = Directory.CreateTempSubdirectory(prefix + "-").FullName;
        foreach (var signal in new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP })
        {
            _signals.Add(PosixSignalRegistration.Create(signal, _ => Delete()));
        }
    }

    public void Dispose()
    {
        foreach (var signal in _signals) signal.Dispose();
        _signals.Clear();
        Delete();
    }

    /// <summary>Deletes the directory as far as possible; a file still in use must not fail the command.</summary>
    public void Delete()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
