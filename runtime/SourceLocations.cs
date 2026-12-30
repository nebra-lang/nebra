using System.Text.RegularExpressions;

namespace Nebra.Runtime;

/// <summary>
/// Rewrites the positions in a runtime error or traceback from generated Lua to the Nebra source.
/// Lua shortens the name of a long chunk to its end, so such a position is matched by the end of the
/// generated path. A position in anything else, or on a line without a source, is left as it is.
/// </summary>
public sealed partial class SourceLocations
{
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
        return Position().Replace(text, match => Translated(match) ?? match.Value);
    }

    private string? Translated(Match match)
    {
        var file = FileAt(Normalized(match.Groups["path"].Value));
        if (file.Lines == null || !int.TryParse(match.Groups["line"].Value, out var line)) return null;
        if (line < 1 || line > file.Lines.Length || file.Lines[line - 1] == 0) return null;

        return $"{file.Source}:{file.Lines[line - 1]}";
    }

    private (string GeneratedPath, string Source, int[] Lines) FileAt(string path)
    {
        if (path.StartsWith("...", StringComparison.Ordinal))
            return _files.FirstOrDefault(candidate => candidate.GeneratedPath.EndsWith(path[3..], StringComparison.Ordinal));

        var fullPath = Normalized(Path.GetFullPath(path));
        var exact = _files.FirstOrDefault(candidate => candidate.GeneratedPath == fullPath);
        return exact.Lines != null ? exact : _files.FirstOrDefault(candidate => candidate.GeneratedPath.EndsWith("/" + path, StringComparison.Ordinal));
    }

    private static string Normalized(string path)
    {
        return path.Replace('\\', '/');
    }

    [GeneratedRegex("""(?<path>(?:[A-Za-z]:)?[^\s:"'()\[\]<>]+\.lua):(?<line>\d+)""")]
    private static partial Regex Position();
}
