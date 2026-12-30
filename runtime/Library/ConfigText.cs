using System.Collections;
using System.Globalization;
using System.Text;
using Nebra.Runtime.Bindings;

namespace Nebra.Runtime.Library;

/// <summary>
/// Writes a table of a script as the text of a <c>nebra.toml</c>. A table without entries does not
/// tell whether it is a list, so the settings that are lists are known here.
/// </summary>
internal static class ConfigText
{
    /// <summary>The settings before the first section that everybody looks for at the top.</summary>
    private static readonly string[] FirstSettings = ["name", "version", "target", "source", "output", "entry"];

    /// <summary>The settings that are lists, with the section they are in.</summary>
    internal static readonly IReadOnlySet<string> Lists = new HashSet<string>(StringComparer.Ordinal)
    {
        "extends", "globals", "annotations",
        "scripts.pre_build", "scripts.post_build", "scripts.pre_install", "scripts.post_install",
        "code.libs", "code.auto_imports", "stdlib.disabled", "test.dirs", "test.patterns",
    };

    /// <summary>The settings that look like a number and are a text.</summary>
    private static readonly string[] NumberLikeTexts = ["target", "version"];

    /// <summary>The section whose settings, named by the project, are all lists.</summary>
    private const string SectionOfLists = "sides";

    public static string Of(IDictionary<string, object?> settings)
    {
        var text = new StringBuilder();
        var sections = settings.Where(setting => setting.Value is IDictionary<string, object?> && !Lists.Contains(setting.Key)).ToList();

        foreach (var (name, value) in Ordered(settings.Except(sections))) AppendSetting(text, "", name, value);
        foreach (var (name, values) in Ordered(sections))
        {
            text.Append(text.Length > 0 ? "\n" : "").Append('[').Append(Key(name)).Append("]\n");
            foreach (var (key, value) in Ordered((IDictionary<string, object?>)values!)) AppendSetting(text, name, key, value);
        }

        return text.ToString();
    }

    /// <summary>The order of a table is another one in every run of Lua, which would show up as changes of the file.</summary>
    private static IEnumerable<KeyValuePair<string, object?>> Ordered(IEnumerable<KeyValuePair<string, object?>> settings)
    {
        return settings.OrderBy(setting => Array.IndexOf(FirstSettings, setting.Key) is >= 0 and var index ? index : FirstSettings.Length)
            .ThenBy(setting => setting.Key, StringComparer.Ordinal);
    }

    private static void AppendSetting(StringBuilder text, string section, string key, object? value)
    {
        var isList = section == SectionOfLists || Lists.Contains(section.Length > 0 ? $"{section}.{key}" : key);
        var isEmptyList = isList && value is IDictionary<string, object?> { Count: 0 };
        if (section.Length == 0 && NumberLikeTexts.Contains(key) && value is long or double) value = ValueText.Of(value);
        text.Append(Key(key)).Append(" = ").Append(isEmptyList ? "[]" : Value(value)).Append('\n');
    }

    private static string Value(object? value) => value switch
    {
        null => "\"\"",
        bool condition => condition ? "true" : "false",
        double number => Number(number),
        long integer => integer.ToString(CultureInfo.InvariantCulture),
        string or byte[] => Quoted(ValueText.Of(value)),
        IDictionary<string, object?> { Count: 0 } => "{}",
        IDictionary<string, object?> fields => $"{{ {string.Join(", ", Ordered(fields).Select(field => $"{Key(field.Key)} = {Value(field.Value)}"))} }}",
        IList items => $"[{string.Join(", ", items.Cast<object?>().Select(Value))}]",
        _ => Quoted(ValueText.Of(value)),
    };

    /// <summary>A number with a fraction, which TOML tells from an integer by its point.</summary>
    private static string Number(double number)
    {
        if (double.IsNaN(number)) return "nan";
        if (double.IsInfinity(number)) return number > 0 ? "inf" : "-inf";

        var text = number.ToString(CultureInfo.InvariantCulture);
        return text.Contains('.') || text.Contains('E') ? text : text + ".0";
    }

    private static string Key(string name)
    {
        var isBare = name.Length > 0 && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
        return isBare ? name : Quoted(name);
    }

    private static string Quoted(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var character in value)
        {
            text.Append(character switch
            {
                '"' or '\\' => $"\\{character}",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(character) => $"\\u{(int)character:X4}",
                _ => character.ToString(),
            });
        }

        return text.Append('"').ToString();
    }
}
