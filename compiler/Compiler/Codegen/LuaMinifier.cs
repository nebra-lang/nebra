using System.Text;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// Takes the comments and the white space out of generated Lua that Lua can read it without. Every
/// statement stays on a line of its own, so errors and source maps name the same places as before.
/// </summary>
internal sealed class LuaMinifier
{
    /// <summary>Symbols a value or a name has to follow, so that the statement they stand in goes on behind them.</summary>
    private static readonly HashSet<string> Openings =
    [
        "(", "[", "{", ",", "=", "+", "-", "*", "/", "%", "^", "#", "&", "|", "~", "<<", ">>", "//", "..", "==", "~=", "<", "<=", ">=", ".", ":",
        "and", "or", "not",
    ];

    /// <summary>Symbols no statement starts with, so that the one before them goes on.</summary>
    private static readonly HashSet<string> Continuations =
    [
        ")", "]", "}", ",", "=", "+", "-", "*", "/", "%", "^", "&", "|", "~", "<<", ">>", "//", "..", "==", "~=", "<", "<=", ">", ">=", ".", ":",
        "and", "or",
    ];

    /// <summary>The first two characters of every symbol and comment that two symbols next to each other could turn into.</summary>
    private static readonly HashSet<(char, char)> Pairs =
    [
        ('-', '-'), ('.', '.'), ('[', '['), ('[', '='), ('<', '<'), ('<', '='), ('>', '>'), ('>', '='), ('=', '='), ('~', '='), ('/', '/'), (':', ':'),
    ];

    private readonly string _lua;
    private readonly int[] _sourceLines;
    private readonly StringBuilder _output = new();
    private readonly List<int> _outputSourceLines = [];

    private LuaMinifier(string lua, int[] sourceLines)
    {
        _lua = lua;
        _sourceLines = sourceLines;
    }

    /// <summary>
    /// The shorter text of <paramref name="lua"/>, and the source line of every line it has, which
    /// <paramref name="sourceLines"/> holds for the lines of <paramref name="lua"/>.
    /// </summary>
    public static (string Lua, int[] SourceLines) Minify(string lua, int[] sourceLines)
    {
        var minifier = new LuaMinifier(lua, sourceLines);
        minifier.Write(LuaToken.In(lua));
        return (minifier._output.ToString(), minifier._outputSourceLines.ToArray());
    }

    private void Write(List<LuaToken> tokens)
    {
        for (var index = 0; index < tokens.Count - 1; index++)
        {
            var token = tokens[index];
            if (index == 0) StartLine(token.Line);
            else Separate(tokens[index - 1], token);

            _output.Append(_lua, token.Start, token.Length);
            for (var line = token.Line + 1; line <= token.LastLine; line++) _outputSourceLines.Add(SourceLineOf(line));
        }

        if (_output.Length > 0) _output.Append('\n');
        StartLine(tokens[^1].Line);
    }

    private void Separate(LuaToken previous, LuaToken token)
    {
        if (token.Line > previous.LastLine && !IsJoined(previous, token))
        {
            _output.Append('\n');
            StartLine(token.Line);
        }
        else if (NeedsSpace(previous, token))
        {
            _output.Append(' ');
        }
    }

    private void StartLine(int line) => _outputSourceLines.Add(SourceLineOf(line));

    private int SourceLineOf(int line) => _sourceLines.ElementAtOrDefault(line);

    /// <summary>Whether two tokens on different lines belong to one statement and to the same line of the source.</summary>
    private bool IsJoined(LuaToken previous, LuaToken token) =>
        (Openings.Contains(previous.Text) || Continuations.Contains(token.Text)) && SourceLineOf(token.Line) == _outputSourceLines[^1];

    /// <summary>Whether Lua would read two tokens without a space between them as others.</summary>
    private bool NeedsSpace(LuaToken previous, LuaToken token)
    {
        var (last, next) = (_lua[previous.Start + previous.Length - 1], _lua[token.Start]);
        if (IsNumber(previous) && (LuaToken.IsWord(next) || next == '.' || next is '+' or '-' && last is 'e' or 'E' or 'p' or 'P')) return true;
        return LuaToken.IsWord(last) && LuaToken.IsWord(next) || Pairs.Contains((last, next));
    }

    private bool IsNumber(LuaToken token) => token.Kind == LuaTokenKind.Value && (_lua[token.Start] == '.' || char.IsAsciiDigit(_lua[token.Start]));
}
