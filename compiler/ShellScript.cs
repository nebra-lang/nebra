using System.ComponentModel;
using System.Diagnostics;

namespace Nebra;

/// <summary>Runs the commands of <c>[scripts]</c> the way a shell runs what is typed into it.</summary>
internal static class ShellScript
{
    /// <summary>Runs <paramref name="scripts"/> in <paramref name="directory"/> one after the other until one fails.</summary>
    public static bool RunAll(IEnumerable<string> scripts, string phase, string directory)
    {
        foreach (var script in scripts)
        {
            Console.WriteLine($"[{phase}] {script}");
            using var process = Start(StartInfoFor(script, directory));
            if (process == null)
            {
                Console.Error.WriteLine($"[{phase}] Failed to start: {script}");
                return false;
            }

            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                Console.Error.WriteLine($"[{phase}] Script exited with code {process.ExitCode}: {script}");
                return false;
            }
        }

        return true;
    }

    private static Process? Start(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start);
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// How <paramref name="script"/> is handed to the shell. <c>sh</c> gets it as one argument, so
    /// its quotes and variables are its own. <c>cmd /s</c> takes away the outer quotes and nothing else.
    /// </summary>
    internal static ProcessStartInfo StartInfoFor(string script, string directory)
    {
        if (OperatingSystem.IsWindows())
            return new ProcessStartInfo("cmd.exe", $"/d /s /c \"{script}\"") { WorkingDirectory = directory, UseShellExecute = false };

        return new ProcessStartInfo("sh", ["-c", script]) { WorkingDirectory = directory, UseShellExecute = false };
    }
}
