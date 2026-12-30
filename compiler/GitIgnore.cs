namespace Nebra;

/// <summary>Keeps generated directories of a project out of version control.</summary>
internal static class GitIgnore
{
    /// <summary>
    /// Adds every one of <paramref name="directories"/> to the <c>.gitignore</c> in
    /// <paramref name="projectDirectory"/> that no line of it names yet.
    /// </summary>
    public static void Add(string projectDirectory, params string[] directories)
    {
        var path = Path.Combine(projectDirectory, ".gitignore");
        var content = File.Exists(path) ? File.ReadAllText(path) : "";
        var present = content.Split('\n').Select(NameOf).ToHashSet(StringComparer.Ordinal);
        var missing = directories.Where(directory => !present.Contains(NameOf(directory))).ToList();
        if (missing.Count == 0) return;

        var newLine = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var separator = content.Length == 0 || content.EndsWith('\n') ? "" : newLine;
        File.WriteAllText(path, content + separator + string.Concat(missing.Select(directory => $"{NameOf(directory)}/{newLine}")));
    }

    private static string NameOf(string line) => line.Trim().Trim('/');
}
