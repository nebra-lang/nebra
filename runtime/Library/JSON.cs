using System.Buffers;
using System.Collections;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Nebra.Runtime.Bindings;

namespace Nebra.Runtime.Library;

[NebraExport("json")]
public sealed class JSON
{
    /// <summary>The nesting <c>decode</c> accepts; the time the parser takes grows with its square.</summary>
    private const int MaxDecodedDepth = 10000;

    private const string NestedTooDeeply = "the value is nested too deeply";

    /// <summary>
    /// Encodes a value tree to a JSON string. Pass <c>pretty = true</c> to
    /// get indented output.
    /// </summary>
    [NebraExport("encode")]
    public static string Encode(object? value, bool pretty = false)
    {
        var options = new JsonWriterOptions
        {
            Indented = pretty,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            MaxDepth = int.MaxValue
        };

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, options))
        {
            WriteValue(writer, value);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Decodes a JSON string into a value tree. Objects become tables with
    /// string keys; arrays become 1-indexed array-tables.
    /// </summary>
    [NebraExport("decode")]
    public static object? Decode(byte[] json)
    {
        var text = json.AsMemory();
        while (text.Span.StartsWith(Encoding.UTF8.Preamble)) text = text[Encoding.UTF8.Preamble.Length..];
        if (FirstInvalidByte(text.Span) is { } invalid) throw new FormatException($"{PlaceOf(text.Span, invalid)}: the text is not valid UTF-8 here");

        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = MaxDecodedDepth });
            return ReadElement(document.RootElement);
        }
        catch (JsonException exception)
        {
            throw new FormatException(DescribeSyntaxError(exception));
        }
        catch (InvalidOperationException) when (FirstUnreadableText(text.Span) is { } unreadable)
        {
            throw new FormatException($"{PlaceOf(text.Span, unreadable)}: an escape in this text, such as \\ud83d, is only half of a character");
        }
    }

    private static int? FirstInvalidByte(ReadOnlySpan<byte> text)
    {
        if (Utf8.IsValid(text)) return null;

        var position = 0;
        while (Rune.DecodeFromUtf8(text[position..], out _, out var length) == OperationStatus.Done) position += length;
        return position;
    }

    /// <summary>Where the first name or value begins whose escapes stand for no text, or <c>null</c> when all of them do.</summary>
    private static int? FirstUnreadableText(ReadOnlySpan<byte> text)
    {
        var reader = new Utf8JsonReader(text, new JsonReaderOptions { MaxDepth = MaxDecodedDepth });
        while (reader.Read())
        {
            if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName)) continue;

            try
            {
                reader.GetString();
            }
            catch (InvalidOperationException)
            {
                return (int)reader.TokenStartIndex;
            }
        }

        return null;
    }

    private static string PlaceOf(ReadOnlySpan<byte> text, int position)
    {
        var before = text[..position];
        return PlaceOf(before.Count((byte)'\n'), position - before.LastIndexOf((byte)'\n') - 1);
    }

    /// <summary>Names a place counted from 1, as editors do.</summary>
    private static string PlaceOf(long? line, long? column) => $"invalid JSON in line {line + 1}, column {column + 1}";

    [NebraExport("pretty")]
    public static string Pretty(object? value) => Encode(value, pretty: true);

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new InvalidOperationException(NestedTooDeeply);

        switch (value)
        {
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool condition:
                writer.WriteBooleanValue(condition);
                break;
            case long integer:
                writer.WriteNumberValue(integer);
                break;
            case double number when double.IsNaN(number):
                throw new ArgumentException("NaN has no JSON form");
            case double number when double.IsInfinity(number):
                throw new ArgumentException("an infinite number has no JSON form");
            case double number:
                writer.WriteNumberValue(number);
                break;
            case byte[]:
                throw new ArgumentException("a string that is not valid UTF-8 has no JSON form");
            case IDictionary<string, object?> fields:
                writer.WriteStartObject();
                foreach (var (key, field) in fields)
                {
                    writer.WritePropertyName(key);
                    WriteValue(writer, field);
                }
                writer.WriteEndObject();
                break;
            case IList items:
                writer.WriteStartArray();
                foreach (var item in items) WriteValue(writer, item);
                writer.WriteEndArray();
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static object? ReadElement(JsonElement element)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new InvalidOperationException(NestedTooDeeply);

        switch (element.ValueKind)
        {
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.String:
                return element.GetString();
            case JsonValueKind.Number:
                if (element.TryGetInt64(out var l)) return l;
                return element.GetDouble();
            case JsonValueKind.Array:
                return element.EnumerateArray().Select(ReadElement).ToList();
            case JsonValueKind.Object:
                var fields = new Dictionary<string, object?>();
                foreach (var property in element.EnumerateObject())
                    fields[property.Name] = ReadElement(property.Value);
                return fields;
            default:
                return null;
        }
    }

    private static string DescribeSyntaxError(JsonException exception)
    {
        var place = PlaceOf(exception.LineNumber, exception.BytePositionInLine);
        var details = exception.Message.IndexOf(" LineNumber:", StringComparison.Ordinal);
        return $"{place}: {(details < 0 ? exception.Message : exception.Message[..details])}";
    }
}
