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
