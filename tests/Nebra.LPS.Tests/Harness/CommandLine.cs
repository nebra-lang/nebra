using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Nebra.LPS.Tests.Harness;

/// <summary>A project in a new directory in which the command line of Nebra is run as its own process.</summary>
public sealed class CommandLine : IDisposable
{
    public string Root { get; }

    /// <summary>The directory the commands create their temporary files in.</summary>
    public string Temporary { get; }

    /// <summary>What the commands read from their standard input.</summary>
    public string Input { get; set; } = "";

    public CommandLine(params (string Path, string Content)[] files)
    {
        Root = Directory.CreateTempSubdirectory("nebra-command-line").FullName;
        Temporary = Directory.CreateTempSubdirectory("nebra-command-line-temporary").FullName;
        foreach (var (path, content) in files) Write(path, content);
    }

    public string PathOf(string path) => Path.Combine(Root, path);

    public void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(path))!);
        File.WriteAllText(PathOf(path), content);
    }

    public Process Start(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment = { ["NEBRA_HOME"] = Path.Combine(Temporary, "home"), ["TMPDIR"] = Temporary, ["TEMP"] = Temporary, ["TMP"] = Temporary },
        };
        start.ArgumentList.Add(typeof(Nebra.Compiler.NebraCompiler).Assembly.Location);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        var process = Process.Start(start)!;
        process.StandardInput.Write(Input);
        process.StandardInput.Close();
        return process;
    }

    /// <summary>Runs a command to its end; one that takes longer than a minute is stopped.</summary>
    public (int ExitCode, string Output, string Error) Run(params string[] arguments)
    {
        using var process = Start(arguments);
        using var limit = new Timer(_ => process.Kill(entireProcessTree: true), null, TimeSpan.FromSeconds(60), Timeout.InfiniteTimeSpan);
        var error = new StringBuilder();
        process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data != null) error.Append(line.Data).Append('\n');
        };
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return (process.ExitCode, Plain(output), error.ToString());
    }

    /// <summary>The directories of commands left in <see cref="Temporary"/>.</summary>
    public string[] LeftBehind() => Directory.GetDirectories(Temporary, "nebra-*").Select(path => Path.GetFileName(path)).ToArray();

    public void Dispose()
    {
        Directory.Delete(Root, recursive: true);
        Directory.Delete(Temporary, recursive: true);
    }

    private static string Plain(string text) => Regex.Replace(text, "\u001b\\[[0-9;]*m", "");
}
