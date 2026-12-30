using System.Globalization;
using System.Text.RegularExpressions;

namespace Nebra.Configuration;

/// <summary>Something wrong at a place in a configuration file, whose line and column count from one.</summary>
/// <param name="File">The file it is in.</param>
/// <param name="Line">The line of the place.</param>
/// <param name="Column">The column of the place.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="IsError">Whether the configuration cannot be used because of it.</param>
internal sealed partial record ConfigProblem(string File, int Line, int Column, string Message, bool IsError)
{
    /// <summary>
    /// The problem <paramref name="message"/> tells about. It starts with the place, as in
    /// <c>(2,1): unknown key</c>, or is about the whole file.
    /// </summary>
    public static ConfigProblem Of(string file, string message, bool isError)
    {
        var place = PlaceInFront().Match(message);
        return place.Success
            ? new ConfigProblem(file, NumberOf(place.Groups["line"]), NumberOf(place.Groups["column"]), message[place.Length..], isError)
            : new ConfigProblem(file, 1, 1, message, isError);
    }

    private static int NumberOf(Group digits) => int.Parse(digits.Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^\((?<line>\d+),(?<column>\d+)\): ")]
    private static partial Regex PlaceInFront();
}
