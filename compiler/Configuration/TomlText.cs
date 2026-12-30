using System.Text;
using Tomlyn.Syntax;

namespace Nebra.Configuration;

/// <summary>Reads and writes the pieces of TOML text that are handled without the serializer.</summary>
internal static class TomlText
{
    /// <summary>The parts of a possibly dotted key, without quotes: <c>a."b.c"</c> is <c>a</c> and <c>b.c</c>.</summary>
    public static List<string> PartsOf(KeySyntax? key)
    {
        if (key?.Key == null) return [];
        return [PartOf(key.Key), .. key.DotKeys.Select(dotted => PartOf(dotted.Key))];
    }

    private static string PartOf(BareKeyOrStringValueSyntax? part)
    {
        return part switch
        {
            StringValueSyntax text => text.Value ?? "",
            BareKeySyntax bare => bare.Key?.Text ?? "",
            _ => "",
        };
    }

    /// <summary><paramref name="name"/> as a key, quoted only when it has to be.</summary>
    public static string Key(string name)
    {
        return BareKeySyntax.IsBareKey(name) ? name : Quote(name);
    }

    /// <summary><paramref name="text"/> as a basic string.</summary>
    public static string Quote(string text)
    {
        var quoted = new StringBuilder("\"");
        foreach (var character in text)
        {
            if (character is '"' or '\\') quoted.Append('\\').Append(character);
            else if (char.IsControl(character)) quoted.Append($"\\u{(int)character:X4}");
            else quoted.Append(character);
        }

        return quoted.Append('"').ToString();
    }
}
