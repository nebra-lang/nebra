using System.Globalization;
using System.Text;
using Nebra.IR;

namespace Nebra.Syntax;

/// <summary>An escape sequence no string can contain, as a range of the text it was found in.</summary>
internal readonly record struct InvalidEscape(int Start, int End, string Message);

/// <summary>Turns the text of a string as written into the value it has.</summary>
internal static class StringEscapes
{
    private const string Braces = "`{}";

    /// <summary>
    /// The value of <paramref name="text"/>, the content of a quoted or, if
    /// <paramref name="isInterpolated"/>, of a backtick string. Every line break counts as
    /// <c>\n</c>, whatever the file uses.
    /// </summary>
    public static string Decode(string text, bool isInterpolated, Action<InvalidEscape> report)
    {
        if (text.AsSpan().IndexOfAny('\\', '\r') < 0) return text;

        var value = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            var start = index;
            var character = text[index++];
            if (character is '\r' or '\n')
            {
                index = AfterLineBreak(text, start);
                value.Append('\n');
                continue;
            }

            if (character != '\\')
            {
                value.Append(character);
                continue;
            }

            if (index < text.Length && DecodeEscape(text, ref index, isInterpolated, value) is { } problem)
                report(new InvalidEscape(start, index, problem));
        }

        return value.ToString();
    }

    /// <summary>
    /// The content of a long string with its brackets removed: a line break right after the opening
    /// bracket is not part of it.
    /// </summary>
    public static string DecodeLong(string text)
    {
        var level = TextScanner.LongBracketLevel(text, 0);
        var end = TextScanner.EndOfLongBracket(text, level + 2, level, out var isClosed);
        var content = text[(level + 2)..(isClosed ? end - level - 2 : end)];
        if (content.Length > 0 && content[0] is '\r' or '\n') content = content[AfterLineBreak(content, 0)..];
        return NormalizeLineBreaks(content);
    }

    private static string NormalizeLineBreaks(string text)
    {
        return text.Contains('\r') ? text.Replace("\r\n", "\n").Replace('\r', '\n') : text;
    }

    private static int AfterLineBreak(string text, int index)
    {
        return text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n' ? index + 2 : index + 1;
    }

    /// <summary>Appends the value of the escape whose first character after the backslash is at <paramref name="index"/>, or says what is wrong with it.</summary>
    private static string? DecodeEscape(string text, ref int index, bool isInterpolated, StringBuilder value)
    {
        var character = text[index++];
        switch (character)
        {
            case 'a': value.Append('\a'); return null;
            case 'b': value.Append('\b'); return null;
            case 'f': value.Append('\f'); return null;
            case 'n': value.Append('\n'); return null;
            case 'r': value.Append('\r'); return null;
            case 't': value.Append('\t'); return null;
            case 'v': value.Append('\v'); return null;
            case '\\' or '"' or '\'':
                value.Append(character);
                return null;
            case '\r' or '\n':
                index = AfterLineBreak(text, index - 1);
                value.Append('\n');
                return null;
            case 'z':
                while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
                return null;
            case 'x':
                return DecodeHexadecimal(text, ref index, value);
            case 'u':
                return DecodeCodePoint(text, ref index, value);
            case >= '0' and <= '9':
                return DecodeDecimal(text, ref index, value);
            default:
                value.Append(character);
                return isInterpolated && Braces.Contains(character) ? null : $"invalid escape sequence `\\{character}`";
        }
    }

    private static string? DecodeHexadecimal(string text, ref int index, StringBuilder value)
    {
        var start = index;
        while (index < text.Length && index - start < 2 && char.IsAsciiHexDigit(text[index])) index++;
        if (index - start < 2) return "`\\x` needs two hexadecimal digits";

        value.Append(LuaString.Byte(int.Parse(text.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
        return null;
    }

    private static string? DecodeDecimal(string text, ref int index, StringBuilder value)
    {
        var start = index - 1;
        while (index < text.Length && index - start < 3 && char.IsAsciiDigit(text[index])) index++;
        var code = int.Parse(text.AsSpan(start, index - start), NumberStyles.None, CultureInfo.InvariantCulture);
        if (code > 255) return $"`\\{code}` is no byte; a decimal escape goes up to 255";

        value.Append(LuaString.Byte(code));
        return null;
    }

    private static string? DecodeCodePoint(string text, ref int index, StringBuilder value)
    {
        var start = index + 1;
        if (index >= text.Length || text[index] != '{') return "`\\u` needs a code point in braces, such as `\\u{20AC}`";

        index = start;
        while (index < text.Length && char.IsAsciiHexDigit(text[index])) index++;
        var digits = text.AsSpan(start, index - start);
        if (digits.IsEmpty || index >= text.Length || text[index] != '}') return "`\\u` needs a code point in braces, such as `\\u{20AC}`";

        index++;
        if (!uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var codePoint) || codePoint > int.MaxValue)
            return "the code point is too large; `\\u` goes up to `\\u{7FFFFFFF}`";

        LuaString.AppendCodePoint(value, codePoint);
        return null;
    }
}
