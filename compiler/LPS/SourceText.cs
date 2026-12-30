using Nebra.Diagnostics;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nebra.LPS;

/// <summary>
/// Positions and slices over a file's text. Spans count lines and columns from one with an
/// exclusive end column; LSP positions count both from zero.
/// </summary>
public static class SourceText
{
    public static int Offset(string text, int line, int column)
    {
        var offset = 0;
        for (var current = 1; current < line; current++)
        {
            var next = text.IndexOf('\n', offset);
            if (next < 0) return text.Length;
            offset = next + 1;
        }

        return Math.Min(offset + column - 1, text.Length);
    }

    public static string Slice(string text, TextSpan span)
    {
        var start = Offset(text, span.StartLn, span.StartCol);
        var end = Offset(text, span.EndLn, span.EndCol);
        return end > start ? text[start..end] : string.Empty;
    }

    /// <summary>The offsets a span covers. A token of several lines counts its columns on from the first, so only offsets give its end.</summary>
    public static (int Start, int End) Range(string text, TextSpan span)
    {
        return (Offset(text, span.StartLn, span.StartCol), Offset(text, span.EndLn, span.EndCol));
    }

    /// <summary>The offset of the first character of the line <paramref name="offset"/> is on.</summary>
    public static int LineStart(string text, int offset)
    {
        return offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
    }

    /// <summary>The offset of the end of the line <paramref name="offset"/> is on, before its line break.</summary>
    public static int LineEnd(string text, int offset)
    {
        var end = text.IndexOf('\n', offset);
        if (end < 0) return text.Length;
        return end > offset && text[end - 1] == '\r' ? end - 1 : end;
    }

    /// <summary>The offset of the start of the line after the one <paramref name="offset"/> is on, or the end of the text.</summary>
    public static int NextLine(string text, int offset)
    {
        var end = text.IndexOf('\n', offset);
        return end < 0 ? text.Length : end + 1;
    }

    /// <summary>The line break the text uses.</summary>
    public static string LineBreak(string text)
    {
        var end = text.IndexOf('\n');
        return end > 0 && text[end - 1] == '\r' ? "\r\n" : "\n";
    }

    /// <summary>The whitespace one level of indentation takes in the text: that of its first indented line, four spaces if there is none.</summary>
    public static string IndentUnit(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith('\t')) return "\t";

            var width = line.Length - line.TrimStart(' ').Length;
            if (width is >= 2 and <= 8 && line.Trim().Length > 0) return new string(' ', width);
        }

        return "    ";
    }

    /// <summary>The zero-based position of the character <paramref name="offset"/> characters into <paramref name="text"/>.</summary>
    public static Position PositionAt(string text, int offset)
    {
        var line = 0;
        var lineStart = 0;
        for (var index = 0; index < offset && index < text.Length; index++)
        {
            if (text[index] != '\n') continue;
            line++;
            lineStart = index + 1;
        }

        return new Position(line, offset - lineStart);
    }

    /// <summary>The whitespace the line <paramref name="offset"/> is on starts with.</summary>
    public static string Indentation(string text, int offset)
    {
        var start = LineStart(text, offset);
        var end = start;
        while (end < text.Length && text[end] is ' ' or '\t') end++;
        return text[start..end];
    }

    public static TextEdit Insert(Position position, string newText)
    {
        return new TextEdit { Range = new Range(position, position), NewText = newText };
    }

    public static TextEdit Replace(TextSpan span, string newText)
    {
        return new TextEdit { Range = NebraWorkspace.SpanToRange(span), NewText = newText };
    }

    public static bool Contains(TextSpan span, Position position)
    {
        return SourceRegions.Contains(span, position.Line + 1, position.Character + 1);
    }

    /// <summary>
    /// The position of the first occurrence of <paramref name="word"/> as a whole word inside
    /// <paramref name="span"/>, or null when it does not appear there.
    /// </summary>
    public static Position? FindWord(string text, TextSpan span, string word)
    {
        var start = Offset(text, span.StartLn, span.StartCol);
        var end = Offset(text, span.EndLn, span.EndCol);

        for (var index = text.IndexOf(word, start, StringComparison.Ordinal);
             index >= 0 && index + word.Length <= end;
             index = text.IndexOf(word, index + 1, StringComparison.Ordinal))
        {
            var before = index == 0 || !IsIdentifier(text[index - 1]);
            var after = index + word.Length >= text.Length || !IsIdentifier(text[index + word.Length]);
            if (before && after) return PositionAt(text, index);
        }

        return null;
    }

    private static bool IsIdentifier(char character) => char.IsLetterOrDigit(character) || character == '_';
}
