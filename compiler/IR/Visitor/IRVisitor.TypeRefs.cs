using Nebra.Diagnostics;

namespace Nebra.IR;

internal partial class IRVisitor
{
    private static readonly Dictionary<string, TypeKind> PrimitiveTypes = new(StringComparer.Ordinal)
    {
        { "string", TypeKind.PrimitiveString },
        { "number", TypeKind.PrimitiveNumber },
        { "boolean", TypeKind.PrimitiveBool },
        { "any", TypeKind.PrimitiveAny },
        { "thread", TypeKind.PrimitiveThread },
        { "userdata", TypeKind.PrimitiveUserdata },
        { "never", TypeKind.PrimitiveNever }
    };

    public override Node VisitBareFunctionType(NebraParser.BareFunctionTypeContext context)
        => new PrimitiveTypeRef(NewNodeID, SpanFromCtx(context), TypeKind.PrimitiveFunction);
    
    /// <summary>A union. The <c>...</c> in front of one covers all of it, as it does behind the <c>...</c> of a parameter: <c>...A | B</c> is <c>...(A | B)</c>.</summary>
    public override Node VisitUnionType(NebraParser.UnionTypeContext context)
    {
        var types = context.typeSingle().Select(t => TypeOf(t)).ToList();
        if (types.Count == 1) return types[0];

        var span = SpanFromCtx(context);
        if (types[0] is not VariadicTypeRef open || context.typeSingle(0).Start.Type != NebraParser.ELLIPSIS) return new UnionTypeRef(NewNodeID, span, types);
        return new VariadicTypeRef(NewNodeID, span, new UnionTypeRef(NewNodeID, span, [open.ElementType, .. types.Skip(1)]));
    }

    public override Node VisitPostfixType(NebraParser.PostfixTypeContext context)
    {
        var result = TypeOf(context.typeAtom());
        var start = SpanFromCtx(context);
        foreach (var suffix in context.typeSuffix())
        {
            var end = SpanFromCtx(suffix);
            var span = new TextSpan(filename, start.StartLn, start.StartCol, end.EndLn, end.EndCol);
            result = suffix switch
            {
                NebraParser.ArraySuffixContext => new ArrayTypeRef(NewNodeID, span, result),
                NebraParser.NullableSuffixContext => new NullableTypeRef(NewNodeID, span, result),
                NebraParser.IndexedAccessSuffixContext indexed => new IndexedAccessTypeRef(NewNodeID, span, result, TypeOf(indexed.typeExpr())),
                _ => throw new InvalidOperationException($"Unknown type suffix: {suffix.GetType().Name}")
            };
        }

        return result;
    }

    public override Node VisitKeyOfType(NebraParser.KeyOfTypeContext context)
        => new KeyOfTypeRef(NewNodeID, SpanFromCtx(context), TypeOf(context.typeSingle()));

    public override Node VisitStringLiteralType(NebraParser.StringLiteralTypeContext context)
    {
        if (Visit(context.str()) is StringLiteralExpr literal)
            return new LiteralTypeRef(NewNodeID, SpanFromCtx(context), LiteralValue.Of(literal.Value));

        diag.Report(SpanFromCtx(context), DiagnosticCode.ErrInterpolatedLiteralType);
        return new PrimitiveTypeRef(NewNodeID, SpanFromCtx(context), TypeKind.PrimitiveString);
    }

    public override Node VisitNumberLiteralType(NebraParser.NumberLiteralTypeContext context)
    {
        var literal = (NumberLiteralExpr)Visit(context.number());
        return new LiteralTypeRef(NewNodeID, SpanFromCtx(context), LiteralValue.Of(literal, context.MINUS() != null));
    }

    public override Node VisitTrueLiteralType(NebraParser.TrueLiteralTypeContext context)
        => new LiteralTypeRef(NewNodeID, SpanFromCtx(context), LiteralValue.Of(true));

    public override Node VisitFalseLiteralType(NebraParser.FalseLiteralTypeContext context)
        => new LiteralTypeRef(NewNodeID, SpanFromCtx(context), LiteralValue.Of(false));

    public override Node VisitNilType(NebraParser.NilTypeContext context)
        => new PrimitiveTypeRef(NewNodeID, SpanFromCtx(context), TypeKind.PrimitiveNil);

    public override Node VisitNamedType(NebraParser.NamedTypeContext context)
    {
        var nameText = TextOf(context.NAME());
        var typeArgList = context.typeArgList();

        if (typeArgList != null)
        {
            if (PrimitiveTypes.TryGetValue(nameText, out var value))
            {
                diag.Report(SpanFromCtx(context), DiagnosticCode.ErrGenericOnPrimitive, nameText);
                return new PrimitiveTypeRef(NewNodeID, SpanFromCtx(context), value);
            }

            var args = VisitTypeArgListContent(typeArgList);
            return new GenericTypeRef(NewNodeID, SpanFromCtx(context), NameRefFromTerm(context.NAME()), args);
        }

        if (PrimitiveTypes.TryGetValue(nameText, out var kind))
        {
            return new PrimitiveTypeRef(NewNodeID, SpanFromCtx(context), kind);
        }

        // `void` documents "no return value". It is an alias for `nil`: a function
        // that returns nothing yields `nil`, and a `nil`/`void` return is exempt from
        // the missing-return check. Modelling true zero-value `none` semantics (distinct
        // from `nil`) is tracked with the return-arity work (variadic returns).
        if (nameText == "void")
        {
            return new PrimitiveTypeRef(NewNodeID, SpanFromCtx(context), TypeKind.PrimitiveNil);
        }

        if (nameText == "table")
        {
            var span = SpanFromCtx(context);
            return new MapTypeRef(NewNodeID, span, new PrimitiveTypeRef(NewNodeID, span, TypeKind.PrimitiveAny),
                new PrimitiveTypeRef(NewNodeID, span, TypeKind.PrimitiveAny)) { IsTable = true };
        }

        return new NamedTypeRef(NewNodeID, SpanFromCtx(context), NameRefFromTerm(context.NAME()));
    }

    public override Node VisitVariadicType(NebraParser.VariadicTypeContext context)
    {
        var element = TypeOf(context.typeSingle());
        return ReportsResultsAsValue(context) ? new PrimitiveTypeRef(NewNodeID, SpanFromCtx(context), TypeKind.PrimitiveAny) : new VariadicTypeRef(NewNodeID, SpanFromCtx(context), element);
    }

    public override Node VisitFuncType(NebraParser.FuncTypeContext context)
        => Visit(context.functionType());

    public override Node VisitTableType_(NebraParser.TableType_Context context)
        => Visit(context.tableType());

    public override Node VisitGroupedOrTupleType(NebraParser.GroupedOrTupleTypeContext context)
    {
        var types = context.typeExpr().Select(t => TypeOf(t)).ToList();
        if (types.Count == 1) return types[0];
        return ReportsResultsAsValue(context) ? new PrimitiveTypeRef(NewNodeID, SpanFromCtx(context), TypeKind.PrimitiveAny) : new TupleTypeRef(NewNodeID, SpanFromCtx(context), WithOpenEnd(types));
    }

    /// <summary>
    /// The parts of a tuple with a <c>...T</c> that is not the last one. Nobody knows at which place the parts after it
    /// start, so <c>(A, ...B, C)</c> is <c>(A, ...(B | C))</c>.
    /// </summary>
    private List<TypeRef> WithOpenEnd(List<TypeRef> types)
    {
        var start = types.FindIndex(type => type is VariadicTypeRef);
        if (start < 0 || start == types.Count - 1) return types;

        var rest = types.Skip(start).Select(type => type is VariadicTypeRef open ? open.ElementType : type).ToList();
        var span = types[start].Span;
        return [.. types.Take(start), new VariadicTypeRef(NewNodeID, span, new UnionTypeRef(NewNodeID, span, rest))];
    }

    /// <summary>
    /// Reports the tuple or <c>...T</c> <paramref name="type"/> where a single value is described, such as a variable, a
    /// field or what a getter gives. Only the results of a function, or the values <c>as</c> takes them for, are several; <c>...T</c> may
    /// also be part of a tuple or end the parameters of a function type.
    /// </summary>
    private bool ReportsResultsAsValue(NebraParser.TypeAtomContext type)
    {
        for (var outer = type.Parent; ; outer = outer.Parent)
        {
            switch (outer)
            {
                case NebraParser.PostfixTypeContext postfix when postfix.typeSuffix().All(suffix => suffix is NebraParser.NullableSuffixContext):
                case NebraParser.UnionTypeContext:
                case NebraParser.GroupedOrTupleTypeContext { } group when (group.typeExpr().Length == 1 || type is NebraParser.VariadicTypeContext):
                    continue;
                case NebraParser.PlainReturnContext { Parent.Parent: not (NebraParser.ClassAccessorMemberContext or NebraParser.DeclareClassAccessorMemberContext
                    or NebraParser.ExtendGetterMemberContext or NebraParser.DeclareExtendGetterMemberContext) }:
                case NebraParser.FunctionTypeContext or NebraParser.TypeCastExprContext or NebraParser.ConcreteTypeArgContext:
                case NebraParser.FunctionTypeParamContext when type is NebraParser.VariadicTypeContext:
                    return false;
                default:
                    if (WrittenText(type) is { } written) diag.Report(SpanFromCtx(type), DiagnosticCode.ErrResultsAsValue, written);
                    return true;
            }
        }
    }

    public override Node VisitFunctionType(NebraParser.FunctionTypeContext context)
    {
        var parameters = context.functionTypeParams()?.functionTypeParam() ?? [];
        var paramTypes = parameters.Select(parameter => TypeOf(parameter.typeExpr())).ToList();
        var returnType = TypeOf(context.typeExpr());
        return new FunctionTypeRef(NewNodeID, SpanFromCtx(context), paramTypes, returnType)
        {
            ParamNames = parameters.Select(parameter => parameter.memberName()?.GetText()).ToList()
        };
    }

    public override Node VisitEmptyTableType(NebraParser.EmptyTableTypeContext context)
        => new StructTypeRef(NewNodeID, SpanFromCtx(context), []);

    public override Node VisitMapType(NebraParser.MapTypeContext context)
    {
        var keyType = TypeOf(context.typeExpr(0));
        var valueType = TypeOf(context.typeExpr(1));
        return new MapTypeRef(NewNodeID, SpanFromCtx(context), keyType, valueType);
    }

    public override Node VisitStructType(NebraParser.StructTypeContext context)
    {
        var fields = context.structField().Select(f => new StructTypeField(
            NameRefFromField(f.fieldName()),
            TypeOf(f.typeExpr()),
            f.metaModifier() != null,
            SpanFromCtx(f)
        )).ToList();
        return new StructTypeRef(NewNodeID, SpanFromCtx(context), fields);
    }
}
