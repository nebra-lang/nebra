namespace Nebra.Syntax;

/// <summary>
/// Finds where strings, comments and the code of interpolated strings end in a source text. Used by
/// the lexer, by the visitor that splits interpolated strings and by the language server, so all of
/// them agree.
/// </summary>
internal static class TextScanner
{
    /// <summary>
    /// The end of a quoted string whose content starts at <paramref name="start"/>: the position
    /// after its closing <paramref name="quote"/>, or of the line break or end it is cut off by.
    /// </summary>
    public static int EndOfString(string text, int start, char quote, out bool isClosed)
    {
        var index = start;
        while (index < text.Length && text[index] is not ('\r' or '\n'))
        {
            var character = text[index];
            index = character == '\\' ? EndOfEscape(text, index) : index + 1;
            if (character != quote) continue;

            isClosed = true;
            return index;
        }

        isClosed = false;
        return Math.Min(index, text.Length);
    }

    /// <summary>
    /// The number of <c>=</c> in the opening bracket of a long string or comment at
    /// <paramref name="start"/>, such as 1 for <c>[=[</c>, or -1 where there is none.
    /// </summary>
    public static int LongBracketLevel(string text, int start)
    {
        if (start >= text.Length || text[start] != '[') return -1;

        var index = start + 1;
        while (index < text.Length && text[index] == '=') index++;
        return index < text.Length && text[index] == '[' ? index - start - 1 : -1;
    }

    /// <summary>The position after the closing bracket of the long string or comment whose content starts at <paramref name="start"/>.</summary>
    public static int EndOfLongBracket(string text, int start, int level, out bool isClosed)
    {
        var closing = "]" + new string('=', level) + "]";
        var index = text.IndexOf(closing, start, StringComparison.Ordinal);
        isClosed = index >= 0;
        return isClosed ? index + closing.Length : text.Length;
    }

    /// <summary>The position of the line break ending the line <paramref name="start"/> is in, or of the end of the text.</summary>
    public static int EndOfLine(string text, int start)
    {
        var length = text.AsSpan(start).IndexOfAny('\r', '\n');
        return length < 0 ? text.Length : start + length;
    }

    /// <summary>The position after the closing backtick of the interpolated string whose content starts at <paramref name="start"/>.</summary>
    public static int EndOfInterpolatedString(string text, int start, out bool isClosed)
    {
        var index = start;
        while (index < text.Length)
        {
            switch (text[index])
            {
                case '\\':
                    index = EndOfEscape(text, index);
                    continue;
                case '`':
                    isClosed = true;
                    return index + 1;
                case '{' when EndOfCode(text, index + 1) is var end and >= 0:
                    index = end + 1;
                    continue;
                default:
                    index++;
                    continue;
            }
        }

        isClosed = false;
        return text.Length;
    }

    /// <summary>
    /// The position of the brace closing the code that starts at <paramref name="start"/>, or -1. A
    /// brace in a string or a comment of that code does not count.
    /// </summary>
    public static int EndOfCode(string text, int start)
    {
        var depth = 1;
        var index = start;
        while (index < text.Length)
        {
            var character = text[index];
            switch (character)
            {
                case '{':
                    depth++;
                    index++;
                    break;
                case '}':
                    if (--depth == 0) return index;
                    index++;
                    break;
                case '"' or '\'':
                    index = EndOfString(text, index + 1, character, out _);
                    break;
                case '`':
                    index = EndOfInterpolatedString(text, index + 1, out _);
                    break;
                case '[' when LongBracketLevel(text, index) is var level and >= 0:
                    index = EndOfLongBracket(text, index + level + 2, level, out _);
                    break;
                case '-' when index + 1 < text.Length && text[index + 1] == '-':
                    index = LongBracketLevel(text, index + 2) is var commentLevel and >= 0
                        ? EndOfLongBracket(text, index + commentLevel + 4, commentLevel, out _)
                        : EndOfLine(text, index);
                    break;
                default:
                    index++;
                    break;
            }
        }

        return -1;
    }

    /// <summary>The 1-based line and 0-based column of <paramref name="offset"/> in a text starting at <paramref name="line"/> and <paramref name="column"/>.</summary>
    public static (int Line, int Column) PositionOf(string text, int offset, int line, int column)
    {
        var before = text.AsSpan(0, Math.Min(offset, text.Length));
        var lastNewline = before.LastIndexOf('\n');
        return lastNewline < 0 ? (line, column + offset) : (line + before.Count('\n'), offset - lastNewline - 1);
    }

    /// <summary>The position after the escape sequence at <paramref name="start"/>, as far as it matters for where a string ends.</summary>
    public static int EndOfEscape(string text, int start)
    {
        var index = start + 2;
        if (index >= text.Length) return text.Length;

        switch (text[start + 1])
        {
            case '\r' when text[index] == '\n':
                return index + 1;
            case 'z':
                while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
                return index;
            case 'u' when text[index] == '{':
                do index++; while (index < text.Length && char.IsAsciiHexDigit(text[index]));
                return index < text.Length && text[index] == '}' ? index + 1 : index;
            default:
                return index;
        }
    }
}
