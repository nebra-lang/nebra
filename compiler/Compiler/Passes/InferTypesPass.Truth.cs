using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>What the values of a type are to <c>and</c> and <c>or</c>, which go by <c>nil</c> and <c>false</c>.</summary>
public sealed partial class InferTypesPass
{
    /// <summary>The variables assigned after their declaration, of the file asked for last.</summary>
    private (PreparsedFile File, HashSet<SymID> Variables)? _assignedVariables;

    /// <summary>
    /// The part of <paramref name="type"/> that is <c>nil</c> or <c>false</c>, which <c>and</c> gives instead of its right
    /// side: only <c>false</c> of <c>boolean</c>. Empty for a type whose values are all truthy.
    /// </summary>
    private List<Type> FalsyPartsOf(PassContext pc, TypID type) =>
        MembersOf(pc, ApparentType(pc, type)).Where(member => IsFalsyAtTimes(pc, member))
            .Select(member => member.Kind is TypeKind.PrimitiveBool or TypeKind.Predicate ? pc.Types.LiteralOf(LiteralValue.Of(false)) : member)
            .ToList();

    /// <summary>Whether a value of <paramref name="member"/> may be <c>nil</c> or <c>false</c>. What a type parameter stands for fits its bounds.</summary>
    private bool IsFalsyAtTimes(PassContext pc, Type member) =>
        member is TypeParameterType typeParameter && BoundsOf(typeParameter) is { Count: > 0 } bounds
            ? bounds.TrueForAll(bound => CanBeFalsy(pc, bound))
            : MayBeFalse(member) || MayBeNil(member);

    /// <summary>The type of <c>true</c> or <c>false</c> where <paramref name="value"/> is written as one, else <paramref name="type"/>.</summary>
    private static TypID TruthOr(PassContext pc, Expr value, TypID type) => Unparen(value) is BoolLiteralExpr ? LiteralOr(pc, Unparen(value), type) : type;

    /// <summary><paramref name="type"/> without the <c>false</c> of a <c>boolean</c>, where <c>nil</c> and a <c>false</c> of its own are gone already.</summary>
    private TypID WithoutFalse(PassContext pc, TypID type)
    {
        var members = MembersOf(pc, type).ToList();
        return members.Exists(member => member.Kind == TypeKind.PrimitiveBool)
            ? UnionOfValues(pc, members.Select(member => member.Kind == TypeKind.PrimitiveBool ? pc.Types.LiteralOf(LiteralValue.Of(true)) : member))
            : type;
    }

    /// <summary>
    /// The type of a value that is of any of <paramref name="types"/>: <c>true</c> and <c>false</c> together are
    /// <c>boolean</c>, and <c>nil</c> comes last.
    /// </summary>
    private TypID UnionOfValues(PassContext pc, IEnumerable<Type> types)
    {
        var members = types.SelectMany(type => MembersOf(pc, type.ID)).DistinctBy(member => member.ID).ToList();
        if (members.Exists(member => member.Kind == TypeKind.PrimitiveBool) || members.Count(IsTruthValue) == 2)
            members = members.Select(member => IsTruthValue(member) ? pc.Types.PrimBool : member).DistinctBy(member => member.ID).ToList();

        return JoinTypes(pc, members.OrderBy(member => member.Kind == TypeKind.PrimitiveNil));
    }

    private static bool IsTruthValue(Type type) => type is LiteralType { Value.Kind: LiteralKind.Boolean };

    /// <summary>
    /// The type the variable <paramref name="name"/> is declared with when its first value is of type
    /// <paramref name="type"/>. One assigned again takes any <c>boolean</c> where that value is <c>true</c> or
    /// <c>false</c> only, and is known to be of the narrower type until then.
    /// </summary>
    private TypID TypeOfVariable(PassContext pc, NameRef name, TypID type)
    {
        if (!MembersOf(pc, type).Any(IsTruthValue) || !pc.Config.ReplMode && !IsAssignedAgain(pc, name.Sym)) return type;

        _narrowed = _narrowed.SetItem(new SymPath(name.Sym), type);
        return UnionOfValues(pc, MembersOf(pc, type).Select(member => IsTruthValue(member) ? pc.Types.PrimBool : member));
    }

    private bool IsAssignedAgain(PassContext pc, SymID variable)
    {
        if (_assignedVariables is not var (file, variables) || file != pc.File)
        {
            var hir = pc.File!.Hir;
            IEnumerable<Node> nodes = hir.Return == null ? hir.Body : [.. hir.Body, hir.Return];
            variables = nodes.SelectMany(AssignedIn).OfType<SymPath>().Select(path => path.Sym).ToHashSet();
            _assignedVariables = (pc.File, variables);
        }

        return variables.Contains(variable);
    }
}
