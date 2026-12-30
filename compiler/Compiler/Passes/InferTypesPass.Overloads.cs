using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// An overload a call takes. It is certain when the call can be bound to it while compiling, and
    /// not when an argument has no type, so only the dispatcher sees at runtime which one fits.
    /// <paramref name="Function"/> stands for all that may fit then, and <paramref name="Declared"/> is the first of them.
    /// </summary>
    private readonly record struct PickedOverload(FunctionType Function, FunctionType Declared, int Index, bool IsCertain);

    /// <summary>
    /// Picks the overload that takes the arguments: the first that does in the order the dispatcher
    /// tries them too, see <see cref="OverloadOrder"/>. Where each of them drops some values the last
    /// argument gives, it is one that drops the fewest. Overloads the side of the file cannot reach,
    /// given by <paramref name="sides"/>, are left out, and so is the callback <c>await</c> passes
    /// where the call <paramref name="isAwaited"/>. <c>null</c> when none fits.
    /// </summary>
    private PickedOverload? PickOverload(PassContext pc, IReadOnlyList<FunctionType> declared, IReadOnlyList<Side> sides, CallArguments arguments, bool isAwaited = false)
    {
        var picked = PickFitting(pc, declared, sides, arguments, isAwaited);
        return picked is { IsCertain: true } certain && MayTakeAnother(pc, certain, arguments, changed => PickFitting(pc, declared, sides, changed, isAwaited))
            ? certain with { IsCertain = false }
            : picked;
    }

    private PickedOverload? PickFitting(PassContext pc, IReadOnlyList<FunctionType> declared, IReadOnlyList<Side> sides, CallArguments arguments, bool isAwaited)
    {
        var overloads = declared.Select(overload => AsCalled(pc, overload, arguments, isAwaited)).ToList();
        var mask = ResolveFileSideMask(pc);
        var reachable = Enumerable.Range(0, overloads.Count).Where(index => index >= sides.Count || sides[index].IsAccessibleFrom(mask)).ToList();
        var taking = TakingEnumMembers(pc, overloads, reachable.FindAll(index => Takes(pc, overloads[index], arguments)), arguments);
        var most = taking.Select(index => overloads[index].ParamTypes.Count).DefaultIfEmpty().Max();
        var takingAll = taking.FindAll(index => TakesAll(overloads[index]));
        var fitting = takingAll.Count > 0 ? takingAll : taking.FindAll(index => overloads[index].ParamTypes.Count == most);
        var takingNil = fitting.FindAll(index => TakesNil(pc, overloads[index], arguments, type => type.Kind == TypeKind.PrimitiveNil));
        if (takingNil.Count > 0) fitting = takingNil;
        var takingTable = fitting.FindAll(index => TakesEveryTable(pc, overloads[index], arguments));
        if (takingTable.Count > 0) fitting = takingTable;
        if (fitting.Count == 0) return null;

        var picked = OverloadOrder.Sort(fitting, index => isAwaited ? overloads[index] : declared[index], _ => arguments.Receivers > 0)[0];
        if (!DependsOnNil() && (taking.TrueForAll(IsReplacedByPicked) || !DependsOnValues(pc, overloads[picked], taking.ConvertAll(index => overloads[index]), arguments)))
            return new PickedOverload(declared[picked], declared[picked], picked, IsCertain: true);

        var possible = reachable.FindAll(index => index == picked || MayRun(pc, overloads[index], arguments));
        return new PickedOverload(StandingForAll(pc, declared[picked], possible.ConvertAll(index => declared[index])), declared[picked], picked, IsCertain: false);

        bool IsReplacedByPicked(int index) => index == picked || OverloadSignature.Key(declared[index], arguments.Receivers > 0) == OverloadSignature.Key(declared[picked], arguments.Receivers > 0);

        bool TakesAll(FunctionType function)
        {
            var further = arguments.Types.Count - function.ParamTypes.Count;
            return function.IsVararg || further <= 0 || further == 1 && function.IsAsync && MayBeCallback(TypeAlone(pc, arguments, arguments.Types.Count - 1));
        }

        bool MayBeCallback(TypID type) => MembersOf(pc, type).Any(member => member.Kind is TypeKind.Function or TypeKind.PrimitiveFunction or TypeKind.PrimitiveAny);

        bool DependsOnNil() => !TakesNil(pc, overloads[picked], arguments, MayBeNil)
            && fitting.Union(TakingOnlyNil(pc, overloads, reachable, arguments)).Any(index => TakesNil(pc, overloads[index], arguments, MayBeNil));

        bool MayBeNil(Type type) => MembersOf(pc, type.ID).Any(member => member.Kind == TypeKind.PrimitiveNil);
    }

    /// <summary>
    /// Whether <paramref name="function"/> is made for <c>nil</c> wherever an argument is as
    /// <paramref name="isNil"/> asks for. Without <c>strict_nil</c> every parameter lets <c>nil</c>
    /// through, but of several overloads the one that names it is meant.
    /// </summary>
    private bool TakesNil(PassContext pc, FunctionType function, CallArguments arguments, Func<Type, bool> isNil)
    {
        for (var position = arguments.Receivers; position < arguments.Types.Count; position++)
        {
            if (!pc.Pkg!.Types.GetByID(TypeAlone(pc, arguments, position), out var argument) || !isNil(argument)) continue;
            if (ParameterAt(function, position) is not { } parameter || function.DefaultParams.Contains(position)) continue;
            if (!TakesNil(pc, parameter)) return false;
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="function"/> has a parameter for <c>table</c> wherever an argument is typed so. Such a
    /// value may go to a list as well, but the overload that names its type is meant.
    /// </summary>
    private bool TakesEveryTable(PassContext pc, FunctionType function, CallArguments arguments) =>
        Enumerable.Range(arguments.Receivers, arguments.Types.Count - arguments.Receivers)
            .All(position => !HoldsAnyTable(pc, TypeAlone(pc, arguments, position)) || ParameterAt(function, position) is { } parameter && HoldsAnyTable(pc, parameter.ID));

    private bool HoldsAnyTable(PassContext pc, TypID type) => MembersOf(pc, type).Any(IsAnyTable);

    private bool TakesNil(PassContext pc, Type parameter) =>
        MembersOf(pc, parameter.ID).Any(member => member.Kind is TypeKind.PrimitiveNil or TypeKind.PrimitiveAny or TypeKind.TypeParameter);

    /// <summary>The type of the argument at <paramref name="position"/>, by itself while it waits for that of its parameter.</summary>
    private TypID TypeAlone(PassContext pc, CallArguments arguments, int position) =>
        arguments.WrittenAt(position) is { } written && _waiting.ContainsKey(written) ? Probe(pc, written) : arguments.Types[position];

    /// <summary>Whether a call with <paramref name="arguments"/> fits <paramref name="function"/>, by their number and their types.</summary>
    private bool Takes(PassContext pc, FunctionType function, CallArguments arguments)
    {
        if (!TakesCount(function, arguments)) return false;

        function = WithDependentParameters(pc, Opened(pc, function), arguments);
        for (var position = arguments.Receivers; position < arguments.Types.Count; position++)
        {
            if (ParameterAt(function, position) is not { } parameter) continue;

            var expected = TakingDefault(pc, function, position, parameter.ID);
            var fits = arguments.WrittenAt(position) is { } written && _waiting.ContainsKey(written)
                ? CouldFit(pc, written, expected)
                : Fits(pc, expected, arguments.Types[position], arguments.WrittenAt(position));
            if (!fits) return false;
        }

        return true;
    }

    /// <summary>
    /// Picks among the overloads of a function called by its name at <paramref name="span"/>, given by
    /// their symbols, and reports arguments none of them takes.
    /// </summary>
    private (SymID Symbol, PickedOverload Overload)? ResolveOverload(PassContext pc, TextSpan span, List<SymID> symbols, CallArguments arguments, bool isAwaited)
    {
        var functions = OverloadsOf(pc, symbols);
        var sides = functions.Select(entry => pc.Pkg!.Syms.GetByID(entry.Symbol, out var overload) ? overload.Side : Side.All).ToList();
        var name = pc.Pkg!.Syms.GetByID(symbols[0], out var first) ? first.Name : "function";
        if (PickOnSide(pc, () => name, span, functions.Select(entry => entry.Function).ToList(), sides, arguments, isAwaited) is { } picked)
            return (functions[picked.Index].Symbol, picked);

        ReportNoMatchingOverload(pc, name, functions.ConvertAll(entry => entry.Function), arguments, skipSelf: false);
        return null;
    }

    /// <summary>
    /// The type of the name of several functions where it is no call: a value taking the arguments of
    /// any of them. <c>null</c> when <paramref name="functions"/> is a single one.
    /// </summary>
    private static TypID? ValueOfOverloads(PassContext pc, IEnumerable<FunctionType> functions)
    {
        var overloads = functions.DistinctBy(function => function.ID).ToList();
        return overloads.Count > 1 ? pc.Pkg!.Types.DeclareType(FunctionType.Overloaded(overloads)).ID : null;
    }

    private static List<(SymID Symbol, FunctionType Function)> OverloadsOf(PassContext pc, List<SymID> symbols)
    {
        return symbols
            .Select(symbol => (Symbol: symbol, Function: pc.Pkg!.Syms.GetByID(symbol, out var overload) && pc.Types.GetByID(overload.Type, out var type) ? type as FunctionType : null))
            .Where(entry => entry.Function != null)
            .Select(entry => (entry.Symbol, entry.Function!))
            .ToList();
    }

    /// <summary>
    /// Reports a call no overload of <paramref name="name"/> takes, listing the parameter types of
    /// every overload, without the <c>self</c> of a method.
    /// </summary>
    private void ReportNoMatchingOverload(PassContext pc, string name, IReadOnlyList<FunctionType> overloads, CallArguments arguments, bool skipSelf)
    {
        AdoptEnumMembers(pc, overloads, arguments);
        pc.Diag.Report(arguments.Span, DiagnosticCode.ErrNoMatchingOverload, name, ArgumentTypes(pc, arguments), Signatures(pc, overloads, skipSelf));
    }

    private string Signatures(PassContext pc, IEnumerable<FunctionType> overloads, bool skipSelf) =>
        string.Join(", ", overloads.Select(overload => $"({ParameterList(pc, overload, skipSelf)})").Distinct());

    /// <summary>The types of the arguments of a call as a message lists them.</summary>
    private string ArgumentTypes(PassContext pc, CallArguments arguments)
    {
        var types = Enumerable.Range(arguments.Receivers, arguments.Types.Count - arguments.Receivers)
            .Select(position => TypeName(pc, WithoutLiterals(pc, TypeAlone(pc, arguments, position))));
        return string.Join(", ", arguments.Rest != null ? types.Append("...") : types);
    }
}
