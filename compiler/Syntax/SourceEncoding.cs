using System.Text;
using Nebra.IR;

namespace Nebra.Syntax;

/// <summary>Reads source files. Lua takes a file as bytes, so one that is not valid UTF-8 keeps its bytes in strings.</summary>
public static class SourceEncoding
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// The text of the file at <paramref name="path"/>. A byte that is no UTF-8 becomes the character
    /// <see cref="LuaString.Byte"/> gives it, as if it had been written as an escape such as <c>\xff</c>.
    /// The lines are those Lua counts, see <see cref="LineEnds"/>.
    /// </summary>
    public static string Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble) || bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble)) return LineEnds.AsLuaCounts(File.ReadAllText(path));

        return Decode(bytes);
    }

    internal static string Decode(ReadOnlySpan<byte> bytes) => LineEnds.AsLuaCounts(DecodeText(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes));

    /// <summary>The text of <paramref name="bytes"/>, which may be any string of Lua.</summary>
    internal static string DecodeText(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return DecodeWithRawBytes(bytes);
        }
    }

    private static string DecodeWithRawBytes(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder(bytes.Length);
        while (!bytes.IsEmpty)
        {
            var isValid = Rune.DecodeFromUtf8(bytes, out var rune, out var length) == System.Buffers.OperationStatus.Done;
            if (isValid) text.Append(rune.ToString());
            else foreach (var value in bytes[..length]) text.Append(LuaString.Byte(value));

            bytes = bytes[length..];
        }

        return text.ToString();
    }
}
