using Antlr4.Runtime;

namespace Nebra.IR;

internal partial class IRVisitor
{
    public override Node VisitNumberConstant(NebraParser.NumberConstantContext context) => Visit(context.number());

    public override Node VisitStringConstant(NebraParser.StringConstantContext context) => Visit(context.str());

    public override Node VisitNameConstant(NebraParser.NameConstantContext context)
    {
        var name = NameRefFromTerm(context.NAME());
        return SuffixesIn(context.suffix()).Aggregate<ParserRuleContext, Expr>(new NameExpr(NewNodeID, name.Span, name), WrapWithSuffix);
    }

    public override Node VisitParenConstant(NebraParser.ParenConstantContext context)
        => new ParenExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.constant()));

    public override Node VisitUnaryConstant(NebraParser.UnaryConstantContext context)
        => new UnaryExpr(NewNodeID, SpanFromCtx(context), OperatorOf(context.unaryOp()), ExpressionOf(context.constant()));

    public override Node VisitPowerConstant(NebraParser.PowerConstantContext context)
        => Operation(context, BinaryOp.Pow, context.constant());

    public override Node VisitMultiplicativeConstant(NebraParser.MultiplicativeConstantContext context)
        => Operation(context, OperatorOf(context.multiplicativeOp()), context.constant());

    public override Node VisitAdditiveConstant(NebraParser.AdditiveConstantContext context)
        => Operation(context, OperatorOf(context.additiveOp()), context.constant());

    public override Node VisitConcatConstant(NebraParser.ConcatConstantContext context)
        => Operation(context, BinaryOp.Concat, context.constant());

    public override Node VisitBitShiftConstant(NebraParser.BitShiftConstantContext context)
        => Operation(context, OperatorOf(context.shiftOp()), context.constant());

    public override Node VisitBitwiseAndConstant(NebraParser.BitwiseAndConstantContext context)
        => Operation(context, BinaryOp.BitwiseAnd, context.constant());

    public override Node VisitBitwiseXorConstant(NebraParser.BitwiseXorConstantContext context)
        => Operation(context, BinaryOp.BitwiseXor, context.constant());

    public override Node VisitBitwiseOrConstant(NebraParser.BitwiseOrConstantContext context)
        => Operation(context, BinaryOp.BitwiseOr, context.constant());

    private BinaryExpr Operation(ParserRuleContext context, BinaryOp op, NebraParser.ConstantContext[] operands)
        => new(NewNodeID, SpanFromCtx(context), op, ExpressionOf(operands.ElementAtOrDefault(0)), ExpressionOf(operands.ElementAtOrDefault(1)));
}
