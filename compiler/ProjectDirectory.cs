using Nebra.PackageManager;

namespace Nebra;

/// <summary>
/// Finds the project a command is about. Commands that work on a project can be started anywhere
/// inside of it: they move to the directory of its <c>nebra.toml</c> first, which every path of the
/// project is relative to.
/// </summary>
internal static class ProjectDirectory
{
    public const string ConfigFileName = "nebra.toml";

    private static readonly HashSet<string> ProjectCommands =
    [
        "watch", "test", "docs", "compile", "repl", "install", "add", "remove", "rm", "pm", "publish", "unpublish",
    ];

    /// <summary>The directory nebra was started in, which the paths on the command line are relative to.</summary>
    public static string StartedIn { get; private set; } = Environment.CurrentDirectory;

    /// <summary>
    /// The nearest directory with a <c>nebra.toml</c>, from <paramref name="directory"/> upwards, or
    /// <c>null</c> when there is none.
    /// </summary>
    public static string? Find(string directory)
    {
        for (var current = new DirectoryInfo(directory); current != null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, ConfigFileName))) return current.FullName;
        }

        return null;
    }

    /// <summary>
    /// Moves to the project <paramref name="command"/> is about and returns
    /// <paramref name="arguments"/> with their paths made relative to it. Stays where it is for a
    /// command that is not about a project, and when there is no project.
    /// </summary>
    public static string[] Enter(string command, string[] arguments)
    {
        StartedIn = Environment.CurrentDirectory;
        var project = ProjectOf(command, arguments);
        if (project == null || project == StartedIn) return arguments;

        Environment.CurrentDirectory = project;
        return Rebase(command, arguments, StartedIn, project);
    }

    private static string? ProjectOf(string command, string[] arguments)
    {
        if (ProjectCommands.Contains(command)) return Find(StartedIn);
        if (command is not ("build" or "run")) return null;

        var sources = SourceArguments.Parse(command, arguments, StartedIn);
        if (sources.ConfigPath != null) return File.Exists(sources.ConfigPath) ? Path.GetDirectoryName(sources.ConfigPath) : null;
        return sources.Files.Count == 0 ? Find(StartedIn) : null;
    }

    /// <summary>
    /// Makes the paths among <paramref name="arguments"/>, which are relative to
    /// <paramref name="from"/>, relative to <paramref name="to"/>.
    /// </summary>
    internal static string[] Rebase(string command, string[] arguments, string from, string to)
    {
        return arguments
            .Select((argument, index) => IsPath(command, arguments, index, from) ? Rebase(argument, from, to) : argument)
            .ToArray();
    }

    private static bool IsPath(string command, string[] arguments, int index, string from)
    {
        return command switch
        {
            "docs" or "compile" => index > 0 && arguments[index - 1] == "--out",
            "test" => arguments[index].EndsWith(".neb", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(from, arguments[index])),
            "add" => arguments[index].StartsWith(PackageSpec.FilePrefix, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static string Rebase(string argument, string from, string to)
    {
        var prefix = argument.StartsWith(PackageSpec.FilePrefix, StringComparison.OrdinalIgnoreCase) ? argument[..PackageSpec.FilePrefix.Length] : "";
        var path = argument[prefix.Length..];
        if (path.Length == 0 || Path.IsPathRooted(path)) return argument;

        return prefix + Path.GetRelativePath(to, Path.GetFullPath(Path.Combine(from, path))).Replace('\\', '/');
    }
}
