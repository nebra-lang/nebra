using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Nebra.LPS.Tests.Harness;

/// <summary>A process a test talks to while it runs. Disposing it ends it and everything it started.</summary>
internal sealed class RunningCommand : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly StringBuilder _output = new();
    private readonly StringBuilder _errors = new();
    private readonly string _directory;

    public RunningCommand(ProcessStartInfo start)
    {
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        _directory = start.WorkingDirectory;
        Process = Process.Start(start)!;
        Process.OutputDataReceived += (_, line) => Append(_output, line.Data);
        Process.ErrorDataReceived += (_, line) => Append(_errors, line.Data);
        Process.BeginOutputReadLine();
        Process.BeginErrorReadLine();
        Process.StandardInput.Close();
    }

    public Process Process { get; }

    public string Output => TextOf(_output);

    public string Errors => TextOf(_errors);

    /// <summary>Waits until <paramref name="path"/>, from the directory of the command, exists.</summary>
    public void WaitForFile(string path) => WaitUntil(() => File.Exists(Path.Combine(_directory, path)), $"'{path}' to appear");

    /// <summary>Waits until <paramref name="text"/> was written, to the output or the errors.</summary>
    public void WaitForText(string text)
    {
        WaitUntil(() => Output.Contains(text, StringComparison.Ordinal) || Errors.Contains(text, StringComparison.Ordinal), $"'{text}' to be written");
    }

    public void WaitUntil(Func<bool> condition, string description)
    {
        var limit = Stopwatch.StartNew();
        while (!condition())
        {
            if (limit.Elapsed > Patience) Assert.Fail($"Waited for {description} for too long.\n{Output}{Errors}");
            Thread.Sleep(20);
        }
    }

    /// <summary>Sends the signal <paramref name="name"/>, such as <c>TERM</c>, to this process alone.</summary>
    public void Signal(string name)
    {
        using var kill = Process.Start("kill", ["-" + name, Process.Id.ToString(CultureInfo.InvariantCulture)]);
        kill.WaitForExit();
    }

    /// <summary>Waits for the process to end and returns its exit code.</summary>
    public int WaitForExit()
    {
        if (!Process.WaitForExit(Patience)) Assert.Fail($"The command did not end.\n{Output}{Errors}");
        Process.WaitForExit();
        return Process.ExitCode;
    }

    public void Dispose()
    {
        if (!Process.HasExited)
        {
            Process.Kill(entireProcessTree: true);
            Process.WaitForExit();
        }

        Process.Dispose();
    }

    private static void Append(StringBuilder text, string? line)
    {
        if (line == null) return;
        lock (text) text.Append(line).Append('\n');
    }

    private static string TextOf(StringBuilder text)
    {
        lock (text) return text.ToString();
    }
}
