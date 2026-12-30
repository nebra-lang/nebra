using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Nebra;

/// <summary>
/// Lets another program take the place of this process, as <c>exec</c> of a shell does. It keeps
/// the process id, the console and the parent, so signals reach it and its exit code is seen by
/// whoever started this process, however either of them ends. Only Unix can do that.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class ProcessReplacement
{
    private const int BrokenPipeSignal = 13;
    private const int DefaultAction = 0;

    /// <summary>
    /// Runs what <paramref name="start"/> describes in place of this process, in its working
    /// directory. Returns only when that is not possible, and everything is as it was then.
    /// </summary>
    public static void Start(ProcessStartInfo start)
    {
        if (PathOf(start.FileName) is not { } path) return;

        foreach (var (name, value) in start.Environment.Where(variable => variable.Value != Environment.GetEnvironmentVariable(variable.Key)))
        {
            _ = SetVariable(name, value ?? "", 1);
        }

        var ignored = SetSignalAction(BrokenPipeSignal, DefaultAction);
        _ = Execute(path, [start.FileName, .. start.ArgumentList, null]);
        _ = SetSignalAction(BrokenPipeSignal, ignored);
    }

    private static string? PathOf(string program)
    {
        if (program.Contains('/')) return program;

        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return directories.Select(directory => Path.Combine(directory, program)).FirstOrDefault(File.Exists);
    }

    [DllImport("libc", EntryPoint = "execv", SetLastError = true)]
    private static extern int Execute(string path, string?[] arguments);

    [DllImport("libc", EntryPoint = "setenv", SetLastError = true)]
    private static extern int SetVariable(string name, string value, int overwrite);

    [DllImport("libc", EntryPoint = "signal", SetLastError = true)]
    private static extern nint SetSignalAction(int signal, nint action);
}
