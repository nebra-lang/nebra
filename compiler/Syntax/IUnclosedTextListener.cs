namespace Nebra.Syntax;

/// <summary>An error listener that also learns of strings and comments without an end.</summary>
internal interface IUnclosedTextListener
{
    /// <summary>
    /// Takes note of <paramref name="what"/> without an end at the place of its opening, which is
    /// <paramref name="length"/> characters long.
    /// </summary>
    void ReportUnclosed(string what, int line, int column, int length);
}
