using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>Calls whose overload is only known at runtime, by the values that arrive.</summary>
public sealed partial class InferTypesPass
{
    /// <summary>
    /// The function a call may take any of <paramref name="candidates"/> for is checked as: like <paramref name="picked"/>,
    /// with <c>any</c> where the others take something else, and with a result that holds for all of them.
    /// </summary>
    private FunctionType StandingForAll(PassContext pc, FunctionType picked, IReadOnlyList<FunctionType> candidates)
    {
        if (candidates.All(candidate => candidate.ID == picked.ID)) return picked;

        var parameters = picked.ParamTypes.Select((type, position) =>
            candidates.All(candidate => ParameterAt(candidate, position) is not { } other || other.ID == type.ID) ? type : pc.Types.PrimAny);
        var function = picked.With(parameters, picked.ParamNames, ResultOfAny(pc, candidates), picked.VarargType, picked.DefaultParams, null);
        function.CallbackParamIndex = picked.CallbackParamIndex;
        return (FunctionType)pc.Types.DeclareType(function);
    }

    /// <summary>What a call of one of <paramref name="candidates"/> returns: the widest of their results, or <c>any</c> when none holds for all.</summary>
    private Type ResultOfAny(PassContext pc, IReadOnlyList<FunctionType> candidates)
    {
        var results = candidates.Select(candidate => candidate.ReturnType).DistinctBy(type => type.ID).ToList();
        if (results.Count == 1) return results[0];

        var widest = results.Exists(ContainsTypeParameter) ? null : results
            .OrderByDescending(type => IsNullable(pc, type.ID))
            .FirstOrDefault(type => results.TrueForAll(other => IsTypeAssignable(pc, type.ID, other.ID)));
        if (widest != null) return widest;

        return results.Exists(type => type is TupleType or VariadicType) ? pc.Types.DeclareType(new VariadicType(pc.Types.PrimAny)) : pc.Types.PrimAny;
    }

    /// <summary>
    /// The overloads that take <paramref name="arguments"/> only where one that may be <c>nil</c> is, such as
    /// <c>(value: nil)</c> for an argument of type <c>number?</c>.
    /// </summary>
    private IEnumerable<int> TakingOnlyNil(PassContext pc, IReadOnlyList<FunctionType> overloads, IEnumerable<int> reachable, CallArguments arguments)
    {
        if (pc.Config.Rules.StrictNil) return [];

        var types = arguments.Types.Select((type, position) => position >= arguments.Receivers && IsNullable(pc, TypeAlone(pc, arguments, position)) ? pc.Types.PrimNil.ID : type).ToList();
        if (types.SequenceEqual(arguments.Types)) return [];

        var missing = new CallArguments(arguments.Span, arguments.Written, types, arguments.Rest, arguments.Receivers);
        return reachable.Where(index => TakesNil(pc, overloads[index], missing, type => type.Kind == TypeKind.PrimitiveNil) && Takes(pc, overloads[index], missing));
    }
}
