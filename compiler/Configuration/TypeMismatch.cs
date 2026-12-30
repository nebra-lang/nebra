using System.Text.RegularExpressions;

namespace Nebra.Configuration;

/// <summary>Says in the words of a configuration file that a setting has a value of the wrong type.</summary>
internal static partial class TypeMismatch
{
    /// <summary>
    /// <paramref name="message"/> with the name of the setting when it is about a type, which the
    /// reader of TOML names by its tokens: <c>(1,8): Expected String token but was StartArray.</c>
    /// Any other message stays as it is.
    /// </summary>
    public static string Describe(string message, string file, string text)
    {
        var mismatch = Tokens().Match(message);
        if (!mismatch.Success) return message;

        var (expected, actual) = (NameOf(mismatch.Groups["expected"].Value), NameOf(mismatch.Groups["actual"].Value));
        var place = ConfigProblem.Of(file, message, isError: true);
        if (mismatch.Groups["place"].Success && SettingBefore(place.Line - 1, place.Column - 1, file, text) is var (setting, isEntry))
            return mismatch.Groups["place"].Value + Explain(setting, isEntry);
        if (ConfigKeys.WrittenAsSection(ConfigSyntax.Parse(file, text)) is var (section, position, isEntryOfList))
            return $"{position}: {Explain(section, isEntryOfList)}";

        return $"{mismatch.Groups["place"].Value}a setting has to be {expected}, but it is {actual}";

        string Explain(string name, bool isOneOfMany) => isOneOfMany
            ? $"every entry of '{name}' has to be {expected}, but one is {actual}"
            : $"'{name}' has to be {expected}, but it is {actual}";
    }

    /// <summary>The setting whose value holds a place, and whether the place is an entry of a list in it.</summary>
    private static (string Setting, bool IsEntry)? SettingBefore(int line, int column, string file, string text)
    {
        var key = ConfigSyntax.Parse(file, text).Keys.Where(key => !key.IsSection && (key.Span.End.Line, key.Span.End.Column).CompareTo((line, column)) < 0)
            .MaxBy(key => key.Span.End.Offset);
        if (key == null) return null;

        var lines = text.Split('\n');
        var between = text[(OffsetOf(key.Span.End.Line, key.Span.End.Column) + 1)..OffsetOf(line, column)];
        return (string.Join('.', key.Path.Select(TomlText.Key)), between.Contains('['));

        int OffsetOf(int atLine, int atColumn) => lines.Take(atLine).Sum(earlier => earlier.Length + 1) + atColumn;
    }

    private static string NameOf(string token) => token switch
    {
        "String" => "a string",
        "Integer" => "a whole number",
        "Float" => "a number with a fraction",
        "Boolean" => "true or false",
        "StartArray" => "a list",
        "StartTable" => "a table",
        _ => "a date or time",
    };

    [GeneratedRegex(@"^(?<place>\(\d+,\d+\): )?Expected (token )?(?<expected>\w+) (token )?but was (?<actual>\w+)\.$")]
    private static partial Regex Tokens();
}
