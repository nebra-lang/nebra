using System.Globalization;
using System.Text;

namespace Nebra.IR;

/// <summary>
/// Text of a string literal. Lua strings are bytes, the compiler reads its source as Unicode text.
/// A byte above 127 written as an escape such as <c>\xff</c> need not be valid UTF-8, so it is kept
/// as a low surrogate of its own, which no valid text contains, and written back as an escape.
/// </summary>
public static class LuaString
{
    private const char ByteMarker = '\uDC00';

    /// <summary>The character standing for the byte <paramref name="value"/> of an escape sequence.</summary>
    public static char Byte(int value) => value < 0x80 ? (char)value : (char)(ByteMarker + value);

    /// <summary>
    /// <paramref name="value"/> as it is handed to a running Lua: text, or its bytes if some of them
    /// are no UTF-8.
    /// </summary>
    public static object ToLua(string value)
    {
        if (!Enumerable.Range(0, value.Length).Any(index => IsByte(value, index))) return value;

        var bytes = new List<byte>(value.Length);
        for (var index = 0; index < value.Length;)
        {
            var end = index;
            while (end < value.Length && !IsByte(value, end)) end++;
            bytes.AddRange(Encoding.UTF8.GetBytes(value[index..end]));
            for (index = end; index < value.Length && IsByte(value, index); index++) bytes.Add((byte)(value[index] - ByteMarker));
        }

        return bytes.ToArray();
    }

    /// <summary>The text whose <see cref="ToLua"/> gives <paramref name="bytes"/>.</summary>
    public static string FromLua(byte[] bytes) => string.Concat(bytes.Select(value => Byte(value)));

    /// <summary>Whether the character at <paramref name="index"/> stands for a byte, see <see cref="Byte"/>.</summary>
    private static bool IsByte(string value, int index) => value[index] is >= '\uDC80' and <= '\uDCFF' && (index == 0 || !char.IsHighSurrogate(value[index - 1]));

    /// <summary>
    /// Appends the bytes Lua encodes the code point <paramref name="value"/> to, which may be any
    /// value below 2^31, so also ones that are no Unicode characters.
    /// </summary>
    public static void AppendCodePoint(StringBuilder text, uint value)
    {
        if (Rune.IsValid(value))
        {
            text.Append(new Rune(value).ToString());
            return;
        }

        var continuation = new Stack<int>();
        var limit = 0x3fu;
        do
        {
            continuation.Push((int)(0x80 | (value & 0x3f)));
            value >>= 6;
            limit >>= 1;
        } while (value > limit);

        text.Append(Byte((int)((~limit << 1) | value) & 0xff));
        while (continuation.Count > 0) text.Append(Byte(continuation.Pop()));
    }

    /// <summary>Whether <paramref name="value"/> holds only characters that are one byte in Lua.</summary>
    public static bool IsAscii(string value) => value.All(char.IsAscii);

    /// <summary><paramref name="value"/> as a Lua string literal in double quotes.</summary>
    public static string Quote(string value) => "\"" + Escape(value) + "\"";

    /// <summary><paramref name="value"/> as it is written between the quotes of a Lua string literal.</summary>
    public static string Escape(string value)
    {
        var escaped = new StringBuilder(value.Length + 2);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            switch (character)
            {
                case '\\':
                    escaped.Append("\\\\");
                    break;
                case '"':
                    escaped.Append("\\\"");
                    break;
                case '\n':
                    escaped.Append("\\n");
                    break;
                case '\r':
                    escaped.Append("\\r");
                    break;
                case '\t':
                    escaped.Append("\\t");
                    break;
                case < ' ' or '\x7f':
                    AppendByte(escaped, character, value, index);
                    break;
                case var _ when IsByte(value, index):
                    AppendByte(escaped, character - ByteMarker, value, index);
                    break;
                default:
                    escaped.Append(character);
                    break;
            }
        }

        return escaped.ToString();
    }

    private static void AppendByte(StringBuilder escaped, int value, string text, int index)
    {
        var isFollowedByDigit = index + 1 < text.Length && char.IsAsciiDigit(text[index + 1]);
        escaped.Append('\\').Append(value.ToString(isFollowedByDigit ? "D3" : "D", CultureInfo.InvariantCulture));
    }
}
