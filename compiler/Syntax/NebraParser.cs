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

    private void Descend()
    {
        if (++_depth > DeepStack.MaxOpenRules) throw new NestingException(TextSpan.Of(CurrentToken, null));
    }
}
