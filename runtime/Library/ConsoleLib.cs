using System.Text;
using Nebra.Runtime.Bindings;
using SysConsole = System.Console;

namespace Nebra.Runtime.Library;

/// <summary>
/// Terminal/prompt utilities exposed to Lua as the <c>console</c> global.
/// Provides colored output plus interactive prompts (input, password, confirm,
/// select, multiselect, spinner, progress bar). Non-interactive streams fall back
/// to defaults and print a warning; prompts without defaults error out.
/// </summary>
[NebraExport("console", WritesOutput = true)]
public sealed class ConsoleLib
{
    internal static readonly string Reset = Terminal.StyleOf(0);
    internal static readonly string Cyan = Terminal.StyleOf(36);
    internal static readonly string Green = Terminal.StyleOf(32);
    internal static readonly string Red = Terminal.StyleOf(31);
    private static readonly string Dim = Terminal.StyleOf(2);
    private static readonly string Bold = Terminal.StyleOf(1);
    private static readonly string Yellow = Terminal.StyleOf(33);
    private static readonly string Magenta = Terminal.StyleOf(35);

    private static bool IsInteractive => !SysConsole.IsInputRedirected && !SysConsole.IsOutputRedirected;

    [NebraExport("print")]
    public static void Print(string message) => SysConsole.WriteLine(message);

    [NebraExport("info")]
    public static void Info(string message) => SysConsole.WriteLine($"{Cyan}ℹ{Reset} {message}");

    [NebraExport("success")]
    public static void Success(string message) => SysConsole.WriteLine($"{Green}✓{Reset} {message}");

    [NebraExport("warn")]
    public static void Warn(string message) => SysConsole.WriteLine($"{Yellow}⚠{Reset} {message}");

    [NebraExport("error")]
    public static void ErrorMsg(string message) => SysConsole.WriteLine($"{Red}✗{Reset} {message}");

    [NebraExport("header")]
    public static void Header(string message)
        => SysConsole.WriteLine($"{Bold}{Magenta}{message}{Reset}");

    [NebraExport("dim")]
    public static void DimMsg(string message) => SysConsole.WriteLine($"{Dim}{message}{Reset}");

    [NebraExport("blank")]
    public static void Blank() => SysConsole.WriteLine();

    /// <summary>
    /// Reads a line from stdin. If <paramref name="defaultValue"/> is provided,
    /// an empty input falls back to it. Non-interactive runs return the default
    /// (or empty string) without blocking.
    /// </summary>
    [NebraExport("input")]
    public static string Input(string prompt, string? defaultValue = null)
    {
        var suffix = defaultValue != null ? $" {Dim}[{defaultValue}]{Reset}" : "";
        SysConsole.Write($"{Cyan}?{Reset} {prompt}{suffix} ");

        if (SysConsole.IsInputRedirected)
        {
            var piped = SysConsole.In.ReadLine();
            var pipedResult = !string.IsNullOrEmpty(piped) ? piped : defaultValue ?? "";
            SysConsole.WriteLine(pipedResult);
            return pipedResult;
        }

        var line = SysConsole.ReadLine() ?? "";
        return string.IsNullOrEmpty(line) ? defaultValue ?? "" : line;
    }

    /// <summary>
    /// Reads a line from stdin with masked echo. Falls back to a plain read
    /// when stdin is redirected.
    /// </summary>
    [NebraExport("password")]
    public static string Password(string prompt)
    {
        SysConsole.Write($"{Cyan}?{Reset} {prompt} ");

        if (SysConsole.IsInputRedirected)
        {
            var line = SysConsole.In.ReadLine() ?? "";
            SysConsole.WriteLine();
            return line;
        }

        var sb = new StringBuilder();
        while (true)
        {
            var key = SysConsole.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) { SysConsole.WriteLine(); return sb.ToString(); }
            if (key.Key == ConsoleKey.Backspace && sb.Length > 0)
            {
                sb.Remove(sb.Length - 1, 1);
                SysConsole.Write("\b \b");
            }
            else if (!char.IsControl(key.KeyChar))
            {
                sb.Append(key.KeyChar);
                SysConsole.Write('*');
            }
        }
    }

    /// <summary>
    /// Yes/no prompt. Accepts y/yes/n/no (case-insensitive). Blank input uses
    /// <paramref name="defaultValue"/>, and so does an input that has ended. Any other answer is
    /// asked for again, and is an error when nothing follows it.
    /// </summary>
    [NebraExport("confirm")]
    public static bool Confirm(string prompt, bool defaultValue = false)
    {
        var hint = defaultValue ? "[Y/n]" : "[y/N]";
        string? misunderstood = null;
        while (true)
        {
            SysConsole.Write($"{Cyan}?{Reset} {prompt} {Dim}{hint}{Reset} ");
            var line = SysConsole.In.ReadLine();
            if (SysConsole.IsInputRedirected || line == null) SysConsole.WriteLine(line);
            if (line == null && misunderstood != null) throw new ArgumentException($"confirm: the answer '{misunderstood}' is neither yes nor no");
            if (ParseBool(line ?? "", defaultValue) is { } answer) return answer;

            misunderstood = line;
            Warn("Please answer yes or no.");
        }
    }

    /// <summary>What an answer means, or null when it means nothing.</summary>
    private static bool? ParseBool(string input, bool fallback) => input.Trim().ToLowerInvariant() switch
    {
        "" => fallback,
        "y" or "yes" or "true" or "1" => true,
        "n" or "no" or "false" or "0" => false,
        _ => null,
    };

    /// <summary>
    /// Arrow-key select. Returns the chosen option as a string. When stdin is
    /// redirected, returns the option at <paramref name="defaultIndex"/>.
    /// </summary>
    [NebraExport("select")]
    public static string Select(string prompt, IList<object?> options, long defaultIndex = 1)
    {
        var opts = TextsOf(options);
        if (opts.Count == 0) throw new ArgumentException("select: options must not be empty");

        var current = Math.Clamp((int)defaultIndex - 1, 0, opts.Count - 1);

        if (!IsInteractive)
        {
            SysConsole.WriteLine($"{Cyan}?{Reset} {prompt} {Dim}→ {opts[current]}{Reset}");
            return opts[current];
        }

        SysConsole.WriteLine($"{Cyan}?{Reset} {prompt} {Dim}(↑/↓, Enter){Reset}");
        using var display = new LiveDisplay(Below(opts), hidesCursor: true);
        display.Draw(SelectText(opts, current));

        while (true)
        {
            var key = SysConsole.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.UpArrow && current > 0) current--;
            else if (key.Key == ConsoleKey.DownArrow && current < opts.Count - 1) current++;
            else if (key.Key is ConsoleKey.Enter or ConsoleKey.Escape)
            {
                display.Finish($"{Below(opts)}  {Dim}→ {opts[current]}{Reset}\n");
                return opts[current];
            }

            display.Draw(SelectText(opts, current));
        }
    }

    /// <summary>
    /// Multi-select via Space (toggle) and Enter (confirm). Returns a list of
    /// selected option strings. When stdin is redirected, returns the defaults.
    /// </summary>
    [NebraExport("multiselect")]
    public static List<object?> MultiSelect(string prompt, IList<object?> options, IList<object?>? defaults = null)
    {
        var opts = TextsOf(options);
        if (opts.Count == 0) throw new ArgumentException("multiselect: options must not be empty");

        var selected = new HashSet<int>();
        if (defaults != null)
        {
            foreach (var d in TextsOf(defaults))
            {
                var idx = opts.IndexOf(d);
                if (idx >= 0) selected.Add(idx);
            }
        }

        if (!IsInteractive)
        {
            var picks = selected.OrderBy(i => i).Select(i => (object?)opts[i]).ToList();
            SysConsole.WriteLine($"{Cyan}?{Reset} {prompt} {Dim}→ [{string.Join(", ", picks)}]{Reset}");
            return picks;
        }

        var current = 0;
        SysConsole.WriteLine($"{Cyan}?{Reset} {prompt} {Dim}(Space toggle, Enter confirm){Reset}");
        using var display = new LiveDisplay(Below(opts), hidesCursor: true);
        display.Draw(MultiSelectText(opts, selected, current));

        while (true)
        {
            var key = SysConsole.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.UpArrow && current > 0) current--;
            else if (key.Key == ConsoleKey.DownArrow && current < opts.Count - 1) current++;
            else if (key.Key == ConsoleKey.Spacebar)
            {
                if (!selected.Add(current)) selected.Remove(current);
            }
            else if (key.Key == ConsoleKey.A && (key.Modifiers & ConsoleModifiers.Control) != 0)
            {
                if (selected.Count == opts.Count) selected.Clear();
                else selected.UnionWith(Enumerable.Range(0, opts.Count));
            }
            else if (key.Key == ConsoleKey.Enter)
            {
                var picks = selected.OrderBy(i => i).Select(i => (object?)opts[i]).ToList();
                display.Finish($"{Below(opts)}  {Dim}→ [{string.Join(", ", picks)}]{Reset}\n");
                return picks;
            }

            display.Draw(MultiSelectText(opts, selected, current));
        }
    }

    /// <summary>
    /// Starts an animated spinner and returns a handle. Call <c>:stop(success, message)</c>
    /// to finalize. When the terminal is non-interactive, the spinner prints its
    /// message once and the returned handle is a no-op.
    /// </summary>
    [NebraExport("spinner")]
    public static Spinner StartSpinner(string message) => new(message, IsInteractive);

    /// <summary>
    /// Starts a progress bar and returns a handle. Call <c>:update(current)</c>,
    /// <c>:increment()</c>, or <c>:finish()</c> to advance.
    /// </summary>
    [NebraExport("progress")]
    public static ProgressBar StartProgress(long total, string? message = null)
        => new(total, message ?? "", IsInteractive);

    private static List<string> TextsOf(IList<object?> options) => options.Select((option, index) => ValueText.Of(option, $"option {index + 1}")).ToList();

    private static string SelectText(List<string> opts, int current)
    {
        var buf = new StringBuilder();
        for (var i = 0; i < opts.Count; i++)
        {
            buf.Append("\x1b[2K\r");
            if (i == current) buf.Append($"{Cyan}❯ {opts[i]}{Reset}");
            else buf.Append($"  {Dim}{opts[i]}{Reset}");
            buf.Append('\n');
        }
        buf.Append($"\x1b[{opts.Count}A");
        return buf.ToString();
    }

    private static string MultiSelectText(List<string> opts, HashSet<int> selected, int current)
    {
        var buf = new StringBuilder();
        for (var i = 0; i < opts.Count; i++)
        {
            buf.Append("\x1b[2K\r");
            var pointer = i == current ? $"{Cyan}❯{Reset}" : " ";
            var mark = selected.Contains(i) ? $"{Green}◉{Reset}" : $"{Dim}○{Reset}";
            var label = i == current ? $"{Cyan}{opts[i]}{Reset}" : opts[i];
            buf.Append($"{pointer} {mark} {label}\n");
        }
        buf.Append($"\x1b[{opts.Count}A");
        return buf.ToString();
    }

    /// <summary>Moves from the first of <paramref name="opts"/>, where drawing them ends, to the line below the last.</summary>
    private static string Below(List<string> opts) => $"\x1b[{opts.Count}B\r";
}

/// <summary>
/// Animated spinner handle returned by <see cref="ConsoleLib.StartSpinner"/>.
/// Drives a background animation thread until <see cref="Stop"/> or
/// <see cref="Finish"/> finalizes the line.
/// </summary>
[NebraExport("Spinner", WritesOutput = true)]
public sealed class Spinner
{
    private static readonly string[] Frames =
    [
        "⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"
    ];

    private readonly Thread? _thread;
    private readonly CancellationTokenSource _cts = new();
    private volatile string _message;
    private readonly LiveDisplay? _display;
    private int _stopped;

    internal Spinner(string message, bool interactive)
    {
        _message = message;

        if (!interactive)
        {
            SysConsole.WriteLine($"{ConsoleLib.Cyan}…{ConsoleLib.Reset} {message}");
            return;
        }

        _display = new LiveDisplay("\n", hidesCursor: true);
        _thread = new Thread(Run) { IsBackground = true };
        _thread.Start();
    }

    [NebraExport("update")]
    public void Update(string message) => _message = message;

    [NebraExport("stop")]
    public void Stop(bool success = true, string? message = null) => Finalize(success, message);

    [NebraExport("succeed")]
    public void Succeed(string? message = null) => Finalize(true, message);

    [NebraExport("fail")]
    public void Fail(string? message = null) => Finalize(false, message);

    private void Finalize(bool success, string? message)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        var marker = success ? $"{ConsoleLib.Green}✓{ConsoleLib.Reset}" : $"{ConsoleLib.Red}✗{ConsoleLib.Reset}";
        var line = $"{marker} {message ?? _message}";
        if (_display == null)
        {
            SysConsole.WriteLine(line);
            return;
        }

        _cts.Cancel();
        _thread?.Join();
        _display.Finish($"\r\x1b[2K{line}\n");
    }

    private void Run()
    {
        var i = 0;
        while (!_cts.IsCancellationRequested)
        {
            var frame = Frames[i++ % Frames.Length];
            _display!.Draw($"\r\x1b[2K{ConsoleLib.Cyan}{frame}{ConsoleLib.Reset} {_message}");
            try { Thread.Sleep(80); } catch { break; }
        }
    }
}

/// <summary>
/// Progress bar handle returned by <see cref="ConsoleLib.StartProgress"/>.
/// Renders a bar of width 30 with percentage and optional message.
/// </summary>
[NebraExport("ProgressBar", WritesOutput = true)]
public sealed class ProgressBar
{
    private readonly long _total;
    private long _current;
    private string _message;
    private readonly LiveDisplay? _display;
    private int _finished;

    internal ProgressBar(long total, string message, bool interactive)
    {
        _total = total <= 0 ? 1 : total;
        _message = message;
        if (interactive) _display = new LiveDisplay("\n", hidesCursor: false);
        Render();
    }

    [NebraExport("update")]
    public void Update(long current, string? message = null)
    {
        _current = current;
        if (message != null) _message = message;
        Render();
    }

    [NebraExport("increment")]
    public void Increment(long step = 1)
    {
        _current += step;
        Render();
    }

    [NebraExport("setMessage")]
    public void SetMessage(string message)
    {
        _message = message;
        Render();
    }

    [NebraExport("finish")]
    public void Finish(string? message = null)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0) return;
        _current = _total;
        if (message != null) _message = message;
        Render(final: true);
    }

    private void Render(bool final = false)
    {
        const int width = 30;
        var ratio = (double)Math.Clamp(_current, 0, _total) / _total;
        var filled = (int)Math.Round(ratio * width);
        var bar = new string('█', filled) + new string('░', width - filled);
        var pct = (int)Math.Round(ratio * 100);
        var line = $"{ConsoleLib.Cyan}{bar}{ConsoleLib.Reset} {pct,3}% {_message}";
        if (_display == null)
        {
            if (final) SysConsole.WriteLine(line);
        }
        else if (final)
        {
            _display.Finish($"\r\x1b[2K{line}\n");
        }
        else
        {
            _display.Draw($"\r\x1b[2K{line}");
        }
    }
}
