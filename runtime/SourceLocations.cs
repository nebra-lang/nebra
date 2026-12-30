using System.Text;
using System.Text.RegularExpressions;

namespace Nebra.Runtime;

/// <summary>
/// Rewrites the positions in a runtime error or traceback from generated Lua to the Nebra source.
/// Lua shortens the name of a long chunk to its end, so a position is matched by the end of the
/// generated path. A position in anything else, or on a line without a source, is left as it is.
/// </summary>
public sealed partial class SourceLocations
{
    private const string Shortened = "...";

    private readonly List<(string GeneratedPath, string Source, int[] Lines)> _files = [];

    /// <summary>Adds the positions of a generated file, in place of those it had before.</summary>
    public void Add(string generatedPath, string source, int[] lines)
    {
        var path = Normalized(Path.GetFullPath(generatedPath));
        _files.RemoveAll(file => file.GeneratedPath == path);
        _files.Add((path, Normalized(source), lines));
    }

    /// <summary>Returns <paramref name="text"/> with every position of a known generated file replaced.</summary>
    public string Translate(string text)
    {
        var translated = new StringBuilder();
        var written = 0;
        foreach (Match match in Position().Matches(text))
        {
            var pathEnd = match.Groups["line"].Index - 1;
            foreach (var file in _files)
            {
                if (PathStart(text, pathEnd, file.GeneratedPath) is not { } start || start < written) continue;
                if (SourceLine(file.Lines, match.Groups["line"].Value) is not { } line) break;

                translated.Append(text, written, start - written).Append(file.Source).Append(':').Append(line);
                written = match.Index + match.Length;
                break;
            }
        }

        return translated.Append(text, written, text.Length - written).ToString();
    }

    private static int? SourceLine(int[] lines, string generatedLine)
    {
        if (!int.TryParse(generatedLine, out var line) || line < 1 || line > lines.Length) return null;
        return lines[line - 1] == 0 ? null : lines[line - 1];
    }

    /// <summary>
    /// Where the path ending at <paramref name="end"/> starts in <paramref name="text"/>, or
    /// <c>null</c> when it is not <paramref name="path"/>. It may be written in full, from one of
    /// its directories on, or shortened, and with several slashes in a row, which is what
    /// <c>require</c> makes of a name such as <c>./module</c>.
    /// </summary>
    private static int? PathStart(string text, int end, string path)
    {
        var start = end;
        var rest = path.Length;
        while (start > 0 && rest > 0)
        {
            if (path[rest - 1] == '/' && IsSlash(text[start - 1]))
            {
                while (start > 0 && IsSlash(text[start - 1])) start--;
            }
            else if (path[rest - 1] == text[start - 1])
            {
                start--;
            }
            else
            {
                break;
            }

            rest--;
        }

        if (text.AsSpan(0, start).EndsWith(Shortened)) return start - Shortened.Length;

        var startsInText = start == 0 || !IsPathCharacter(text[start - 1]);
        var startsInPath = rest == 0 || path[rest - 1] == '/';
        return startsInText && startsInPath && start < end ? start : null;
    }

    private static bool IsSlash(char character) => character is '/' or '\\';

    private static bool IsPathCharacter(char character) => !char.IsWhiteSpace(character) && !"\"'()[]<>".Contains(character);

    private static string Normalized(string path)
    {
        return path.Replace('\\', '/');
    }

    [GeneratedRegex("""\.lua:(?<line>\d+)""")]
    private static partial Regex Position();
}
