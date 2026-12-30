using Antlr4.Runtime;
using Antlr4.Runtime.Tree;
using Nebra.Diagnostics;
using Nebra.Syntax;

namespace Nebra.IR;

internal partial class IRVisitor
{
    #region Literals

    public override Node VisitNilLiteral(NebraParser.NilLiteralContext context)
        => new NilLiteralExpr(NewNodeID, SpanFromCtx(context));

    public override Node VisitTrueLiteral(NebraParser.TrueLiteralContext context)
        => new BoolLiteralExpr(NewNodeID, SpanFromCtx(context), true);

    public override Node VisitFalseLiteral(NebraParser.FalseLiteralContext context)
        => new BoolLiteralExpr(NewNodeID, SpanFromCtx(context), false);

    public override Node VisitNumberLiteral(NebraParser.NumberLiteralContext context)
        => Visit(context.number());

    public override Node VisitStringLiteral(NebraParser.StringLiteralContext context)
        => Visit(context.str());

    public override Node VisitVarargExpr(NebraParser.VarargExprContext context)
    {
        if (!TakesVarargs(context)) diag.Report(SpanFromCtx(context), DiagnosticCode.ErrVarargOutsideFunction);
        return new VarargExpr(NewNodeID, SpanFromCtx(context));
    }

    /// <summary>
    /// Whether the function around <paramref name="context"/> takes <c>...</c>, which the file itself
    /// does as well.
    /// </summary>
    private static bool TakesVarargs(RuleContext context)
    {
        for (var enclosing = context; enclosing != null; enclosing = enclosing.Parent)
        {
            if (enclosing is NebraParser.ClassDeclContext) return false;
            if (enclosing is NebraParser.FuncBodyContext function) return function.paramList()?.GetRuleContexts<NebraParser.VarargParamContext>().Length > 0;
        }

        return true;
    }

    #endregion

    #region Number Literals

    public override Node VisitIntLit(NebraParser.IntLitContext context)
        => new NumberLiteralExpr(NewNodeID, SpanFromCtx(context), context.GetText(), NumberKind.Int);

    public override Node VisitHexLit(NebraParser.HexLitContext context)
        => new NumberLiteralExpr(NewNodeID, SpanFromCtx(context), context.GetText(), NumberKind.Hex);

    public override Node VisitFloatLit(NebraParser.FloatLitContext context)
        => new NumberLiteralExpr(NewNodeID, SpanFromCtx(context), context.GetText(), NumberKind.Float);

    public override Node VisitHexFloatLit(NebraParser.HexFloatLitContext context)
        => new NumberLiteralExpr(NewNodeID, SpanFromCtx(context), context.GetText(), NumberKind.HexFloat);

    public override Node VisitLuaJitNumberLiteral(NebraParser.LuaJitNumberLiteralContext context)
        => new NumberLiteralExpr(NewNodeID, SpanFromCtx(context), context.GetText(), NumberKind.LuaJit);

    public override Node VisitMalformedLit(NebraParser.MalformedLitContext context)
    {
        var span = SpanFromCtx(context);
        if (!diag.Diagnostics.Any(known => known.Span.StartLn == span.StartLn && known.Span.StartCol == span.StartCol))
            diag.Report(span, DiagnosticCode.ErrUnexpectedToken, $"malformed number `{context.GetText()}`");
        HasSyntaxErrors = true;
        return new NumberLiteralExpr(NewNodeID, SpanFromCtx(context), "0", NumberKind.Int);
    }

    #endregion

    #region String Literals

    public override Node VisitDoubleQuotedStr(NebraParser.DoubleQuotedStrContext context)
        => new StringLiteralExpr(NewNodeID, SpanFromCtx(context), ParseStringValue(context));

    public override Node VisitSingleQuotedStr(NebraParser.SingleQuotedStrContext context)
        => new StringLiteralExpr(NewNodeID, SpanFromCtx(context), ParseStringValue(context));

    public override Node VisitLongStr(NebraParser.LongStrContext context)
        => new StringLiteralExpr(NewNodeID, SpanFromCtx(context), ParseStringValue(context));

    public override Node VisitInterpolatedStr(NebraParser.InterpolatedStrContext context)
    {
        var span = SpanFromCtx(context);
        var text = context.GetText();
        ReportUnclosedInterpolations(text, context.Start);
        var parts = InterpolatedText.Split(text)
            .Select<InterpolatedPart, InterpStringPart>(part => part.IsCode
                ? new InterpExprPart(span, ParseInterpolatedCode(text, part, context))
                : new InterpTextPart(span, DecodeText(text, part.Start, part.End, true, context.Start)))
            .ToList();
        return new InterpolatedStringExpr(NewNodeID, span, parts);
    }

    /// <summary>
    /// Parses the code <paramref name="part"/> of the interpolated string <paramref name="literal"/>
    /// with the text <paramref name="text"/> and makes it a part of the tree around the string.
    /// </summary>
    private Expr ParseInterpolatedCode(string text, InterpolatedPart part, ParserRuleContext literal)
    {
        var (line, column) = TextScanner.PositionOf(text, part.Start, literal.Start.Line, literal.Start.Column);
        var errors = new SyntaxErrorListener(diag, filename) { End = "}", OpeningLine = line };
        var code = SourceParser.Create(text[part.Start..part.End], errors, line, column).interpolatedCode();
        HasSyntaxErrors |= errors.Count > 0;
        code.Parent = literal;
        return ExpressionOf(code.expr());
    }

    #endregion

    #region Non-Nil Assert

    public override Node VisitNonNilAssertExpr(NebraParser.NonNilAssertExprContext context)
        => new NonNilAssertExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.expr()));

    public override Node VisitPreIncExpr(NebraParser.PreIncExprContext context)
        => new IncDecExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.expr()), isPre: true, isIncrement: true);

    public override Node VisitPreDecExpr(NebraParser.PreDecExprContext context)
        => new IncDecExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.expr()), isPre: true, isIncrement: false);

    public override Node VisitPostIncExpr(NebraParser.PostIncExprContext context)
        => new IncDecExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.expr()), isPre: false, isIncrement: true);

    public override Node VisitPostDecExpr(NebraParser.PostDecExprContext context)
        => new IncDecExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.expr()), isPre: false, isIncrement: false);

    public override Node VisitTypeCheckExpr(NebraParser.TypeCheckExprContext context)
        => new TypeCheckExpr(NewNodeID, SpanFromCtx(context),
            ExpressionOf(context.expr()), TypeOf(context.typeExpr()));

    public override Node VisitTypeCastExpr(NebraParser.TypeCastExprContext context)
        => new TypeCastExpr(NewNodeID, SpanFromCtx(context),
            ExpressionOf(context.expr()), TypeOf(context.typeExpr()));

    public override Node VisitTypeOfExpr(NebraParser.TypeOfExprContext context)
        => new TypeOfExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.expr()));

    public override Node VisitInstanceOfExpr(NebraParser.InstanceOfExprContext context)
    {
        var typeRef = TypeOf(context.typeAtom());
        NameRef className;
        switch (typeRef)
        {
            case NamedTypeRef nt:
                className = nt.Name;
                break;
            case GenericTypeRef gt:
                className = gt.Name;
                break;
            default:
                if (WrittenText(context.typeAtom()) is { } written) diag.Report(SpanFromCtx(context.typeAtom()), DiagnosticCode.ErrInstanceOfNonClass, written);
                className = NameRefFromText("<error>", SpanFromCtx(context.typeAtom()));
                break;
        }
        var inner = ExpressionOf(context.expr());
        var expr = new InstanceOfExpr(NewNodeID, SpanFromCtx(context), inner, className);
        expr.TargetType = typeRef;
        return expr;
    }

    #endregion

    #region Binary Expressions

    public override Node VisitLogicalOrExpr(NebraParser.LogicalOrExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), BinaryOp.Or, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    public override Node VisitAltLogicalOrExpr(NebraParser.AltLogicalOrExprContext context)
    {
        CheckAltBooleanOperator(SpanFromCtx(context), "||", "or");
        return new BinaryExpr(NewNodeID, SpanFromCtx(context), BinaryOp.Or, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));
    }

    public override Node VisitNilCoalesceExpr(NebraParser.NilCoalesceExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), BinaryOp.NilCoalesce, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    public override Node VisitLogicalAndExpr(NebraParser.LogicalAndExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), BinaryOp.And, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    public override Node VisitAltLogicalAndExpr(NebraParser.AltLogicalAndExprContext context)
    {
        CheckAltBooleanOperator(SpanFromCtx(context), "&&", "and");
        return new BinaryExpr(NewNodeID, SpanFromCtx(context), BinaryOp.And, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));
    }

    public override Node VisitComparisonExpr(NebraParser.ComparisonExprContext context)
    {
        var compareOp = context.compareOp();
        if (compareOp is NebraParser.AltNeqOpContext)
            CheckAltBooleanOperator(SpanFromCtx(compareOp), "!=", "~=");
        var op = compareOp switch
        {
            NebraParser.LtOpContext => BinaryOp.Lt,
            NebraParser.GtOpContext => BinaryOp.Gt,
            NebraParser.LteOpContext => BinaryOp.Lte,
            NebraParser.GteOpContext => BinaryOp.Gte,
            NebraParser.NeqOpContext => BinaryOp.Neq,
            NebraParser.AltNeqOpContext => BinaryOp.Neq,
            NebraParser.EqOpContext => BinaryOp.Eq,
            _ => throw new InvalidOperationException("Unknown compare op")
        };
        return new BinaryExpr(NewNodeID, SpanFromCtx(context), op, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));
    }

    public override Node VisitBitwiseOrExpr(NebraParser.BitwiseOrExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), BinaryOp.BitwiseOr, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    public override Node VisitBitwiseXorExpr(NebraParser.BitwiseXorExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), BinaryOp.BitwiseXor, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    public override Node VisitBitwiseAndExpr(NebraParser.BitwiseAndExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), BinaryOp.BitwiseAnd, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    public override Node VisitBitShiftExpr(NebraParser.BitShiftExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), OperatorOf(context.shiftOp()), ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    private BinaryOp OperatorOf(NebraParser.ShiftOpContext context)
    {
        if (context is not NebraParser.RshiftOpContext shift) return BinaryOp.LShift;

        if (!AreAdjacent(shift.GT(0).Symbol, shift.GT(1).Symbol))
            diag.Report(SpanFromCtx(shift), DiagnosticCode.ErrUnexpectedToken, "unexpected `>`; a right shift is written `>>` without a space");
        return BinaryOp.RShift;
    }

    /// <summary>
    /// A right shift is lexed as two <c>&gt;</c>, so <c>&gt;&gt;</c> can also close two generic
    /// argument lists; as an operator the two have to be written next to each other.
    /// </summary>
    private static bool AreAdjacent(IToken first, IToken second)
    {
        return first.StopIndex + 1 == second.StartIndex;
    }

    public override Node VisitConcatExpr(NebraParser.ConcatExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), BinaryOp.Concat, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    public override Node VisitAdditiveExpr(NebraParser.AdditiveExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), OperatorOf(context.additiveOp()), ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    private static BinaryOp OperatorOf(NebraParser.AdditiveOpContext context)
        => context is NebraParser.AddOpContext ? BinaryOp.Add : BinaryOp.Sub;

    public override Node VisitMultiplicativeExpr(NebraParser.MultiplicativeExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), OperatorOf(context.multiplicativeOp()), ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    private static BinaryOp OperatorOf(NebraParser.MultiplicativeOpContext context) => context switch
    {
        NebraParser.MulOpContext => BinaryOp.Mul,
        NebraParser.DivOpContext => BinaryOp.Div,
        NebraParser.FloorDivOpContext => BinaryOp.FloorDiv,
        NebraParser.ModOpContext => BinaryOp.Mod,
        _ => throw new InvalidOperationException("Unknown multiplicative op")
    };

    public override Node VisitPowerExpr(NebraParser.PowerExprContext context)
        => new BinaryExpr(NewNodeID, SpanFromCtx(context), BinaryOp.Pow, ExpressionOf(context.expr(0)), ExpressionOf(context.expr(1)));

    #endregion

    #region Unary Expressions

    public override Node VisitUnaryExpr(NebraParser.UnaryExprContext context)
        => new UnaryExpr(NewNodeID, SpanFromCtx(context), OperatorOf(context.unaryOp()), ExpressionOf(context.expr()));

    private static UnaryOp OperatorOf(NebraParser.UnaryOpContext context) => context switch
    {
        NebraParser.LogicalNotOpContext => UnaryOp.LogicalNot,
        NebraParser.LengthOpContext => UnaryOp.Length,
        NebraParser.NegateOpContext => UnaryOp.Negate,
        NebraParser.BitwiseNotOpContext => UnaryOp.BitwiseNot,
        _ => throw new InvalidOperationException("Unknown unary op")
    };

    public override Node VisitAltLogicalNotExpr(NebraParser.AltLogicalNotExprContext context)
    {
        CheckAltBooleanOperator(SpanFromCtx(context), "!", "not");
        return new UnaryExpr(NewNodeID, SpanFromCtx(context), UnaryOp.LogicalNot, ExpressionOf(context.expr()));
    }

    private void CheckAltBooleanOperator(TextSpan span, string altForm, string luaForm)
    {
        if (!_config.Code.AltBooleanOperators)
            diag.Report(span, DiagnosticCode.ErrAltBooleanOperatorsDisabled, altForm, luaForm);
    }

    #endregion

    #region Prefix Expressions

    public override Node VisitPrefixExpr(NebraParser.PrefixExprContext context)
        => Visit(context.prefixExp());

    public override Node VisitPrefixExp(NebraParser.PrefixExpContext context)
        => context.number() is { } number
            ? BuildSuffixChain(number, [context.access() ?? (ParserRuleContext)context.methodCall(), .. SuffixesIn(context.suffix())])
            : BuildSuffixChain(context.varOrExp(), SuffixesIn(context.suffix()));

    public override Node VisitNameVarOrExp(NebraParser.NameVarOrExpContext context)
        => new NameExpr(NewNodeID, SpanFromCtx(context), NameRefFromTerm(context.NAME()));

    public override Node VisitParenVarOrExp(NebraParser.ParenVarOrExpContext context)
        => new ParenExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.expr()));

    #endregion

    #region Variable references (assignment targets)

    public override Node VisitNameVar(NebraParser.NameVarContext context)
        => new NameExpr(NewNodeID, SpanFromCtx(context), NameRefFromTerm(context.NAME()));

    public override Node VisitFieldVar(NebraParser.FieldVarContext context)
    {
        var obj = BuildSuffixChain(context.varOrExp(), SuffixesIn(context.suffix()));
        return new DotAccessExpr(NewNodeID, SpanFromCtx(context), obj, NameRefFromMember(context.memberName()));
    }

    public override Node VisitIndexVar(NebraParser.IndexVarContext context)
    {
        var obj = BuildSuffixChain(context.varOrExp(), SuffixesIn(context.suffix()));
        return new IndexAccessExpr(NewNodeID, SpanFromCtx(context), obj, ExpressionOf(context.expr()));
    }

    #endregion

    #region Function Calls

    public override Node VisitCallChain(NebraParser.CallChainContext context)
        => BuildSuffixChain(context.varOrExp(), SuffixesBehind(context.varOrExp()));

    public override Node VisitNumberCallChain(NebraParser.NumberCallChainContext context)
        => BuildSuffixChain(context.number(), SuffixesBehind(context.number()));

    public override Node VisitSuperMethodCall(NebraParser.SuperMethodCallContext context)
        => SuperMethodCall(context, context.SUPER(), context.memberName(), context.args());

    public override Node VisitSuperMethodVarOrExp(NebraParser.SuperMethodVarOrExpContext context)
        => SuperMethodCall(context, context.SUPER(), context.memberName(), context.args());

    /// <summary>
    /// <c>super:method(args)</c> as a call of the method on <c>self</c> that names the base
    /// class's version of it.
    /// </summary>
    private MethodCallExpr SuperMethodCall(ParserRuleContext context, ITerminalNode super, NebraParser.MemberNameContext method, NebraParser.ArgsContext args)
    {
        var receiverSpan = SpanFromTerm(super);
        var receiver = new NameExpr(NewNodeID, receiverSpan, new NameRef("self", receiverSpan));
        return new MethodCallExpr(NewNodeID, SpanFromCtx(context), receiver, NameRefFromMember(method), VisitArgsContent(args)) { IsSuper = true };
    }

    #endregion

    #region Function Definitions (anonymous)

    public override Node VisitFunctionDefExpr(NebraParser.FunctionDefExprContext context)
        => Visit(context.functionDef());

    public override Node VisitFunctionDef(NebraParser.FunctionDefContext context)
    {
        var (parameters, returnType, body, ret) = VisitFuncBodyContent(context.funcBody());
        var isAsync = context.ASYNC() != null;
        var typeParams = VisitTypeParamListContent(context.funcBody().typeParamList());
        var expr = new FunctionDefExpr(NewNodeID, SpanFromCtx(context), parameters, returnType, body, ret, isAsync);
        expr.TypeParams = typeParams;
        return expr;
    }

    public override Node VisitAwaitExpr(NebraParser.AwaitExprContext context)
    {
        var inner = ExpressionOf(context.expr());
        return new AwaitExpr(NewNodeID, SpanFromCtx(context), inner);
    }

    public override Node VisitNewVarOrExp(NebraParser.NewVarOrExpContext context)
    {
        var className = NameRefFromTerm(context.NAME());
        var args = context.exprList()?.expr().Select(e => ExpressionOf(e)).ToList() ?? [];
        return new NewExpr(NewNodeID, SpanFromCtx(context), className, args);
    }

    public override Node VisitSuperCallExpr(NebraParser.SuperCallExprContext context)
    {
        var args = context.exprList()?.expr().Select(e => ExpressionOf(e)).ToList() ?? [];
        return new SuperCallExpr(NewNodeID, SpanFromCtx(context), args);
    }

    #endregion

    #region Tables

    public override Node VisitTableConstructorExpr(NebraParser.TableConstructorExprContext context)
        => Visit(context.tableConstructor());

    public override Node VisitTableConstructor(NebraParser.TableConstructorContext context)
    {
        var fields = new List<TableField>();
        if (context.fieldList() != null)
        {
            foreach (var field in context.fieldList().field())
                fields.Add(VisitTableFieldContent(field));
        }

        return new TableConstructorExpr(NewNodeID, SpanFromCtx(context), fields);
    }

    private TableField VisitTableFieldContent(NebraParser.FieldContext ctx)
    {
        return ctx switch
        {
            NebraParser.BracketFieldContext bf => new TableField(
                TableFieldKind.Bracket, ExpressionOf(bf.expr(0)), null, ExpressionOf(bf.expr(1)), SpanFromCtx(bf)),
            NebraParser.NameFieldContext nf => new TableField(
                TableFieldKind.Named, null, NameRefFromMember(nf.memberName()), ExpressionOf(nf.expr()), SpanFromCtx(nf)),
            NebraParser.FunctionFieldContext ff => new TableField(
                TableFieldKind.Named, null, NameRefFromMember(ff.memberName()), BuildFieldFunction(ff), SpanFromCtx(ff)),
            NebraParser.ValueFieldContext vf => new TableField(
                TableFieldKind.Positional, null, null, ExpressionOf(vf.expr()), SpanFromCtx(vf)),
            _ => throw new InvalidOperationException($"Unknown field type: {ctx.GetType().Name}")
        };
    }

    /// <summary>
    /// Desugars the named-function field shorthand <c>{ function foo(...) ... end }</c> into the
    /// anonymous function that <c>{ foo = function(...) ... end }</c> would have produced. The name
    /// becomes the field key, so nothing downstream has to know the shorthand existed.
    /// </summary>
    private FunctionDefExpr BuildFieldFunction(NebraParser.FunctionFieldContext ctx)
    {
        var (parameters, returnType, body, ret) = VisitFuncBodyContent(ctx.funcBody());
        var expr = new FunctionDefExpr(NewNodeID, SpanFromCtx(ctx), parameters, returnType, body, ret, ctx.ASYNC() != null)
        {
            TypeParams = VisitTypeParamListContent(ctx.funcBody().typeParamList())
        };
        return expr;
    }

    #endregion
}
