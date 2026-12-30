using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Codegen;

/// <summary>Which calls a branch of a dispatcher is for, by the number of arguments its overload is given.</summary>
internal enum DispatchPart
{
    /// <summary>Every number of arguments the overload can be called with.</summary>
    All,

    /// <summary>No more arguments than the overload has parameters.</summary>
    Fitting,

    /// <summary>More arguments than the overload has parameters, which are dropped as in Lua.</summary>
    Exceeding,
}

/// <summary>
/// The order a dispatcher tests overloads in. An overload with a parameter for every argument comes
/// before those that drop some, of which the one dropping the fewest is taken; among equals
/// <see cref="OverloadOrder"/> decides. One test for each overload is enough unless another
/// overload belongs between the calls that fit and those that exceed it.
/// </summary>
internal static class DispatchOrder
{
    /// <summary>A branch for the overload at the position <paramref name="Overload"/>.</summary>
    public readonly record struct Branch(int Overload, DispatchPart Part);

    /// <summary>The branches for <paramref name="overloads"/>, which are sorted by <see cref="OverloadOrder"/> and given without <c>self</c>.</summary>
    public static List<Branch> Of(IReadOnlyList<DispatchedOverload> overloads)
    {
        var open = Enumerable.Range(0, overloads.Count).Select(index => new Branch(index, DispatchPart.All)).ToList();
        var ordered = new List<Branch>();
        while (open.Count > 0)
        {
            var next = open.FindIndex(branch => !open.Any(other => ComesBefore(overloads, other, branch)));
            if (next >= 0)
            {
                ordered.Add(open[next]);
                open.RemoveAt(next);
                continue;
            }

            var split = open.FindIndex(branch => branch.Part == DispatchPart.All && !overloads[branch.Overload].IsVararg);
            var overload = open[split].Overload;
            open[split] = new Branch(overload, DispatchPart.Fitting);
            if (!overloads.Any(other => other.TakesWhateverExceeds(overloads[overload]))) open.Insert(split + 1, new Branch(overload, DispatchPart.Exceeding));
        }

        return ordered;
    }

    private static bool ComesBefore(IReadOnlyList<DispatchedOverload> overloads, Branch first, Branch second)
    {
        if (first.Overload == second.Overload) return first.Part < second.Part;

        return PartsOf(first).Any(part => PartsOf(second).Any(other =>
            Rank(part).CompareTo(Rank(other)) < 0 && overloads[part.Overload].MayTakeCallsOf(overloads[other.Overload], part.Part, other.Part)));

        (bool, int, int) Rank(Branch branch) => branch.Part == DispatchPart.Exceeding
            ? (true, -overloads[branch.Overload].Parameters.Count, branch.Overload)
            : (false, 0, branch.Overload);

        IEnumerable<Branch> PartsOf(Branch branch) => branch.Part != DispatchPart.All ? [branch]
            : overloads[branch.Overload].IsVararg ? [branch with { Part = DispatchPart.Fitting }]
            : [branch with { Part = DispatchPart.Fitting }, branch with { Part = DispatchPart.Exceeding }];
    }
}

/// <summary>
/// An overload as a dispatcher sees it: the parameters arguments are tested against and how many of them there have to be.
/// One that <paramref name="takesMissing"/> values takes <c>nil</c> for every parameter.
/// </summary>
internal sealed class DispatchedOverload(FunctionType function, bool hasSelf, TypeTable types, bool takesMissing = false)
{
    public IReadOnlyList<Type> Parameters { get; } = function.ParamTypes.Skip(hasSelf ? 1 : 0)
        .Select(type => takesMissing && !RuntimeValues.MayBe(type, "nil") && types.GetByID(types.UnionOf([type, types.PrimNil]), out var optional) ? optional : type).ToList();

    public int Required { get; } = function.MinParamCount - (hasSelf ? 1 : 0);

    public bool TakesMissing => takesMissing;

    public bool IsVararg => function.IsVararg;

    /// <summary>The type of the arguments behind the parameters, or <c>null</c> where the overload takes no such.</summary>
    public Type? VarargType => IsVararg ? function.VarargType ?? types.PrimAny : null;

    public bool IsAsync => function.IsAsync;

    /// <summary>Whether the overload takes a callback behind its parameters, as an async function does.</summary>
    public bool TakesCallback => IsAsync && !IsVararg;

    /// <summary>
    /// The type this overload takes at <paramref name="position"/> in calls that fit
    /// <paramref name="other"/>: any for an argument it drops, and <c>null</c> where it takes no such call.
    /// </summary>
    public Type? TypeInCallsOf(DispatchedOverload other, int position)
    {
        return TypeAt(position) ?? (MayTakeCallsOf(other, DispatchPart.Exceeding, DispatchPart.Fitting) ? types.PrimAny : null);
    }

    /// <summary>The type of the argument this overload is given at <paramref name="position"/>, or <c>null</c> where it has no parameter for one.</summary>
    public Type? TypeAt(int position) =>
        position < Parameters.Count ? Parameters[position] : VarargType;

    /// <summary>Whether <c>nil</c> can be given for the parameter at <paramref name="position"/>, which asks for its default.</summary>
    public bool MayLeaveOut(int position) => function.DefaultParams.Contains(position + (hasSelf ? 1 : 0));

    /// <summary>The type the source gives the parameter at <paramref name="position"/>.</summary>
    public Type DeclaredAt(int position) => function.ParamTypes[position + (hasSelf ? 1 : 0)];

    /// <summary>Whether a <c>nil</c> at <paramref name="position"/> does not keep a call from this overload.</summary>
    public bool TakesNilAt(int position) =>
        TypeAt(position) is not { } type || RuntimeValues.MayBe(type, "nil") || position < Parameters.Count && MayLeaveOut(position);

    /// <summary>Whether some call may be for this overload in the branch <paramref name="own"/> and for <paramref name="other"/> in <paramref name="others"/>.</summary>
    public bool MayShareCallsWith(DispatchedOverload other, DispatchPart own, DispatchPart others) =>
        PartsOf(own).Any(part => other.PartsOf(others).Any(otherPart => MayTakeCallsOf(other, part, otherPart)));

    private DispatchPart[] PartsOf(DispatchPart part) => part != DispatchPart.All ? [part] : IsVararg ? [DispatchPart.Fitting] : [DispatchPart.Fitting, DispatchPart.Exceeding];

    /// <summary>
    /// Whether some call may be for this overload in one of its parts and for <paramref name="other"/>
    /// in one of its own, going by the number of arguments and by the types of those that are certainly there.
    /// </summary>
    public bool MayTakeCallsOf(DispatchedOverload other, DispatchPart own, DispatchPart others)
    {
        var (least, most) = CountsOf(own);
        var (otherLeast, otherMost) = other.CountsOf(others);
        least = Math.Max(least, otherLeast);
        if (least > Math.Min(most, otherMost)) return false;

        for (var position = 0; position < least; position++)
        {
            if (TestedAt(position, own) is not { } tested || other.TestedAt(position, others) is not { } testedByOther) break;
            if (!tested.Any(type => testedByOther.Any(otherType => RuntimeValues.MayShare(type, otherType)))) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether a value missing for a parameter that does not allow it makes a call in <paramref name="own"/> that <paramref name="other"/>
    /// takes in <paramref name="others"/> with a parameter allowing it.
    /// </summary>
    public bool TakesMissingValuesOf(DispatchedOverload other, DispatchPart own, DispatchPart others) =>
        takesMissing && MayTakeCallsOf(other, own, others) && Enumerable.Range(0, Parameters.Count).Any(position => !MayLeaveOut(position)
            && !RuntimeValues.MayBe(DeclaredAt(position), "nil") && other.TakesNilAt(position));

    /// <summary>Whether every call <paramref name="other"/> takes fits this overload as well, so <paramref name="other"/> gets none when it is tried later.</summary>
    public bool TakesEveryCallOf(DispatchedOverload other)
    {
        if (IsAsync != other.IsAsync || IsAsync && (IsVararg != other.IsVararg || Parameters.Count != other.Parameters.Count)) return false;
        if (Required > other.Required || !IsVararg && (other.IsVararg || Parameters.Count < other.Parameters.Count)) return false;

        var fits = other.Parameters.Index().All(parameter => TypeAt(parameter.Index) is { } own
            && RuntimeValues.IsWithin(parameter.Item, own)
            && (!other.MayLeaveOut(parameter.Index) || RuntimeValues.MayBe(own, "nil") || parameter.Index < Parameters.Count && MayLeaveOut(parameter.Index)));
        return fits && Parameters.Skip(other.Parameters.Count).Append(VarargType).OfType<Type>()
            .All(type => RuntimeValues.TakesAnything(type) || other.VarargType is { } further && RuntimeValues.IsWithin(further, type));
    }

    /// <summary>
    /// Whether this overload takes every call with more arguments than <paramref name="other"/> has
    /// parameters for, whatever their types: it has varargs, and asks for nothing the other does not.
    /// </summary>
    public bool TakesWhateverExceeds(DispatchedOverload other)
    {
        if (!IsVararg || Required > other.Parameters.Count + 1) return false;

        return Parameters.Index().All(parameter => RuntimeValues.TakesAnything(parameter.Item)
            || parameter.Index < other.Parameters.Count && parameter.Item.ID == other.Parameters[parameter.Index].ID);
    }

    private (int Least, int Most) CountsOf(DispatchPart part) => part == DispatchPart.Exceeding
        ? (Parameters.Count + 1, int.MaxValue)
        : (Required, IsVararg ? int.MaxValue : Parameters.Count + (TakesCallback ? 1 : 0));

    /// <summary>The types the argument at <paramref name="position"/> is tested for, or <c>null</c> for one the overload does not look at.</summary>
    private Type[]? TestedAt(int position, DispatchPart part)
    {
        if (position < Parameters.Count) return MayLeaveOut(position) ? [Parameters[position], types.PrimNil] : [Parameters[position]];
        return TakesCallback && part == DispatchPart.Fitting && position == Parameters.Count ? [types.PrimFunction] : null;
    }
}
