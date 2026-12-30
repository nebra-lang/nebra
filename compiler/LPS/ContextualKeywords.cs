namespace Nebra.LPS;

/// <summary>
/// Finds the words that are keywords in one place only and plain names everywhere else, which the
/// lexer therefore reads as names.
/// </summary>
public static class ContextualKeywords
{
    /// <summary>The names among <paramref name="tokens"/>, which hold no comments, that stand where a keyword does.</summary>
    public static IEnumerable<SourceToken> In(List<SourceToken> tokens)
    {
        for (var index = 0; index + 1 < tokens.Count; index++)
        {
            if (tokens[index].Type == NebraLexer.NAME && IsKeyword(tokens, index)) yield return tokens[index];
        }
    }

    private static bool IsKeyword(List<SourceToken> tokens, int index)
    {
        var previous = index == 0 ? null : tokens[index - 1];
        var next = tokens[index + 1];
        return tokens[index].Text switch
        {
            "sealed" => next.Type == NebraLexer.CLASS,
            "contract" => next.Type == NebraLexer.NAME,
            "method" => IsWord(next) && FollowedBy(tokens, index + 1, NebraLexer.LPAREN, NebraLexer.LT),
            "get" or "set" => IsWord(next) && FollowedBy(tokens, index + 1, NebraLexer.LPAREN),
            "operator" => IsOperator(next.Type),
            "from" => next.Type is NebraLexer.NORMAL_STRING or NebraLexer.CHAR_STRING or NebraLexer.LONG_STRING,
            "type" => previous?.Type == NebraLexer.DECLARE && next.Type == NebraLexer.NAME
                || previous?.Type == NebraLexer.IMPORT && next.Type is NebraLexer.LBRACE or NebraLexer.NAME or NebraLexer.STAR,
            _ => false
        };
    }

    private static bool FollowedBy(List<SourceToken> tokens, int index, params int[] types)
    {
        return index + 1 < tokens.Count && types.Contains(tokens[index + 1].Type);
    }

    /// <summary>Whether a member can have the token as its name, which any keyword can be as well.</summary>
    private static bool IsWord(SourceToken token) => char.IsAsciiLetter(token.Text[0]) || token.Text[0] == '_';

    private static bool IsOperator(int type)
    {
        return type is NebraLexer.PLUS or NebraLexer.MINUS or NebraLexer.STAR or NebraLexer.SLASH or NebraLexer.DSLASH
            or NebraLexer.PERCENT or NebraLexer.CARET or NebraLexer.CONCAT or NebraLexer.EQ or NebraLexer.LT or NebraLexer.LTE
            or NebraLexer.HASH or NebraLexer.AMP or NebraLexer.PIPE or NebraLexer.TILDE or NebraLexer.LSHIFT or NebraLexer.GT
            or NebraLexer.LBRACK or NebraLexer.LPAREN;
    }
}
