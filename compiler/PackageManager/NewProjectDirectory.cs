using Nebra.Runtime;

namespace Nebra.PackageManager;

/// <summary>
/// The directory <c>nebra create</c> makes a project in. It has to be new or empty, and is so again
/// when the project was not finished: after an error, and after a signal such as the one of Ctrl+C.
/// </summary>
internal sealed class NewProjectDirectory : IDisposable
{
    private readonly List<string> _created;
    private readonly TerminationHandler _termination;
    private bool _isFinished;

    public string Path { get; }

    /// <summary>Creates the directory at <paramref name="path"/>.</summary>
    /// <exception cref="PackageManagerException">Something is there already.</exception>
    public NewProjectDirectory(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        if (File.Exists(Path)) throw new PackageManagerException($"target path '{Path}' exists as a file.");

        _created = MissingAt(Path);
        if (_created.Count == 0 && !IsEmpty)
            throw new PackageManagerException($"target directory '{Path}' already exists and is not empty.");

        Directory.CreateDirectory(Path);
        _termination = new TerminationHandler(Clear);
    }

    /// <summary>The directories that do not exist yet, <paramref name="path"/> itself first and those above it after it.</summary>
    private static List<string> MissingAt(string path)
    {
        var missing = new List<string>();
        for (var directory = path; !string.IsNullOrEmpty(directory) && !Directory.Exists(directory); directory = System.IO.Path.GetDirectoryName(directory)) missing.Add(directory);
        return missing;
    }

    public bool IsEmpty => !Directory.EnumerateFileSystemEntries(Path).Any();

    /// <summary>Lets the directory stay with everything in it.</summary>
    public void Finish() => _isFinished = true;

    public void Dispose()
    {
        _termination.Dispose();
        Clear();
    }

    private void Clear()
    {
        if (_isFinished || !Directory.Exists(Path)) return;

        if (DirectoryTree.IsInside(Environment.CurrentDirectory, Path)) Environment.CurrentDirectory = System.IO.Path.GetDirectoryName(_created.LastOrDefault() ?? Path)!;
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(Path).ToList()) ModulesDirectory.Delete(entry);
            foreach (var directory in _created.TakeWhile(directory => !Directory.EnumerateFileSystemEntries(directory).Any())) Directory.Delete(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"warning: '{Path}' could not be deleted: {exception.Message}");
        }
    }
}
