using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Lists of values, as a function returns them. How many there are may only be known when the program runs, as for
/// <c>1, table.unpack(numbers)</c>.
/// </summary>
public sealed partial class InferTypesPass
{
    /// <summary>
    /// Whether the values of <paramref name="given"/> fit <paramref name="expected"/>, each one its place. Those of a
    /// <c>...</c> at the end fill every place left: how many there are is not known, so they may just as well be enough.
    /// Without one, a place left has to allow <c>nil</c>, which is what a caller gets there.
    /// </summary>
    private bool ValuesFit(PassContext pc, TupleType expected, Type given)
    {
        var (wanted, wantedTail) = SplitValues(expected);
        var (values, tail) = SplitValues(given);
        if (values.Count > wanted.Count && wantedTail == null) return false;
        if (wantedTail != null && tail != null && !IsTypeAssignable(pc, wantedTail.ID, tail.ID)) return false;

        return Enumerable.Range(0, Math.Max(wanted.Count, values.Count)).All(place =>
        {
            var type = place < wanted.Count ? wanted[place] : wantedTail!;
            return place < values.Count || tail != null
                ? IsTypeAssignable(pc, type.ID, (place < values.Count ? values[place] : tail!).ID)
                : TakesNil(pc, type.ID);
        });
    }

    /// <summary>The values <paramref name="type"/> stands for one by one, and the type of those of its <c>...</c>.</summary>
    private static (List<Type> Values, Type? Tail) SplitValues(Type type) => type switch
    {
        VariadicType variadic => ([], variadic.ElementType),
        TupleType { Fields: [.. var first, { Type: VariadicType tail }] } => (first.Select(field => field.Type).ToList(), tail.ElementType),
        TupleType tuple => (tuple.Fields.Select(field => field.Type).ToList(), null),
        _ => ([type], null),
    };
}
