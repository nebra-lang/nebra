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
        if (++_depth > DeepStack.MaxOpenRules) throw new NestingException(TextSpan.Of(CurrentToken, null));
    }
}
