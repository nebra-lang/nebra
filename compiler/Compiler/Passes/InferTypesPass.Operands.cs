using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Operands that name a member of an enum without the enum, such as <c>board[Up]</c> or <c>step * Down</c>. Like an
/// argument, such an operand is typed for the parameter of the operator that takes it.
/// </summary>
public sealed partial class InferTypesPass
{
    /// <summary>
    /// Types both sides of an operator that evaluates both. The operator belongs to the left one, which for
    /// <c>a &gt; b</c> and <c>a &gt;= b</c> is <c>b</c>.
    /// </summary>
    private (TypID Left, TypID Right) SynthesizeOperands(PassContext pc, BinaryExpr binary)
    {
        if (binary.Op is BinaryOp.Gt or BinaryOp.Gte && NamesEnumMember(binary.Left))
        {
            var owner = SynthesizeOne(pc, binary.Right);
            return (SynthesizeOperand(pc, binary.Left, owner, binary.Op), owner);
        }

        var left = SynthesizeOne(pc, binary.Left);
        return (left, SynthesizeOperand(pc, binary.Right, left, binary.Op));
    }

    private TypID SynthesizeOperand(PassContext pc, Expr operand, TypID owner, BinaryOp op)
    {
        if (!NamesEnumMember(operand) || BinaryOpToMetamethod(op) is not { } metamethod) return SynthesizeOne(pc, operand);

        var expected = OperandOf(pc, owner, metamethod);
        return SynthesizeOne(pc, operand, expected == TypID.Invalid && metamethod == "__eq" ? owner : expected);
    }

    /// <summary>Whether <paramref name="operand"/> may be, or hold, a member of an enum written without the enum.</summary>
    private static bool NamesEnumMember(Expr operand) => operand switch
    {
        NameExpr { IsUnresolved: true } => true,
        ParenExpr paren => NamesEnumMember(paren.Inner),
        BinaryExpr { Op: BinaryOp.And } both => NamesEnumMember(both.Right),
        BinaryExpr { Op: BinaryOp.Or or BinaryOp.NilCoalesce } either => NamesEnumMember(either.Left) || NamesEnumMember(either.Right),
        MatchExpr match => match.Arms.Exists(arm => NamesEnumMember(arm.Value)),
        TableConstructorExpr table => table.Fields.Exists(field => NamesEnumMember(field.Value)),
        _ => false,
    };

    /// <summary>
    /// What the operator <paramref name="metamethod"/> of <paramref name="owner"/> takes at <paramref name="position"/>, behind
    /// the owner itself: the parameters of all of its overloads, only of those that take <paramref name="key"/> where there is
    /// one. An invalid type where the owner has no such operator.
    /// </summary>
    private TypID OperandOf(PassContext pc, TypID owner, string metamethod, int position = 1, TypID? key = null)
    {
        var taken = OperandsOf(pc, owner)
            .SelectMany(member => OperatorsNamed(pc, member, metamethod))
            .Where(function => key is not { } given || ParameterAt(function, 1) is { } parameter && IsTypeAssignable(pc, parameter.ID, given))
            .Select(function => ParameterAt(function, position))
            .OfType<Type>()
            .DistinctBy(parameter => parameter.ID)
            .ToList();
        return taken.Count == 0 ? TypID.Invalid : pc.Types.UnionOf(taken);
    }

    /// <summary>The operators <paramref name="metamethod"/> of a value of <paramref name="owner"/>: those of its class, its metatable and its extensions.</summary>
    private IEnumerable<FunctionType> OperatorsNamed(PassContext pc, Type owner, string metamethod)
    {
        var declared = owner is ClassType classType ? CollectMethodOverloads(pc, classType, metamethod, staticOnly: false).Fns : [];
        var held = MetamethodOf(pc, owner.ID, metamethod);
        var extensions = pc.Types.ExtendedTypes.Count == 0
            ? []
            : TypeExtensions.Of(owner, pc.Types).Where(member => member.Kind == ExtensionMemberKind.Operator && member.Name.Name == metamethod).Select(member => member.Signature!);
        return declared.Concat(held == null ? [] : [held]).Concat(extensions);
    }
}
