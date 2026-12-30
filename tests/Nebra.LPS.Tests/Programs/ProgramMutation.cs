using Antlr4.Runtime;

namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// Breaks a program the way typing does: tokens go missing, stand there twice, change places or end
/// in the middle, and the rest of a line or of the file is not written yet.
/// </summary>
internal static class ProgramMutation
{
    public static string Of(string source, System.Random random)
    {
        for (var remaining = random.Next(1, 4); remaining > 0; remaining--) source = Changed(source, random);
        return source;
    }

    /// <summary>
    /// <paramref name="source"/> without each of its tokens and ending in front of each of them.
    /// </summary>
    public static IEnumerable<string> AtEveryToken(string source)
    {
        foreach (var (start, end) in Tokens(source))
        {
            yield return source.Remove(start, end - start);
            yield return source[..start];
        }
    }

    private static string Changed(string source, System.Random random)
    {
        var tokens = Tokens(source);
        if (tokens.Count == 0) return source;

        var index = random.Next(tokens.Count);
        var (start, end) = tokens[index];
        switch (random.Next(8))
        {
            case 0 or 1:
                return source.Remove(start, end - start);
            case 2:
                return source.Insert(end, " " + source[start..end]);
            case 3:
                return source[..start];
            case 4:
                return source.Remove(start, LineEnd(source, start) - start);
            case 5:
                var last = tokens[Math.Min(tokens.Count - 1, index + random.Next(1, 8))];
                return source.Remove(start, last.End - start);
            case 6:
                var other = tokens[random.Next(tokens.Count)];
                return source.Remove(start, end - start).Insert(start, source[other.Start..other.End]);
            default:
                return source.Remove(start + (end - start) / 2, end - start - (end - start) / 2);
        }
    }

    private static int LineEnd(string source, int start) => source.IndexOf('\n', start) is >= 0 and var found ? found : source.Length;

    /// <summary>The tokens of <paramref name="source"/>.</summary>
    private static List<(int Start, int End)> Tokens(string source)
    {
        var lexer = new NebraLexer(new AntlrInputStream(source));
        lexer.RemoveErrorListeners();
        return lexer.GetAllTokens().Where(token => token.Channel == TokenConstants.DefaultChannel).Select(token => (token.StartIndex, token.StopIndex + 1)).ToList();
    }
}
