using System.Text.RegularExpressions;
using Nebra.Configuration;

namespace Nebra.LPS;

/// <summary>
/// Tells whether a project looks at its own declarations through <c>reflect</c>, where an edit
/// that adds or removes one shows even though nothing calls it.
/// </summary>
public static partial class ReflectionUse
{
    /// <summary>Whether something in the project may use the metadata that is recorded about it.</summary>
    public static bool IsPossible(AnalysisResult result)
    {
        return result.Snapshot.Config.Reflection.Mode != ReflectionMode.None && Sources(result).Any(source => Library().IsMatch(source));
    }

    /// <summary>Whether something in the project may go through all functions and variables declared at the top level.</summary>
    public static bool ListsDeclarations(AnalysisResult result)
    {
        return result.Snapshot.Config.Reflection.Mode == ReflectionMode.All && Sources(result).Any(source => Listing().IsMatch(source));
    }

    private static IEnumerable<string> Sources(AnalysisResult result) => result.Snapshot.SourceResults().Select(file => file.SourceText);

    [GeneratedRegex(@"\breflect\b")]
    private static partial Regex Library();

    /// <summary>The library used for anything but looking up a declaration by its name or value or listing types.</summary>
    [GeneratedRegex(@"\breflect\b(?!\s*\.\s*(?!(?:all|functions|variables)\b)\w)")]
    private static partial Regex Listing();
}
