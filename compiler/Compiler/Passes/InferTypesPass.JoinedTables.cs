using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    private readonly NestedResults<Type?> _joinedInside = new();

    /// <summary>
    /// The type that takes both tables <paramref name="one"/> and <paramref name="other"/> and knows the
    /// fields of either: one that only one of them has may be missing. Lists are joined by their
    /// elements. <c>null</c> for other types and for tables a field of which holds different types.
    /// </summary>
    private Type? JoinedTables(PassContext pc, Type one, Type other)
    {
        if (one.ID == other.ID) return one;
        return one is TableArrayType or StructType && one.Kind == other.Kind ? _joinedInside.Within((one.ID, other.ID), () => JoinedByParts(pc, one, other)) : null;
    }

    private Type? JoinedByParts(PassContext pc, Type one, Type other)
    {
        if (one is TableArrayType list && other is TableArrayType further)
            return JoinedMembers(pc, list.ElementType, further.ElementType) is { } element ? GetType(pc, pc.Types.ArrayOf(element)) : null;
        if (one is not StructType table || other is not StructType next || table.Fields.Concat(next.Fields).Any(field => field.IsMeta)) return null;

        var fields = new List<StructType.Field>();
        foreach (var (field, second) in table.Fields.Select(field => (field, next.Fields.Find(candidate => candidate.Name.Name == field.Name.Name))))
        {
            var type = second == null ? GetType(pc, MakeNullable(pc, field.Type.ID)) : JoinedMembers(pc, field.Type, second.Type);
            if (type == null) return null;
            fields.Add(new StructType.Field(field.Name, type));
        }

        fields.AddRange(next.Fields.Where(field => fields.TrueForAll(known => known.Name.Name != field.Name.Name))
            .Select(field => new StructType.Field(field.Name, GetType(pc, MakeNullable(pc, field.Type.ID)))));
        return GetType(pc, pc.Types.StructOf(fields));
    }

    /// <summary>The type of a field or an element that is <paramref name="one"/> in one table and <paramref name="other"/> in another, <c>null</c> when they have nothing in common.</summary>
    private Type? JoinedMembers(PassContext pc, Type one, Type other)
    {
        if (JoinedTables(pc, one, other) is { } joined) return joined;
        if (one.Kind == TypeKind.PrimitiveAny || other.Kind == TypeKind.PrimitiveAny) return pc.Types.PrimAny;

        var common = GetType(pc, CommonType(pc, [one.ID, other.ID]));
        return common.Kind == TypeKind.PrimitiveAny ? null : common;
    }

    /// <summary>
    /// The type of a value that is <paramref name="one"/> or <paramref name="other"/>: tables joined, or else the
    /// wider of the two. <c>null</c> when neither takes the other.
    /// </summary>
    private TypID? WiderType(PassContext pc, TypID one, TypID other)
    {
        if (JoinedTables(pc, GetType(pc, one), GetType(pc, other)) is { } joined) return joined.ID;
        if (!IsTypeAssignable(pc, one, other)) return IsTypeAssignable(pc, other, one) ? other : null;

        var holdsUnknown = GetType(pc, other) is TupleType values && values.Fields.Exists(field => field.Type.Kind == TypeKind.PrimitiveAny);
        return holdsUnknown && IsTypeAssignable(pc, other, one) ? JoinResults(pc, [one, other]) : one;
    }
}
