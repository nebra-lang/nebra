using System.Diagnostics;

namespace Nebra.LPS.Tests.Tooling;

/// <summary>What a run of the <c>nebra</c> command printed and returned.</summary>
internal sealed record CommandResult(int ExitCode, string Output, string Errors);

/// <summary>
/// A project in a temporary directory that <c>nebra</c> commands are run in, as a process of their
/// own, because commands work on the current directory.
/// </summary>
internal sealed class CommandLineProject : IDisposable
{
    public CommandLineProject(params (string Name, string Text)[] files)
    {
        Root = Path.Combine(_directory, "project");
        Directory.CreateDirectory(Root);
        foreach (var (name, text) in files) Write(name, text);
    }

    private readonly string _directory = Directory.CreateTempSubdirectory("nebra-command").FullName;

    public string Root { get; }

    /// <summary>The home directory of the commands, so none of them sees the one of the user.</summary>
    public string Home => Path.Combine(_directory, "home");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public string PathOf(string name) => Path.Combine(Root, name);

    public string Read(string name) => File.ReadAllText(PathOf(name)).Replace("\r\n", "\n");

    public bool Exists(string name) => File.Exists(PathOf(name));

    public void Write(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name))!);
        File.WriteAllText(PathOf(name), text);
    }

    public CommandResult Run(params string[] arguments)
    {
        return Start("dotnet", [typeof(Nebra.Program).Assembly.Location, .. arguments]);
    }

    /// <summary>Runs any program in the project, such as a compiled binary.</summary>
    public CommandResult Start(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            WorkingDirectory = Root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["NEBRA_HOME"] = Home;
        start.Environment["HOME"] = Home;
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        Directory.CreateDirectory(Home);

        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new CommandResult(process.ExitCode, output.Result.Replace("\r\n", "\n"), errors.Result.Replace("\r\n", "\n"));
    }
}
