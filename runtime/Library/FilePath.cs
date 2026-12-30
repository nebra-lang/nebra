namespace Nebra.Runtime.Library;

/// <summary>
/// Checks the paths scripts hand to the libraries before anything is done with them. The messages of .NET name the
/// wrong one of two paths, call a directory a file that may not be accessed, or show the parameters of a method.
/// </summary>
internal static class FilePath
{
    /// <summary>Refuses an empty path, as the one of a directory or a file.</summary>
    /// <exception cref="IOException">The path is empty.</exception>
    public static void Require(string path)
    {
        if (path.Length == 0) throw new IOException("the path is empty");
    }

    /// <summary>Refuses a path where no file can be: one of a directory, or one that ends in a slash.</summary>
    /// <exception cref="IOException">The path is empty or names a directory.</exception>
    public static void RequireFile(string path)
    {
        Require(path);
        if (Directory.Exists(path)) throw new IOException($"'{path}' is a directory");
        if (Path.EndsInDirectorySeparator(path)) throw new IOException($"'{path}' ends like the path of a directory, not of a file");
    }

    /// <summary>Makes sure a file can be written to <paramref name="path"/>, whose directory is created when it is missing.</summary>
    /// <exception cref="IOException">The path is empty, names a directory or leads through a file.</exception>
    public static void PrepareFile(string path)
    {
        RequireFile(path);
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory) CreateDirectory(directory);
    }

    /// <summary>Creates a directory with the missing ones above it.</summary>
    /// <exception cref="IOException">The path is empty, or there is a file at it or in its way.</exception>
    public static void CreateDirectory(string path)
    {
        Require(path);
        for (var directory = WithoutEnd(Path.GetFullPath(path)); !string.IsNullOrEmpty(directory) && !Directory.Exists(directory); directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(directory)) throw new IOException($"'{directory}' is a file, not a directory");
        }

        Directory.CreateDirectory(path);
    }

    /// <summary>Refuses a path in a directory that does not exist.</summary>
    /// <exception cref="IOException">The path is empty, or what is above it is no directory.</exception>
    public static void RequireParent(string path)
    {
        Require(path);
        var parent = Path.GetDirectoryName(WithoutEnd(Path.GetFullPath(path)));
        if (string.IsNullOrEmpty(parent) || Directory.Exists(parent)) return;

        var written = Path.GetDirectoryName(WithoutEnd(path));
        throw new DirectoryNotFoundException(File.Exists(parent) ? $"'{written}' is a file, not a directory" : $"the directory '{written}' does not exist");
    }

    /// <summary>The path without the slashes at its end, except for that of a root.</summary>
    public static string WithoutEnd(string path)
    {
        for (var shorter = Path.TrimEndingDirectorySeparator(path); shorter != path; shorter = Path.TrimEndingDirectorySeparator(path)) path = shorter;
        return path;
    }
}
