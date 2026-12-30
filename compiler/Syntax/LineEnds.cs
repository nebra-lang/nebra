namespace Nebra.Syntax;

/// <summary>
/// Writes every line end of a source text as <c>\n</c> or <c>\r\n</c>, the ones the compiler counts lines by. The text
/// keeps its length, so an offset means the same character before and after.
/// </summary>
internal static class LineEnds
{
    /// <summary>The text with the lines Lua counts: <c>\r</c> ends one as well, and <c>\n\r</c> is one line end like <c>\r\n</c>.</summary>
    public static string AsLuaCounts(string text) => Rewrite(text, joinsReversedPairs: true);

    /// <summary>The text with the lines an editor counts by the Language Server Protocol, which takes <c>\n\r</c> as two line ends.</summary>
    public static string AsEditorsCount(string text) => Rewrite(text, joinsReversedPairs: false);

    private static string Rewrite(string text, bool joinsReversedPairs)
    {
        if (!text.Contains('\r')) return text;

        char[]? rewritten = null;
        for (var index = 0; index < text.Length; index++)
        {
            var next = index + 1 < text.Length ? text[index + 1] : '\0';
            switch (text[index])
            {
                case '\r' when next == '\n':
                    index++;
                    break;
                case '\r':
                    (rewritten ??= text.ToCharArray())[index] = '\n';
                    break;
                case '\n' when joinsReversedPairs && next == '\r':
                    rewritten ??= text.ToCharArray();
                    (rewritten[index], rewritten[index + 1]) = ('\r', '\n');
                    index++;
                    break;
            }
        }

        return rewritten == null ? text : new string(rewritten);
    }
}
