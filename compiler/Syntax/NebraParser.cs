using Antlr4.Runtime;
using Nebra.Compiler;
using Nebra.Diagnostics;
using Nebra.Syntax;

public partial class NebraParser
{
    private int _depth;

    public override void EnterRule(ParserRuleContext localctx, int state, int ruleIndex)
    {
        Descend();
        base.EnterRule(localctx, state, ruleIndex);
    }

    public override void ExitRule()
    {
        _depth--;
        base.ExitRule();
    }

    public override void EnterRecursionRule(ParserRuleContext localctx, int state, int ruleIndex, int precedence)
    {
        Descend();
        base.EnterRecursionRule(localctx, state, ruleIndex, precedence);
    }

    public override void UnrollRecursionContexts(ParserRuleContext parentContext)
    {
        _depth--;
        base.UnrollRecursionContexts(parentContext);
    }

    /// <summary>
    /// Whether an <c>else</c> that comes next gives the value of the <c>guard</c> being parsed. One
    /// on a later line behind a guard that ends the branch of an <c>if</c> starts the other branch.
    /// </summary>
    private bool ElseIsOfGuard()
    {
        if (CurrentToken.Type != ELSE || CurrentToken.Line == TokenStream.LT(-1)?.Line) return true;

        RuleContext? context = Context;
        while (context is not (null or GuardStatContext or BlockContext)) context = context.Parent;
        return context is not GuardStatContext { Parent.Parent.Parent: IfStatContext or ElseIfClauseContext };
    }

    /// <summary>
    /// Whether the <c>++</c> or <c>~~</c> that comes next belongs to the value in front of it. On a
    /// line of its own it starts the next statement.
    /// </summary>
    private bool IsOnSameLine() => CurrentToken.Line == TokenStream.LT(-1)?.Line;

    /// <summary>Has all errors from now on reported to <paramref name="listener"/> alone.</summary>
    internal void ReportTo(SyntaxErrorListener listener)
    {
        RemoveErrorListeners();
        AddErrorListener(listener);
        ErrorHandler = new StatementErrorStrategy(listener);
    }

    /// <summary>
    /// Reads the calls and members behind a value, or the type arguments behind a type, which begin at <paramref name="start"/>,
    /// on their own up to the first ones with errors. These go to <paramref name="listener"/>, and this parser stays where it is.
    /// </summary>
    /// <returns>The first token of the last ones read.</returns>
    internal IToken ReadArguments(IToken start, SyntaxErrorListener listener)
    {
        var position = TokenStream.Index;
        TokenStream.Seek(start.TokenIndex);
        var reader = new NebraParser(TokenStream) { _depth = _depth };
        reader.ReportTo(listener);
        try
        {
            listener.BeginArguments(-1);
            if (start.Type == LT) reader.typeArgList();
            for (var count = listener.Count; listener.Count == count && TokenStream.LA(1) is LPAREN or COLON or DOT or QDOT or LBRACK;)
            {
                start = TokenStream.LT(1);
                listener.BeginArguments(SyntaxMistake.IndexOfClosing(this, start));
                reader.suffix();
            }

            return start;
        }
        finally
        {
            TokenStream.Seek(position);
        }
    }

    private void Descend()
    {
        if (_depth == 0) CheckBrackets();
        if (++_depth > DeepStack.MaxOpenRules) throw new NestingException(TextSpan.Of(CurrentToken, null));
    }

    /// <summary>
    /// Counts the open brackets before anything is parsed, because the parser looks ahead over all
    /// of them at each one, before it opens any rule.
    /// </summary>
    private void CheckBrackets()
    {
        var tokens = (CommonTokenStream)TokenStream;
        tokens.Fill();

        var open = 0;
        foreach (var token in tokens.GetTokens())
        {
            if (token.Type is LPAREN or LBRACE or LBRACK) open++;
            else if (token.Type is RPAREN or RBRACE or RBRACK) open = Math.Max(open - 1, 0);

            if (open > DeepStack.MaxOpenBrackets) throw new NestingException(TextSpan.Of(token, null));
        }
    }
}
