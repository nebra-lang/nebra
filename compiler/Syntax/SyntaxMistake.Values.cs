using Antlr4.Runtime;
using Antlr4.Runtime.Misc;

namespace Nebra.Syntax;

internal sealed partial record SyntaxMistake
{
    private const string ValueAloneHelp = "a value alone is not a statement; ";
    private const string MissingInFrontHelp = "a `,`, an `=` or an operator is missing in front of it";

    private static readonly HashSet<int> Numbers =
    [
        NebraParser.INT, NebraParser.HEX, NebraParser.FLOAT, NebraParser.HEX_FLOAT, NebraParser.LUAJIT_NUMBER, NebraParser.MALFORMED_NUMBER,
    ];

    /// <summary>The tokens a value can end with.</summary>
    private static readonly HashSet<int> EndsOfValues =
    [
        .. Numbers, NebraParser.NAME, NebraParser.NIL, NebraParser.TRUE, NebraParser.FALSE, NebraParser.ELLIPSIS, NebraParser.NORMAL_STRING,
        NebraParser.CHAR_STRING, NebraParser.LONG_STRING, NebraParser.INTERP_STRING, NebraParser.RPAREN, NebraParser.RBRACE, NebraParser.RBRACK,
        NebraParser.END, NebraParser.BANG,
    ];

    /// <summary>The tokens that end a block, and with it the statement in front of them.</summary>
    private static readonly HashSet<int> EndsOfBlocks =
    [
        NebraParser.END, NebraParser.ELSE, NebraParser.ELSEIF, NebraParser.UNTIL, NebraParser.CASE, NebraParser.CATCH, NebraParser.FINALLY, TokenConstants.EOF,
    ];

    /// <summary>The keywords a condition or a returned value follows.</summary>
    private static readonly HashSet<int> StartsOfConditions =
    [
        NebraParser.IF, NebraParser.ELSEIF, NebraParser.WHILE, NebraParser.UNTIL, NebraParser.WHEN, NebraParser.GUARD, NebraParser.RETURN,
    ];

    /// <summary>The tokens in front of a variable that is assigned.</summary>
    private static readonly HashSet<int> EndsOfAssignments =
    [
        .. EndsOfBlocks, NebraParser.THEN, NebraParser.DO, NebraParser.REPEAT, NebraParser.TRY, NebraParser.SEMI, NebraParser.LOCAL,
        NebraParser.MUT, NebraParser.FOR, NebraParser.FUNCTION, NebraParser.AT,
    ];

    /// <summary>An element read with a dot, such as <c>list.1</c>. The dot and the digits are one number, which reads as the start of the next statement.</summary>
    private static SyntaxMistake? ElementByNumber(Parser parser, IToken token)
    {
        var number = Numbers.Contains(token.Type) ? token : StartOfNumberStatement(parser.Context);
        if (number == null || !number.Text.StartsWith('.') || PreviousToken(parser, number) is not { } previous) return null;
        if (previous.StopIndex + 1 != number.StartIndex || previous.Type is not (NebraParser.NAME or NebraParser.RPAREN or NebraParser.RBRACK)) return null;

        var index = number.Text[1..];
        return Unexpected($"unexpected `{number.Text}`", index.All(char.IsAsciiDigit) ? $"an element is read with brackets: `[{index}]`" : null) with { Token = number, IsPassed = number != token };
    }

    /// <summary>
    /// A <c>=</c> where two values are compared, such as <c>if x = 1 then</c>, one that gives an argument a name, a second
    /// one in an assignment, or one behind a call.
    /// </summary>
    private static SyntaxMistake? AssignmentInValue(Parser parser, IToken token)
    {
        if (token.Type != NebraParser.ASSIGN || PreviousToken(parser, token) is not { } last || last.Line != token.Line || !EndsOfValues.Contains(last.Type) || TextBehind(token).StartsWith('>')) return null;

        var (current, depth) = (last, 0);
        for (; current != null; current = PreviousToken(parser, current))
        {
            if (ClosingBrackets.ContainsValue(current.Type)) depth++;
            else if (ClosingBrackets.ContainsKey(current.Type) && depth-- == 0) break;
            else if (depth == 0 && StartsOfConditions.Contains(current.Type)) return Comparison(parser, token);
            else if (depth == 0 && current.Type == NebraParser.ASSIGN) return Unexpected("unexpected `=`", "an assignment has no value; write one statement for each, or `==` to compare two values");
            else if (depth == 0 && EndsOfAssignments.Contains(current.Type)) break;
        }

        if (current == null || EndsOfAssignments.Contains(current.Type))
            return last.Type == NebraParser.RPAREN && parser.Context is not NebraParser.FuncBodyContext ? Unexpected("unexpected `=`", "a value is assigned to a variable, a field or an element") : null;
        if (current is not { Type: NebraParser.LPAREN } || PreviousToken(parser, current) is { Type: NebraParser.FUNCTION } || HoldsParameters(parser, current)) return null;
        var isCall = PreviousToken(parser, current) is { } called && called.Line == current.Line && (EndsOfValues.Contains(called.Type) || called.Type == NebraParser.SUPER);
        return isCall && last.Type == NebraParser.NAME
            ? Unexpected("unexpected `=`", "an argument has no name, its place tells which one it is; write `==` to compare two values")
            : Comparison(parser, token);
    }

    private static SyntaxMistake Comparison(Parser parser, IToken token) => Unexpected("unexpected `=`", "`=` assigns a value; write `==` to compare two") with
    {
        Correction = StartsValue(NextToken(parser, token)) ? _ => ((IWritableToken)token).Type = NebraParser.EQ : null,
    };

    /// <summary>
    /// A number behind a complete statement. Methods can be called on a number, so it reads as the
    /// start of the next statement and the error shows at the code after it.
    /// </summary>
    private static SyntaxMistake? StrayNumber(Parser parser)
    {
        if (StartOfNumberStatement(parser.Context) is not { } number) return null;

        return Unexpected($"unexpected `{number.Text}`", FollowsValue(parser, number) ? MissingInFrontHelp : ValueAloneHelp + "assign it to a variable or pass it to a function") with { Token = number, IsPassed = true };
    }

    /// <summary>The number that is all the parser has read of the statement <paramref name="context"/>.</summary>
    private static IToken? StartOfNumberStatement(ParserRuleContext? context) =>
        context is NebraParser.NumberCallChainContext { ChildCount: <= 1 } statement && Numbers.Contains(statement.Start.Type) ? statement.Start : null;

    /// <summary>
    /// A value where a statement is expected, such as <c>list[1]</c> or <c>object:method</c> in a line
    /// of its own. The parser only knows at the code after it that no call or assignment follows.
    /// </summary>
    private static SyntaxMistake? ValueAsStatement(Parser parser, IToken token, RecognitionException? error)
    {
        var first = error is NoViableAltException { StartToken: var start } && parser.Context is NebraParser.StmtContext ? start
            : parser.Context is NebraParser.AssignStatContext assignment && assignment.ASSIGN() == null ? assignment.Start
            : parser.Context is NebraParser.NumberCallChainContext { ChildCount: > 1 } call ? call.Start
            : null;
        if (first == null || first.Type is not (NebraParser.NAME or NebraParser.LPAREN or NebraParser.NEW) && !Numbers.Contains(first.Type)) return null;

        var next = token == first ? NextToken(parser, first) : token;
        if (next.TokenIndex <= first.TokenIndex || PreviousToken(parser, next) is not { } last || !EndsOfValues.Contains(last.Type)) return null;
        if (next.Line == last.Line && !EndsOfBlocks.Contains(next.Type) && next.Type != NebraParser.SEMI) return null;
        if (OpenBracket(Enumerable.Range(first.TokenIndex, next.TokenIndex - first.TokenIndex).Select(parser.TokenStream.Get)) != null) return null;
        if (FollowsValue(parser, first)) return Unexpected($"unexpected `{first.Text}`", MissingInFrontHelp) with { Token = first, IsPassed = true };

        var text = first.InputStream.GetText(new Interval(first.StartIndex, last.StopIndex));
        var isCallable = first.Type == NebraParser.NEW || last.Type is NebraParser.NAME or NebraParser.RBRACK && !Numbers.Contains(first.Type) && !text.Contains(',');
        var help = ValueAloneHelp + (isCallable ? "a call has parentheses" : "assign it to a variable or pass it to a function");
        return Unexpected($"unexpected `{(first.Line == last.Line ? text : first.Text)}`", help) with { Token = first.Line == last.Line ? Joined(first, last) : first, IsPassed = true };
    }

    private static bool FollowsValue(Parser parser, IToken token) =>
        PreviousToken(parser, token) is { } previous && previous.Line == token.Line && EndsOfValues.Contains(previous.Type) && previous.Type != NebraParser.END;

    /// <summary>One token for the code from <paramref name="first"/> to <paramref name="last"/>, to underline all of it.</summary>
    private static IToken Joined(IToken first, IToken last) =>
        new CommonToken(first) { StopIndex = last.StopIndex, Text = first.InputStream.GetText(new Interval(first.StartIndex, last.StopIndex)) };
}
