using System.Globalization;
using System.Text;

namespace Nebra.Runtime.Library;

/// <summary>
/// The text of values read from Lua, for places that need one such as a query parameter. It is the
/// same on every machine, whatever language it is set to.
/// </summary>
internal static class ValueText
{
    public static string Of(object? value)
    {
        return value switch
        {
            null => "",
            bool condition => condition ? "true" : "false",
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };
    }
}
