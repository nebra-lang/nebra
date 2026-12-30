using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>Members of an enum written without it as arguments of a function with several overloads, as in <c>show(High)</c>.</summary>
public sealed partial class InferTypesPass
{
    /// <summary>
    /// Whether <see cref="CouldFit"/> only takes a name without a declaration for a member of an enum. Otherwise such a
    /// name fits every type, as any value may be behind it until it is reported.
    /// </summary>
    private bool _asksForEnumMembers;

    /// <summary>
    /// Those of the overloads at the positions <paramref name="fitting"/> with an enum for every argument that names a
    /// member of one, or all of them where none has.
    /// </summary>
    private List<int> TakingEnumMembers(PassContext pc, IReadOnlyList<FunctionType> overloads, List<int> fitting, CallArguments arguments)
    {
        if (fitting.Count == 0 || !arguments.Written.Any(NamesEnumMember)) return fitting;

        var naming = fitting.FindAll(index => TakesEnumMembers(pc, overloads[index], arguments));
        return naming.Count > 0 ? naming : fitting;
    }

    /// <summary>Whether <paramref name="function"/> takes <paramref name="arguments"/> and has an enum for every name of a member among them.</summary>
    private bool TakesEnumMembers(PassContext pc, FunctionType function, CallArguments arguments)
    {
        _asksForEnumMembers = true;
        try
        {
            return Takes(pc, function, arguments);
        }
        finally
        {
            _asksForEnumMembers = false;
        }
    }

    /// <summary>
    /// Whether the type of <paramref name="value"/> stays open although it names a member of an enum: the functions
    /// that take it, which want one of the types <paramref name="expected"/>, have different enums with that member, or
    /// another part of the value has no type.
    /// </summary>
    private bool IsUntypedMember(PassContext pc, Expr value, IReadOnlyList<Type> expected) => value switch
    {
        NameExpr { IsUnresolved: true } name => expected.SelectMany(type => EnumsIn(pc, type.ID)).Where(type => HasMember(type, name)).DistinctBy(type => type.ID).Count() != 1,
        ParenExpr paren => IsUntypedMember(pc, paren.Inner, expected),
        BinaryExpr { Op: BinaryOp.And } both => IsUntypedMember(pc, both.Right, expected),
        BinaryExpr { Op: BinaryOp.Or or BinaryOp.NilCoalesce } either => IsUntypedMember(pc, either.Left, expected) || IsUntypedMember(pc, either.Right, expected),
        MatchExpr match => match.Arms.Exists(arm => IsUntypedMember(pc, arm.Value, expected)),
        _ => IsUntyped(pc, FirstValue(pc, Probe(pc, value))),
    };

    /// <summary>
    /// Types the arguments that name a member of an enum for the first of <paramref name="overloads"/> with one there, so
    /// a call no overload takes is not reported for them as well.
    /// </summary>
    private void AdoptEnumMembers(PassContext pc, IReadOnlyList<FunctionType> overloads, CallArguments arguments)
    {
        for (var position = arguments.Receivers; position < arguments.Types.Count; position++)
        {
            if (arguments.WrittenAt(position) is not { } written || !_waiting.ContainsKey(written) || !NamesEnumMember(written)) continue;

            var parameters = overloads.Select(overload => ParameterAt(overload, position)).OfType<Type>().Where(parameter => parameter.Kind != TypeKind.PrimitiveAny);
            if (parameters.FirstOrDefault(parameter => !IsUntypedMember(pc, written, [parameter])) is { } expected)
                arguments.Types[position] = SynthesizeFor(pc, written, expected.ID);
        }
    }

    private static bool HasMember(EnumType type, NameExpr name) => type.Members.Any(member => member.Name == name.Name.Name);
}
