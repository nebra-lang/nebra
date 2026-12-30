using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Nebra.LPS.Tests.Harness;

/// <summary>
/// Runs a command of Nebra in a terminal of its own, which the program <c>script</c> of Linux
/// provides, and shows what is on its screen in the end.
/// </summary>
internal sealed partial class PseudoTerminal(int width)
{
    private const string Shell = "/bin/sh";
    private const string Script = "/usr/bin/script";
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    public static bool IsAvailable => OperatingSystem.IsLinux() && File.Exists(Script);

    /// <summary>What the program wrote, with the codes for the terminal.</summary>
    public string Written { get; private set; } = "";

    public int ExitCode { get; private set; }

    /// <summary>Whether the cursor was left visible.</summary>
    public bool HasCursor => Written.LastIndexOf("\e[?25l", StringComparison.Ordinal) <= Written.LastIndexOf("\e[?25h", StringComparison.Ordinal);

    /// <summary>The lines on the screen, without spaces at their ends and empty lines after the last one.</summary>
    public string[] Lines
    {
        get
        {
            var lines = new List<StringBuilder> { new() };
            var (row, column) = (0, 0);
            foreach (Match match in Piece().Matches(Written))
            {
                var text = match.Value;
                if (text[0] == '\r') column = 0;
                else if (text[0] == '\n') row++;
                else if (text.EndsWith('A') && text[0] == '\e') row = Math.Max(0, row - int.Parse(match.Groups[1].Value));
                else if (text.EndsWith('B') && text[0] == '\e') row += int.Parse(match.Groups[1].Value);
                else if (text == "\e[2K") lines[row].Clear();
                else if (text[0] == '\e') continue;
                else
                {
                    if (column == width) (row, column) = (row + 1, 0);
                    while (lines.Count <= row) lines.Add(new StringBuilder());
                    lines[row].Append(' ', Math.Max(0, column + 1 - lines[row].Length));
                    lines[row][column++] = text[0];
                }

                while (lines.Count <= row) lines.Add(new StringBuilder());
            }

            return [.. lines.Select(line => line.ToString().TrimEnd()).Reverse().SkipWhile(line => line.Length == 0).Reverse()];
        }
    }

    /// <summary>
    /// Runs <c>nebra</c> with <paramref name="arguments"/>, which must need no quoting. When
    /// <paramref name="keys"/> are given, they are typed once <paramref name="awaited"/> was written.
    /// </summary>
    public void Run(string directory, string arguments, string? awaited = null, string keys = "", params (string Name, string Value)[] environment)
    {
        var command = $"stty cols {width} rows 24; exec dotnet '{typeof(Nebra.Compiler.NebraCompiler).Assembly.Location}' {arguments}";
        var start = new ProcessStartInfo(Script, ["-q", "-e", "-c", command, "/dev/null"])
        {
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            Environment = { ["SHELL"] = Shell, ["TERM"] = "xterm-256color" },
        };
        start.Environment.Remove("NO_COLOR");
        foreach (var (name, value) in environment) start.Environment[name] = value;

        using var process = Process.Start(start)!;
        using var limit = new Timer(_ => process.Kill(entireProcessTree: true), null, Patience, Timeout.InfiniteTimeSpan);
        var written = new StringBuilder();
        var buffer = new char[4096];
        while (process.StandardOutput.Read(buffer) is var count and > 0)
        {
            written.Append(buffer, 0, count);
            if (awaited == null || !written.ToString().Contains(awaited, StringComparison.Ordinal)) continue;

            process.StandardInput.Write(keys);
            process.StandardInput.Flush();
            awaited = null;
        }

        process.WaitForExit();
        (Written, ExitCode) = (written.ToString(), process.ExitCode);
    }

    [GeneratedRegex(@"\e\[\??(\d*)(?:;\d+)*[A-Za-z]|\e[=>]|[^\e]")]
    private static partial Regex Piece();
}
