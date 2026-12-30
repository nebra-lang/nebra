using Antlr4.Runtime;

namespace Nebra.Syntax;

/// <summary>
/// Changes to the tokens of a file that undo a mistake whose intention is clear. The mistake is
/// reported once and the file read again without it, which keeps the rest of it free of errors that
/// only follow from this one.
/// </summary>
internal static class SyntaxCorrections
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
    private static bool CanBeName(IToken token, IToken? previous) =>
        token.Type is >= NebraParser.AS and <= NebraParser.CONTINUE
        && (previous?.Line == token.Line || previous?.Type is NebraParser.LPAREN or NebraParser.COMMA);

    /// <summary>
    /// Reads a keyword of Nebra used as a name, as in Lua code, as that name, or <c>null</c> if
    /// <paramref name="keyword"/> is none.
    /// </summary>
    public static Action<IList<IToken>>? ReadAsName(IToken keyword, IToken? previous) =>
        CanBeName(keyword, previous) ? tokens => Rename(tokens, keyword) : null;

    /// <summary>Leaves out the type arguments that begin at <paramref name="opening"/>, if arguments in parentheses follow.</summary>
    public static void HideTypeArguments(IList<IToken> tokens, IToken opening)
    {
        var depth = 0;
        for (var index = opening.TokenIndex; index < tokens.Count; index++)
        {
            if (tokens[index].Type == NebraParser.LT) depth++;
            if (tokens[index].Type != NebraParser.GT || --depth > 0) continue;

            if (index + 1 < tokens.Count && tokens[index + 1].Type != NebraParser.LPAREN) return;
            foreach (var token in tokens.Skip(opening.TokenIndex).Take(index + 1 - opening.TokenIndex)) ((IWritableToken)token).Channel = TokenConstants.HiddenChannel;
            return;
        }
    }

    /// <summary>Adds the <c>function</c> that is missing in front of <paramref name="name"/>.</summary>
    public static void InsertFunction(IList<IToken> tokens, IToken name)
    {
        var keyword = new CommonToken(name) { Type = NebraParser.FUNCTION, Text = "function" };
        tokens.Insert(name.TokenIndex, keyword);
        for (var index = keyword.TokenIndex; index < tokens.Count; index++) ((IWritableToken)tokens[index]).TokenIndex = index;
    }

    /// <summary>
    /// Makes <paramref name="keyword"/> a name, and so are the later uses of the same word that cannot
    /// be the keyword.
    /// </summary>
    private static void Rename(IList<IToken> tokens, IToken keyword)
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
