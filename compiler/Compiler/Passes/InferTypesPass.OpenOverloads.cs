using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>Calls whose overload is only known at runtime, by the values that arrive.</summary>
public sealed partial class InferTypesPass
{
    /// <summary>
    /// Whether the values that arrive decide which of the overloads <paramref name="taking"/> the arguments runs, as
    /// <paramref name="picked"/>, the first of them, asks for more than is known: how many values the last argument
    /// gives, or what one without a type holds.
    /// </summary>
    private bool DependsOnValues(PassContext pc, FunctionType picked, IReadOnlyList<FunctionType> taking, CallArguments arguments)
    {
        if (arguments.Rest != null) return true;

        return Enumerable.Range(arguments.Receivers, arguments.Types.Count - arguments.Receivers)
            .Any(position => ParameterAt(picked, position) is { } parameter && !RuntimeValues.TakesAnything(parameter)
                && IsUntyped(pc, taking, arguments, position) && !(HoldsAnyTable(pc, parameter.ID) && HoldsAnyTable(pc, arguments.Types[position])));
    }

    /// <summary>Whether the argument at <paramref name="position"/> has no type that tells which of the overloads <paramref name="taking"/> it is for.</summary>
    private bool IsUntyped(PassContext pc, IReadOnlyList<FunctionType> taking, CallArguments arguments, int position) => arguments.WrittenAt(position) switch
    {
        TableConstructorExpr or FunctionDefExpr => false,
        { } written when _waiting.ContainsKey(written) && NamesEnumMember(written) => IsUntypedMember(pc, written, taking.Select(function => ParameterAt(function, position)).OfType<Type>().ToList()),
        _ => IsUntyped(pc, TypeAlone(pc, arguments, position)),
    };

    private static bool IsUntyped(PassContext pc, TypID id) =>
        pc.Pkg!.Types.GetByID(id, out var type) && (type.Kind is TypeKind.PrimitiveAny or TypeKind.PrimitiveFunction || IsAnyTable(type));

    /// <summary>
    /// Whether the dispatcher may pick <paramref name="function"/> for <paramref name="arguments"/>. It goes by the
    /// values, so it tells a <c>Square</c> held in a variable typed <c>Shape</c> and drops arguments there is no parameter for.
    /// </summary>
    private bool MayRun(PassContext pc, FunctionType function, CallArguments arguments)
    {
        if (arguments.Types.Count < function.MinParamCount && arguments.Rest == null) return false;

        for (var position = arguments.Receivers; position < arguments.Types.Count; position++)
        {
            if (ParameterAt(function, position) is not { } parameter) return true;

            var expected = TakingDefault(pc, function, position, parameter.ID);
            var fits = arguments.WrittenAt(position) is { } written && _waiting.ContainsKey(written)
                ? CouldFit(pc, written, expected)
                : RuntimeValues.MayShare(GetType(pc, expected), GetType(pc, arguments.Types[position]));
            if (!fits) return false;
        }

        return true;
    }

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
