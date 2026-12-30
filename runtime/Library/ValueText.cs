using System.Collections;
using System.Globalization;
using System.Text;

namespace Nebra.Runtime.Library;

/// <summary>
/// The text of values read from Lua, for places that need one such as a query parameter. It is the
/// same on every machine, whatever language it is set to. Tables and functions have none.
/// </summary>
internal static class ValueText
{
    /// <summary>The text of <paramref name="value"/>. One without a text is an error that calls it <paramref name="name"/>.</summary>
    public static string Of(object? value, string name = "the value")
    {
        return TextOf(value) ?? throw new ArgumentException($"{name} has to be a text, a number or a boolean, but it is {KindOf(value)}");
    }

    /// <summary>What <paramref name="value"/> is, for the message about one that cannot be used.</summary>
    public static string KindOf(object? value) => TextOf(value) ?? value switch
    {
        null => "a function or something else without a text",
        IDictionary<string, object?> or IList => "a table",
        _ => "an object",
    };

    private static string? TextOf(object? value)
    {
        return value switch
        {
            string text => text,
            bool condition => condition ? "true" : "false",
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => null
        };
    }
}
