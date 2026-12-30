using System.Diagnostics;

namespace Nebra.LPS.Tests.Harness;

/// <summary>
/// A temporary directory to run the command line in, with a Nebra home and git repositories of
/// its own. <c>github.com</c>, <c>gitlab.com</c> and <c>example.com</c> lead to repositories below
/// it, so packages are fetched the way they are from the network without using it.
/// </summary>
internal sealed class CommandLineWorkspace : IDisposable
{
    private static readonly string[] Hosts = ["github.com", "gitlab.com", "example.com"];

    private readonly Dictionary<string, string> _environment;

    public CommandLineWorkspace()
    {
        Root = Directory.CreateTempSubdirectory("nebra-command-line").FullName;
        var configuration = string.Concat(Hosts.Select(host => $"[url \"{Remotes}/{host}/\"]\n\tinsteadOf = https://{host}/\n"));
        Write("gitconfig", "[user]\n\tname = test\n\temail = test@example.com\n[commit]\n\tgpgsign = false\n[tag]\n\tgpgsign = false\n" + configuration);
        _environment = new Dictionary<string, string>
        {
            ["NEBRA_HOME"] = Home,
            ["NEBRA_REGISTRY"] = "http://127.0.0.1:9/index.json",
            ["GIT_CONFIG_GLOBAL"] = PathOf("gitconfig"),
            ["GIT_CONFIG_NOSYSTEM"] = "1",
        };
    }

    internal sealed record Result(int ExitCode, string Output, string Errors);

    public string Root { get; }

    public string Home => PathOf("home");

    private string Remotes => PathOf("remotes").Replace('\\', '/');

    /// <summary>
    /// Whether <c>nebra</c> is started by its own program, as an installed one is. Started with
    /// <c>dotnet nebra.dll</c> it takes every <c>dotnet</c> it runs from the directory of that host
    /// and never looks at <c>PATH</c>.
    /// </summary>
    public bool UsesOwnProgram { get; init; }

    /// <summary>Sets a variable of the environment the commands run in.</summary>
    public void Set(string variable, string value) => _environment[variable] = value;

    public string PathOf(string path) => Path.Combine(Root, path);

    public string Read(string path) => File.ReadAllText(PathOf(path));

    public bool Exists(string path) => File.Exists(PathOf(path)) || Directory.Exists(PathOf(path));

    public void Write(string path, string content)
    {
        var full = PathOf(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    /// <summary>Caches a registry index, as if it had been downloaded just now.</summary>
    public void WriteRegistry(string json) => Write("home/cache/registry/index.json", json);

    /// <summary>
    /// Commits <paramref name="files"/> to the repository behind <c>https://&lt;repository&gt;.git</c>,
    /// such as <c>github.com/own/lib</c>, creating it first when there is none, and tags the commit.
    /// </summary>
    public string Commit(string repository, string? tag, params (string Name, string Content)[] files)
    {
        var directory = $"remotes/{repository}.git";
        if (!Exists(directory))
        {
            Directory.CreateDirectory(PathOf(directory));
            Git(directory, "init", "-q", "-b", "main");
        }

        foreach (var (name, content) in files)
        {
            Write($"{directory}/{name}", content);
        }

        Git(directory, "add", "-A");
        Git(directory, "commit", "-q", "--allow-empty", "-m", tag ?? "change");
        if (tag != null) Git(directory, "tag", "-f", tag);
        return Git(directory, "rev-parse", "HEAD").Output.Trim();
    }

    /// <summary>Makes a repository unreachable, or reachable again, as a lost network connection does.</summary>
    public void SetReachable(string repository, bool reachable)
    {
        var path = PathOf($"remotes/{repository}.git");
        if (reachable) Directory.Move(path + ".offline", path);
        else Directory.Move(path, path + ".offline");
    }

    public Result Git(string directory, params string[] arguments)
    {
        var result = Start("git", directory, arguments);
        Assert.True(result.ExitCode == 0, result.Errors);
        return result;
    }

    /// <summary>Runs <c>nebra</c> with <paramref name="arguments"/> in <paramref name="directory"/>.</summary>
    public Result Run(string directory, params string[] arguments)
    {
        var (program, all) = CommandOf(arguments);
        return Start(program, directory, all);
    }

    /// <summary>Runs <c>nebra</c> like <see cref="Run"/> and expects it to succeed.</summary>
    public Result Succeed(string directory, params string[] arguments)
    {
        var result = Run(directory, arguments);
        Assert.True(result.ExitCode == 0, result.Output + result.Errors);
        return result;
    }

    /// <summary>Runs <c>nebra</c> like <see cref="Run"/> and expects an error, not a crash.</summary>
    public Result Fail(string directory, params string[] arguments)
    {
        var result = Run(directory, arguments);
        Assert.True(result.ExitCode == 1, result.Output + result.Errors);
        Assert.DoesNotContain("Unhandled exception", result.Errors);
        return result;
    }

    /// <summary>Starts <c>nebra</c> with <paramref name="arguments"/> in <paramref name="directory"/> without waiting for its end.</summary>
    public RunningCommand Begin(string directory, params string[] arguments)
    {
        var (program, all) = CommandOf(arguments);
        return new RunningCommand(StartInfo(program, directory, all));
    }

    /// <summary>Starts <c>nebra</c> like <see cref="Begin"/>, with <paramref name="signal"/> ignored as a shell can arrange it.</summary>
    public RunningCommand BeginIgnoring(string signal, string directory, params string[] arguments)
    {
        var (program, all) = CommandOf(arguments);
        return new RunningCommand(StartInfo("bash", directory, ["-c", $"trap '' {signal}; exec \"$@\"", "bash", program, .. all]));
    }

    private (string Program, string[] Arguments) CommandOf(string[] arguments)
    {
        if (!UsesOwnProgram) return ("dotnet", [Path.Combine(AppContext.BaseDirectory, "nebra.dll"), .. arguments]);

        Set("DOTNET_ROOT", Path.GetDirectoryName(Environment.ProcessPath)!);
        return (Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "nebra.exe" : "nebra"), arguments);
    }

    private ProcessStartInfo StartInfo(string program, string directory, string[] arguments)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = PathOf(directory) };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var (name, value) in _environment) start.Environment[name] = value;
        return start;
    }

    private Result Start(string program, string directory, string[] arguments)
    {
        var start = StartInfo(program, directory, arguments);
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new Result(process.ExitCode, output.Result, errors.Result);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
