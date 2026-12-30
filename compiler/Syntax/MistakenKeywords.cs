using Antlr4.Runtime;

namespace Nebra.Syntax;

/// <summary>
/// Keywords of Nebra a file uses as names, as Lua code does. They are reported once and then read as
/// the names they were meant to be, which keeps the rest of the file free of errors that only follow
/// from them.
/// </summary>
internal static class MistakenKeywords
{
    /// <summary>What can stand behind a name, but not behind a keyword that begins something.</summary>
    private static readonly HashSet<int> BehindNames =
    [
        NebraParser.ASSIGN, NebraParser.COMMA, NebraParser.RPAREN, NebraParser.RBRACE, NebraParser.RBRACK, NebraParser.LBRACK,
        NebraParser.PLUS, NebraParser.STAR, NebraParser.SLASH, NebraParser.DSLASH, NebraParser.PERCENT, NebraParser.CARET,
        NebraParser.CONCAT, NebraParser.EQ, NebraParser.NEQ, NebraParser.BANGEQ, NebraParser.LT, NebraParser.LTE, NebraParser.GT,
        NebraParser.GTE, NebraParser.AND, NebraParser.OR, NebraParser.QQ, NebraParser.THEN, NebraParser.DO, NebraParser.INC,
        NebraParser.IN, NebraParser.CASE, NebraParser.WHEN, NebraParser.AS, NebraParser.IS, NebraParser.INSTANCEOF,
    ];

    /// <summary>What ends the statement or expression a name is the last part of.</summary>
    private static readonly HashSet<int> BehindStatements =
    [
        NebraParser.SEMI, NebraParser.END, NebraParser.ELSE, NebraParser.ELSEIF, NebraParser.UNTIL, TokenConstants.EOF,
    ];

    private static readonly HashSet<int> CompleteAlone = [NebraParser.CONTINUE, NebraParser.TRY, NebraParser.FINALLY];

    /// <summary>
    /// Whether <paramref name="token"/> is a word that is a keyword in Nebra but not in Lua, and not the
    /// start of the next statement behind an unfinished one.
    /// </summary>
    public static bool CanBeName(IToken token, IToken? previous) =>
        token.Type is >= NebraParser.AS and <= NebraParser.CONTINUE
        && (previous?.Line == token.Line || previous?.Type is NebraParser.LPAREN or NebraParser.COMMA);

    /// <summary>
    /// Makes <paramref name="keyword"/> a name, and so are the later uses of the same word that cannot
    /// be the keyword.
    /// </summary>
    public static void Rename(IList<IToken> tokens, IToken keyword)
    {
        var type = keyword.Type;
        var visible = tokens.Where(token => token.Channel == TokenConstants.DefaultChannel && token.TokenIndex >= keyword.TokenIndex).ToList();
        for (var index = 0; index < visible.Count; index++)
        {
            if (index == 0 || visible[index].Type == type && IsUsedAsName(visible[index], visible[index + 1])) ((IWritableToken)visible[index]).Type = NebraParser.NAME;
        }
    }

    private static bool IsUsedAsName(IToken token, IToken next)
    {
        if (BehindNames.Contains(next.Type)) return true;
        if (token.Type != NebraParser.SUPER && (next.Type is NebraParser.DOT or NebraParser.QDOT or NebraParser.COLON)) return true;
        if (token.Type == NebraParser.NEW && next.Type == NebraParser.LPAREN) return true;

        return !CompleteAlone.Contains(token.Type) && (next.Line > token.Line || BehindStatements.Contains(next.Type));
    }
}
