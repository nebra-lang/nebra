namespace Nebra.Runtime;

/// <summary>What the terminal the output goes to can show, if it goes to one.</summary>
public static class Terminal
{
    /// <summary>
    /// Whether text on the standard output may be colored: it is read by a person at a terminal
    /// who did not turn colors off with <c>NO_COLOR</c>. An empty <c>NO_COLOR</c> counts as not set.
    /// </summary>
    public static bool OutputHasColors { get; } = !Console.IsOutputRedirected && AreColorsWanted;

    /// <summary>The same for the standard error output.</summary>
    public static bool ErrorsHaveColors { get; } = !Console.IsErrorRedirected && AreColorsWanted;

    private static bool AreColorsWanted => string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")) && Environment.GetEnvironmentVariable("TERM") != "dumb";

    /// <summary>The code that switches the standard output to <paramref name="style"/>, such as <c>32</c> for green, or nothing without colors.</summary>
    public static string StyleOf(int style) => OutputHasColors ? $"\e[{style}m" : "";

    /// <summary>
    /// Moves to the start of a line when the cursor is behind some text, so that a message on the
    /// standard error output does not follow it. What is written elsewhere stays as it is.
    /// </summary>
    /// <remarks>
    /// Nobody knows where the cursor is, as Lua writes past the console of .NET. A line of spaces
    /// ends in the next line only when it did not begin at the start of one, and is not seen.
    /// </remarks>
    public static void StartLine()
    {
        if (Console.IsOutputRedirected || Console.IsErrorRedirected || Environment.GetEnvironmentVariable("TERM") == "dumb") return;

        var width = Console.WindowWidth;
        if (width > 0) Console.Write(new string(' ', width) + "\r");
    }
}
