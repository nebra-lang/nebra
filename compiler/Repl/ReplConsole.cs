using System.Text;
using Nebra.Configuration;

namespace Nebra.Repl;

/// <summary>The prompt of <c>nebra repl</c>: reads inputs and commands and shows what they give.</summary>
/// <param name="readLine">Reads the next line typed, or returns <c>null</c> at the end of the input.</param>
internal sealed class ReplConsole(Config config, Func<string?> readLine, TextWriter output, TextWriter errors, bool useColor)
{
    private const string Cyan = "\e[36m";
    private const string Bold = "\e[1m";
    private const string Dim = "\e[2m";

    private readonly StringBuilder _pending = new();

    public void Run()
    {
        using var session = new ReplSession(config, Environment.CurrentDirectory, errors.WriteLine);
        PrintHeader();

        while (true)
        {
            output.Write(_pending.Length == 0 ? Styled(Cyan, "nebra>") + " " : Styled(Dim, "...>") + " ");
            var line = readLine();
            if (line == null)
            {
                output.WriteLine();
                if (_pending.Length > 0) Show(session.Evaluate(TakePending()));
                return;
            }

            if (IsCommand(line))
            {
                if (!RunCommand(line.Trim(), session)) return;
                continue;
            }

            if (_pending.Length > 0) _pending.Append('\n');
            _pending.Append(line);
            if (ReplInput.IsIncomplete(_pending.ToString())) continue;

            Show(session.Evaluate(TakePending()));
        }
    }

    private string TakePending()
    {
        var text = _pending.ToString();
        _pending.Clear();
        return text;
    }

    private void Show(ReplResult result)
    {
        if (result.Values.Count > 0) output.WriteLine(string.Join('\t', result.Values));
        foreach (var error in result.Errors) errors.WriteLine(error);
    }

    #region Commands

    private static readonly HashSet<string> CommandsWithoutArgument =
        [":help", ":h", ":?", ":quit", ":exit", ":q", ":clear", ":reset"];

    /// <summary>
    /// Whether a line is meant for the REPL. While an input is unfinished a line may begin with the
    /// colon of a method call, so only a command standing alone counts there.
    /// </summary>
    private bool IsCommand(string line)
    {
        var text = line.Trim();
        return _pending.Length == 0 ? text.StartsWith(':') : CommandsWithoutArgument.Contains(text);
    }

    /// <summary>Runs a command and returns whether the session goes on.</summary>
    private bool RunCommand(string command, ReplSession session)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries);
        switch (parts[0])
        {
            case ":quit" or ":exit" or ":q":
                return false;
            case ":help" or ":h" or ":?":
                PrintHelp();
                break;
            case ":clear":
                if (!Console.IsOutputRedirected) Console.Clear();
                break;
            case ":reset" when _pending.Length > 0:
                _pending.Clear();
                output.WriteLine("Input dropped.");
                break;
            case ":reset":
                session.Reset();
                output.WriteLine("REPL state cleared.");
                break;
            case ":load" or ":l":
                Load(parts.Length > 1 ? parts[1].Trim('"') : "", session);
                break;
            default:
                errors.WriteLine($"Unknown REPL command: {parts[0]}. Type :help for available commands.");
                break;
        }

        return true;
    }

    private void Load(string path, ReplSession session)
    {
        if (path.Length == 0)
        {
            errors.WriteLine("Usage: :load <path to a .neb file>");
            return;
        }

        if (!File.Exists(path))
        {
            errors.WriteLine($":load: {SourceArguments.MissingFile(path, path)}");
            return;
        }

        try
        {
            var result = session.Load(path);
            Show(result);
            if (result.Errors.Count == 0) output.WriteLine($"Loaded {path}.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errors.WriteLine($":load: {exception.Message}");
        }
    }

    #endregion

    private void PrintHeader()
    {
        output.WriteLine($"{Styled(Bold, "Nebra REPL")} {Program.GetNebraVersion()} (Lua 5.4). Type {Styled(Cyan, ":help")} for commands, {Styled(Cyan, ":quit")} to exit.");
        output.WriteLine(Styled(Dim, "Note: a `local` lasts for one input only - use `name = ...` for a global that stays."));
    }

    private void PrintHelp()
    {
        output.WriteLine("""
            REPL commands:
              :help, :h        Show this help
              :quit, :q        Exit the REPL
              :clear           Clear the screen
              :reset           Drop an unfinished input; otherwise drop everything defined so far
              :load <path>     Run a .neb file in this session

            Tips:
              - An expression like `2 + 2` prints its value.
              - `name = ...` (no `local`) defines a global that stays, and so do functions,
                classes, enums, interfaces and extensions.
              - An input goes on in the next line until every block, bracket and string is closed.
            """);
    }

    private string Styled(string style, string text) => useColor ? style + text + "\e[0m" : text;
}
