using System.Text.RegularExpressions;
using Nebra.Diagnostics;

namespace Nebra.Doc;

public static partial class DocCommentParser
{
    /// <summary>
    /// Whether the declaration at <paramref name="declaration"/> is the first thing in its line,
    /// apart from its annotations and modifiers. A comment above the line belongs to the first
    /// declaration in it and to no other one.
    /// </summary>
    public static bool BeginsLine(string[] lines, TextSpan declaration)
    {
        if (declaration.StartLn < 1 || declaration.StartLn > lines.Length) return false;

        var line = lines[declaration.StartLn - 1];
        return BeforeDeclaration().IsMatch(line[..Math.Clamp(declaration.StartCol - 1, 0, line.Length)]);
    }

    /// <summary>
    /// Steps up past annotations such as <c>@side(server)</c> written between a comment and the
    /// declaration it documents. The arguments of one may take several lines.
    /// </summary>
    private static int SkipAnnotations(string[] lines, int index)
    {
        while (FirstLineOfAnnotation(lines, index) is { } first && Annotations().IsMatch(string.Join('\n', lines[first..(index + 1)]))) index = first - 1;
        return index;
    }

    /// <summary>The index of the line in which the annotation ending in the line <paramref name="last"/> begins, or null when none ends there.</summary>
    private static int? FirstLineOfAnnotation(string[] lines, int last)
    {
        var open = 0;
        for (var index = last; index >= 0 && !string.IsNullOrWhiteSpace(lines[index]); index--)
        {
            open += lines[index].Count(character => character == ')') - lines[index].Count(character => character == '(');
            if (lines[index].TrimStart().StartsWith('@')) return index;
            if (open <= 0) return null;
        }

        return null;
    }

    private const string AnnotationPattern = """@\w+(?:\s*\((?:[^()"']|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|(?<open>\()|(?<-open>\)))*(?(open)(?!))\))?""";

    [GeneratedRegex(@"^\s*(?:" + AnnotationPattern + @"\s*)+(?:--.*)?$")]
    private static partial Regex Annotations();

    [GeneratedRegex(@"^\s*(?:" + AnnotationPattern + @"\s*)*(?:(?:export|declare|local|protected|static|abstract|override|async)\s+)*$")]
    private static partial Regex BeforeDeclaration();
}
