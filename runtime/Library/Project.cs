using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Nebra.Runtime.Bindings;

namespace Nebra.Runtime.Library;

/// <summary>
/// High-level helpers for writing project scaffolding from setup scripts: <c>.gitignore</c>,
/// <c>nebra.toml</c>, and shell invocations. Exposed to Lua as the <c>project</c> global.
/// </summary>
[NebraExport("project", WritesOutput = true)]
public sealed class Project
{
    private const int ProgramNotFound = 127;

    private static readonly string[] DefaultGitignore =
    [
        "nebra_modules/",
        "out/",
        "*.log",
        ".DS_Store",
        ".vscode/",
        ".idea/",
    ];

    /// <summary>
    /// Creates or updates a <c>.gitignore</c> with Nebra defaults plus any extra lines supplied by
    /// the caller. <paramref name="path"/> is the file, or the directory it belongs in. Existing
    /// entries are preserved and duplicates are skipped.
    /// </summary>
    [NebraExport("writeGitignore")]
    public static void WriteGitignore(string path, IList<object?>? extra = null)
    {
        var lines = new List<string>(DefaultGitignore);
        if (extra != null)
            foreach (var e in extra)
                if (e is string s && !string.IsNullOrWhiteSpace(s)) lines.Add(s.Trim());

        if (IsDirectoryPath(path)) path = Path.Combine(path, ".gitignore");
        FilePath.PrepareFile(path);

        if (!File.Exists(path))
        {
            File.WriteAllText(path, string.Join('\n', lines.Distinct()) + "\n");
            return;
        }

        var content = File.ReadAllText(path);
        var existing = new HashSet<string>(content.Split('\n').Select(l => l.Trim()));
        var toAppend = lines.Where(l => !existing.Contains(l.Trim())).Distinct().ToList();
        if (toAppend.Count == 0) return;
        if (!content.EndsWith('\n')) content += "\n";
        content += string.Join('\n', toAppend) + "\n";
        File.WriteAllText(path, content);
    }

    private static bool IsDirectoryPath(string path)
    {
        return Directory.Exists(path) || Path.EndsInDirectorySeparator(path);
    }

    /// <summary>
    /// Writes a <c>nebra.toml</c> file from a plain table. A table in it becomes a <c>[section]</c>,
    /// a list or a setting known to be one, such as <c>globals</c>, a list.
    /// </summary>
    [NebraExport("writeConfig")]
    public static void WriteConfig(string path, IDictionary<string, object?> settings)
    {
        FilePath.PrepareFile(path);
        File.WriteAllText(path, ConfigText.Of(settings));
    }

    /// <summary>
    /// Writes <paramref name="contents"/> to <paramref name="path"/>, creating any
    /// missing parent directories. Used by setup scripts to lay down arbitrary
    /// text files (Index.neb entries, sidecar manifests, etc.) without dropping
    /// to <c>io.open</c>.
    /// </summary>
    [NebraExport("writeFile")]
    public static void WriteFile(string path, byte[] contents) => FS.WriteFile(path, contents);

    /// <summary>
    /// Returns the absolute path of the process's current working directory.
    /// Setup scripts should prefer this over <c>os.getenv("PWD")</c>, which
    /// reads the shell's PWD variable - that does NOT follow C#'s
    /// <c>Environment.CurrentDirectory</c> change made by the create flow,
    /// so it would point at the directory `nebra create` was launched from
    /// instead of the freshly-created target dir.
    /// </summary>
    [NebraExport("cwd")]
    public static string Cwd()
    {
        return Environment.CurrentDirectory;
    }

    /// <summary>
    /// Runs a shell command in <paramref name="cwd"/> (or the current working directory
    /// if nil). Returns the exit code. Output is inherited so users see progress.
    /// </summary>
    [NebraExport("runShell")]
    public static long RunShell(string command, string? cwd = null)
    {
        return OperatingSystem.IsWindows()
            ? Run(new ProcessStartInfo("cmd", $"/d /s /c \"{command}\""), cwd)
            : Run(new ProcessStartInfo("sh", ["-c", command]), cwd);
    }

    /// <summary>
    /// Runs <c>git init</c> (and optionally <c>git add .</c> + initial commit) in the
    /// given directory. Returns true when every step exits with 0.
    /// </summary>
    [NebraExport("gitInit")]
    public static bool GitInit(string directory, bool initialCommit = false, string? commitMessage = null)
    {
        if (Run(new ProcessStartInfo("git", ["init"]), directory) != 0) return false;
        if (!initialCommit) return true;
        if (Run(new ProcessStartInfo("git", ["add", "."]), directory) != 0) return false;
        return Run(new ProcessStartInfo("git", ["commit", "-m", commitMessage ?? "Initial commit"]), directory) == 0;
    }

    /// <summary>
    /// Convenience wrapper that runs <c>nebra install</c> in <paramref name="directory"/>.
    /// </summary>
    [NebraExport("installDeps")]
    public static bool InstallDeps(string? directory = null, bool allowScripts = false)
    {
        string[] arguments = allowScripts ? ["install", "--allow-scripts"] : ["install"];
        return Run(NebraProcess(arguments), directory) == 0;
    }

    /// <summary>
    /// Starts the <c>nebra</c> this script runs in, which may not be the one in <c>PATH</c>, or the
    /// latter from a program made by <c>nebra compile</c>.
    /// </summary>
    private static ProcessStartInfo NebraProcess(string[] arguments)
    {
        var entry = Assembly.GetEntryAssembly();
        if (entry?.GetName().Name != "nebra" || Environment.ProcessPath is not { } host) return new ProcessStartInfo("nebra", arguments);

        var isHosted = Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        return new ProcessStartInfo(host, isHosted ? [Path.Combine(AppContext.BaseDirectory, "nebra.dll"), .. arguments] : arguments);
    }

    /// <summary>
    /// Runs a process with its output shown and returns its exit code, or the one a shell returns
    /// when there is no such program.
    /// </summary>
    private static int Run(ProcessStartInfo start, string? directory)
    {
        start.WorkingDirectory = string.IsNullOrEmpty(directory) ? Environment.CurrentDirectory : directory;
        start.UseShellExecute = false;
        if (!Directory.Exists(start.WorkingDirectory)) throw new DirectoryNotFoundException($"the directory '{directory}' does not exist");

        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception exception)
        {
            System.Console.Error.WriteLine(exception.Message);
            return ProgramNotFound;
        }
    }
}
