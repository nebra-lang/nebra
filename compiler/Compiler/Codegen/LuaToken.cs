using Nebra.Syntax;

namespace Nebra.Compiler.Codegen;

internal enum LuaTokenKind { Name, Keyword, Value, Symbol, End }

/// <summary>A word, literal or symbol of generated Lua, with the line it starts on, counted from 0.</summary>
/// <param name="Text">The text of the token, which is empty for a literal.</param>
internal readonly record struct LuaToken(LuaTokenKind Kind, string Text, int Line)
{
    private static readonly string[] LongSymbols = ["...", "..", "==", "~=", "<=", ">=", "//", "::", "<<", ">>"];

    /// <summary>The position of the first character of the token.</summary>
    public int Start { get; private init; }

    public int Length { get; private init; }

    /// <summary>The line the token ends on, which is another one than it starts on for some strings.</summary>
    public int LastLine { get; private init; }

    /// <summary>Whether a value may end with the token, so one behind it does not belong to that value unless it is an operator.</summary>
    public bool EndsValue => Kind is LuaTokenKind.Name or LuaTokenKind.Value || Text is ")" or "]" or "}" or "end" or "...";

    /// <summary>The tokens of <paramref name="lua"/> without its comments, closed by one of the kind <see cref="LuaTokenKind.End"/>.</summary>
    public static List<LuaToken> In(string lua)
    {
        var tokens = new List<LuaToken>();
        var line = 0;
        for (var index = 0; index < lua.Length;)
        {
            var character = lua[index];
            if (character == '\n') line++;
            if (char.IsWhiteSpace(character))
            {
                index++;
                continue;
            }

            var start = index;
            var kind = LuaTokenKind.Symbol;
            var level = character == '[' ? TextScanner.LongBracketLevel(lua, index) : -1;
            if (character == '-' && lua.AsSpan(index).StartsWith("--"))
            {
                level = TextScanner.LongBracketLevel(lua, index + 2);
                index = level < 0 ? TextScanner.EndOfLine(lua, index) : TextScanner.EndOfLongBracket(lua, index + level + 4, level, out _);
                line += lua.AsSpan(start, index - start).Count('\n');
                continue;
            }

            if (IsWord(character) && !char.IsAsciiDigit(character))
            {
                while (index < lua.Length && IsWord(lua[index])) index++;
                kind = LuaTokenKind.Name;
            }
            else if (char.IsAsciiDigit(character) || character == '.' && index + 1 < lua.Length && char.IsAsciiDigit(lua[index + 1]))
            {
                index = EndOfNumber(lua, index);
                kind = LuaTokenKind.Value;
            }
            else if (character is '"' or '\'')
            {
                index = TextScanner.EndOfString(lua, index + 1, character, out _);
                kind = LuaTokenKind.Value;
            }
            else if (level >= 0)
            {
                index = TextScanner.EndOfLongBracket(lua, index + level + 2, level, out _);
                kind = LuaTokenKind.Value;
            }
            else
            {
                index += LongSymbols.FirstOrDefault(symbol => string.CompareOrdinal(lua, start, symbol, 0, symbol.Length) == 0)?.Length ?? 1;
            }

            var text = kind == LuaTokenKind.Value ? "" : lua[start..index];
            if (kind == LuaTokenKind.Name && LuaLimits.Keywords.Contains(text)) kind = LuaTokenKind.Keyword;
            if (kind == LuaTokenKind.Name && text is "nil" or "true" or "false") kind = LuaTokenKind.Value;
            var lastLine = line + lua.AsSpan(start, index - start).Count('\n');
            tokens.Add(new LuaToken(kind, text, line) { Start = start, Length = index - start, LastLine = lastLine });
            line = lastLine;
        }

        tokens.Add(new LuaToken(LuaTokenKind.End, "", line));
        return tokens;
    }

    /// <summary>Whether a name can hold <paramref name="character"/>. LuaJIT also takes letters outside of ASCII.</summary>
    public static bool IsWord(char character) => character == '_' || char.IsAsciiLetterOrDigit(character) || !char.IsAscii(character);

    private static int EndOfNumber(string lua, int start)
    {
        var index = start;
        while (index < lua.Length && (char.IsAsciiLetterOrDigit(lua[index]) || lua[index] == '.' || lua[index] is '+' or '-' && IsExponent(lua, start, index - 1))) index++;
        return index;
    }

    private static bool IsExponent(string lua, int start, int index)
    {
        var isHexadecimal = lua.AsSpan(start).StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return isHexadecimal ? lua[index] is 'p' or 'P' : lua[index] is 'e' or 'E';
    }
}
