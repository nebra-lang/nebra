using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>The fields a table type says to have through its metatable, as <c>{ meta __call: (any, number) -> string }</c>.</summary>
public sealed partial class InferTypesPass
{
    private static Type? MetaFieldOf(Type type, string name) =>
        (type as StructType)?.Fields.Find(field => field.IsMeta && field.Name.Name == name)?.Type;

    /// <summary>The metamethod <paramref name="name"/> of a table of <paramref name="type"/>, also behind <c>nil</c> and as the bound of a type parameter.</summary>
    private FunctionType? MetamethodOf(PassContext pc, TypID type, string name) =>
        MetaFieldOf(GetType(pc, MemberTypeOf(pc, StripNil(pc, type))), name) as FunctionType;

    /// <summary>
    /// Types a binary operator through the metamethod of one of its operands, the first one that has it as in
    /// Lua, which takes both operands. <c>a &gt; b</c> runs as <c>b &lt; a</c>, and <c>==</c> only asks two tables.
    /// </summary>
    private bool TryMetaBinaryOperator(PassContext pc, BinaryExpr binary, TypID left, TypID right, out TypID result)
    {
        result = pc.Types.PrimBool.ID;
        if (BinaryOpToMetamethod(binary.Op) is not { } name) return false;

        var isEquality = binary.Op is BinaryOp.Eq or BinaryOp.Neq;
        if (isEquality && new[] { left, right }.Any(operand => IsNullable(pc, operand) || MayBeNoTable(pc, operand))) return false;

        var (first, second) = ((binary.Left, left), (binary.Right, right));
        if (binary.Op is BinaryOp.Gt or BinaryOp.Gte) (first, second) = (second, first);
        return TryMetamethod(pc, name, [first, second], isEquality || IsOrder(binary.Op), ref result);
    }

    /// <summary>Types an operator with one operand through the metamethod the type of the operand declares.</summary>
    private bool TryMetaUnaryOperator(PassContext pc, UnaryExpr unary, TypID operand, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        return UnaryOpToMetamethod(unary.Op) is { } name && TryMetamethod(pc, name, [(unary.Operand, operand)], false, ref result);
    }

    private bool TryMetamethod(PassContext pc, string name, (Expr Value, TypID Type)[] operands, bool answersCondition, ref TypID result)
    {
        var owner = Array.Find(operands, operand => MetamethodOf(pc, operand.Type, name) != null);
        if (owner.Value == null) return false;
        if (operands[0].Type == pc.Types.PrimAny.ID)
        {
            if (!answersCondition) result = pc.Types.PrimAny.ID;
            return true;
        }

        EnsureNotNil(pc, owner.Value.Span, owner.Type);
        var metamethod = MetamethodOf(pc, owner.Type, name)!;
        foreach (var (operand, position) in operands.Select((operand, position) => (operand, position)))
        {
            if (ParameterAt(metamethod, position) is { } parameter && !FitsWithoutNil(parameter.ID, operand.Type))
                pc.Diag.Report(operand.Value.Span, DiagnosticCode.ErrTypeMismatch, TypeName(pc, parameter.ID), TypeName(pc, operand.Type));
        }

        if (!answersCondition) result = FirstValue(pc, metamethod.ReturnType.ID);
        return true;

        bool FitsWithoutNil(TypID parameter, TypID type) => IsTypeAssignable(pc, parameter, type) || type == owner.Type && IsTypeAssignable(pc, parameter, StripNil(pc, type));
    }

    /// <summary>
    /// Types calling a table through its <c>__call</c>, which takes the table itself in front of
    /// <paramref name="arguments"/>. One written without any parameter is not checked for that.
    /// </summary>
    private bool TryMetaCall(PassContext pc, Type callee, CallArguments arguments, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        if (MetaFieldOf(callee, "__call") is not FunctionType metamethod) return false;

        var takesTable = metamethod.ParamTypes.Count > 0 || metamethod.IsVararg;
        result = CompleteCall(pc, metamethod, takesTable ? arguments.WithReceiver(callee.ID) : arguments);
        return true;
    }

    /// <summary>
    /// The type of the entry <paramref name="key"/> a table of <paramref name="type"/> has through its metatable:
    /// read through <c>__index</c>, or taken by <c>__newindex</c> when <paramref name="isAssigned"/>. Either is a
    /// function called with the key, or another table. <c>null</c> when it has none.
    /// </summary>
    private TypID? MetaEntryOf(PassContext pc, StructType type, TypID key, TextSpan span, bool isAssigned)
    {
        if (isAssigned && MetaFieldOf(type, "__newindex") is { } writer) return Entry(writer, function => ParameterAt(function, 2)?.ID ?? pc.Types.PrimAny.ID);
        return MetaFieldOf(type, "__index") is { } reader ? Entry(reader, function => FirstValue(pc, function.ReturnType.ID)) : null;

        TypID? Entry(Type behind, Func<FunctionType, TypID> valueOf)
        {
            if (behind is not FunctionType function) return EntryOf(pc, behind, key, span, isAssigned);
            if (ParameterAt(function, 1) is { } parameter) EnsureAssignable(pc, span, parameter.ID, key);
            return valueOf(function);
        }
    }

    /// <summary>The type of the entry <paramref name="key"/> of a table of <paramref name="type"/>, <c>null</c> when it has none.</summary>
    private TypID? EntryOf(PassContext pc, Type type, TypID key, TextSpan span, bool isAssigned)
    {
        if (type.Kind == TypeKind.PrimitiveAny) return type.ID;
        if (GetType(pc, key) is LiteralType { Value.StringValue: { } name })
            return MemberOf(pc, type, name)?.ID ?? (type is StructType structure ? MetaEntryOf(pc, structure, key, span, isAssigned) : null);
        if (type is TableMapType map) return IsTypeAssignable(pc, map.KeyType.ID, key) ? map.ValueType.ID : null;
        if (Type.ElementTypeOf(type) is { } element && IsTypeAssignable(pc, pc.Types.PrimNumber.ID, key)) return element.ID;
        return Type.FieldNamesOf(type) != null && TakesUnknownKey(pc, key) ? pc.Types.PrimAny.ID : null;
    }
}
