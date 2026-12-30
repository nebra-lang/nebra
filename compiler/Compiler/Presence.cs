using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler;

/// <summary>Tells the expressions that always have a value from those that may give <c>nil</c>, whatever their type says.</summary>
internal static class Presence
{
    /// <summary>
    /// Whether the typed <paramref name="value"/> is never <c>nil</c>: a literal, a member of an enum,
    /// the result of an operator, or with <paramref name="strictNil"/> anything of a type without
    /// <c>nil</c>. An entry of a table may be missing in any case.
    /// </summary>
    public static bool IsNeverNil(TypeTable types, Expr value, bool strictNil)
    {
        return value switch
        {
            _ when TypeOf(types, value) is EnumTableType => true,
            ParenExpr paren => IsNeverNil(types, paren.Inner, strictNil),
            StringLiteralExpr or NumberLiteralExpr or BoolLiteralExpr or InterpolatedStringExpr or TableConstructorExpr or FunctionDefExpr
                or TypeOfExpr or TypeCheckExpr or InstanceOfExpr or NewExpr or NameExpr { EnumMember: not null } => true,
            UnaryExpr { Op: UnaryOp.LogicalNot } => true,
            UnaryExpr unary => IsPlain(types, unary.Operand),
            BinaryExpr { Op: BinaryOp.And } both => IsNeverNil(types, both.Left, strictNil) && IsNeverNil(types, both.Right, strictNil),
            BinaryExpr { Op: BinaryOp.Or or BinaryOp.NilCoalesce } either => IsNeverNil(types, either.Right, strictNil),
            BinaryExpr { Op: BinaryOp.Eq or BinaryOp.Neq or BinaryOp.Lt or BinaryOp.Gt or BinaryOp.Lte or BinaryOp.Gte } => true,
            BinaryExpr { JoinsText: true } or BinaryExpr { IsRange: true } => true,
            BinaryExpr binary => IsPlain(types, binary.Left) && IsPlain(types, binary.Right),
            DotAccessExpr { IsOptional: false } member when TypeOf(types, member.Object) is EnumTableType => true,
            IndexAccessExpr => false,
            DotAccessExpr entry when TypeOf(types, entry.Object) is TableMapType => false,
            _ => strictNil && TypeOf(types, value) is { } type && HasNoNil(type),
        };
    }

    private static Type? TypeOf(TypeTable types, Expr value) => types.GetByID(value.Type, out var type) ? type : null;

    /// <summary>Whether <paramref name="operand"/> is a plain value, for which Lua itself knows the operators.</summary>
    private static bool IsPlain(TypeTable types, Expr operand) =>
        TypeOf(types, operand) is LiteralType or EnumType or { Kind: TypeKind.PrimitiveNumber or TypeKind.PrimitiveString or TypeKind.PrimitiveBool };

    private static bool HasNoNil(Type type) => type switch
    {
        UnionType union => union.Types.TrueForAll(HasNoNil),
        LiteralType or EnumType or ClassType or ClassTableType or InterfaceType or StructType or TableArrayType or TableMapType or FunctionType => true,
        _ => type.Kind is TypeKind.PrimitiveNumber or TypeKind.PrimitiveString or TypeKind.PrimitiveBool or TypeKind.PrimitiveFunction
            or TypeKind.PrimitiveThread or TypeKind.PrimitiveUserdata,
    };
}
