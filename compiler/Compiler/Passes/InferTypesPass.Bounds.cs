using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>The open type parameters whose bounds are being checked, each with the type it stands for.</summary>
    private readonly HashSet<(TypID Parameter, TypID Argument)> _checkedBounds = [];

    /// <summary>The types every type <paramref name="typeParam"/> stands for fits: what it extends, then what it implements.</summary>
    private static List<TypID> BoundsOf(TypeParameterType typeParam) =>
        typeParam.ExtendsBound is { } extended ? [extended, .. typeParam.ImplementsBounds] : typeParam.ImplementsBounds;

    /// <summary>
    /// Whether <paramref name="argument"/> can stand for an open type parameter, by itself or as the
    /// type its bound tells. Bounds that name each other can ask the same question again while it is
    /// being answered. It adds nothing then.
    /// </summary>
    private bool FitsBounds(PassContext pc, TypeParameterType typeParameter, TypID argument)
    {
        if (!_checkedBounds.Add((typeParameter.ID, argument))) return true;

        try
        {
            return ViolatedBound(pc, typeParameter, argument, []) == null || FittingBase(pc, typeParameter, GetType(pc, argument)) != null;
        }
        finally
        {
            _checkedBounds.Remove((typeParameter.ID, argument));
        }
    }

    /// <summary>
    /// The first bound of <paramref name="typeParameter"/> the type <paramref name="argument"/> does not
    /// fit, or <c>null</c> if it may stand for it. A bound may name the parameter itself: with
    /// <c>T extends Comparable&lt;T&gt;</c>, a <c>Version</c> has to be a <c>Comparable&lt;Version&gt;</c>.
    /// Other type parameters in it are replaced by what they stand for according to
    /// <paramref name="bindings"/>, and take anything where that is not known.
    /// </summary>
    private TypID? ViolatedBound(PassContext pc, TypeParameterType typeParameter, TypID argument, Dictionary<TypID, Type> bindings)
    {
        var checkedType = GetType(pc, argument);
        foreach (var bound in BoundsOf(typeParameter))
        {
            var expected = GetType(pc, bound);
            if (ContainsTypeParameter(expected))
                expected = pc.Types.Substitute(expected, new Dictionary<TypID, Type>(bindings) { [typeParameter.ID] = checkedType });
            if (!IsTypeAssignable(pc, expected.ID, checkedType.ID)) return Evaluate(pc, expected).ID;
        }

        return null;
    }

    /// <summary>
    /// The first bound a type argument written for <paramref name="typeParameter"/> violates, given what is
    /// written for the type parameters next to it. One extending a type that fits is as good as that type.
    /// </summary>
    internal TypID? ViolatedByWritten(PassContext pc, TypeParameterType typeParameter, TypID argument, Dictionary<TypID, Type> written) =>
        ViolatedBound(pc, typeParameter, argument, written) is { } violated && FittingBase(pc, typeParameter, GetType(pc, argument)) == null ? violated : null;

    /// <summary>
    /// The type <paramref name="typeParameter"/> stands for where <paramref name="argument"/> does not fit
    /// its bound itself but extends a type that does: with <c>T implements Comparable&lt;T&gt;</c> a class
    /// extending <c>Version</c> is a <c>Version</c>. <c>null</c> when there is none.
    /// </summary>
    private Type? FittingBase(PassContext pc, TypeParameterType typeParameter, Type argument)
    {
        var opened = pc.Types.CopiesOf([typeParameter], ".bound");
        foreach (var bound in BoundsOf(typeParameter).Select(bound => GetType(pc, bound)).Where(ContainsTypeParameter))
        {
            var told = new Dictionary<TypID, Type>();
            Bind(pc, pc.Types.Substitute(bound, opened), argument, told);
            if (told.TryGetValue(opened[typeParameter.ID].ID, out var candidate) && candidate.ID != argument.ID
                && IsTypeAssignable(pc, candidate.ID, argument.ID) && ViolatedBound(pc, typeParameter, candidate.ID, told) == null)
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// Completes what the arguments of a call tell about its type parameters with what the bounds of
    /// these tell: the <c>T</c> of <c>&lt;T, C extends Container&lt;T&gt;&gt;</c> from what <c>C</c> stands for.
    /// </summary>
    private void BindThroughBounds(PassContext pc, FunctionType function, Dictionary<TypID, Type> bindings)
    {
        foreach (var typeParameter in OpenTypeParametersOf(function))
        {
            if (!bindings.TryGetValue(typeParameter.ID, out var argument)) continue;
            if (!BoundsOf(typeParameter).Exists(bound => ContainsTypeParameter(GetType(pc, bound)))) continue;

            if (ViolatedBound(pc, typeParameter, argument.ID, bindings) != null && FittingBase(pc, typeParameter, argument) is { } fitting)
                bindings[typeParameter.ID] = argument = fitting;

            var told = new Dictionary<TypID, Type>();
            foreach (var bound in BoundsOf(typeParameter)) Bind(pc, GetType(pc, bound), argument, told);
            foreach (var (other, type) in told) bindings.TryAdd(other, type);
        }
    }

    private List<TypeParameterType> OpenTypeParametersOf(FunctionType function) => function.ParamTypes.Append(function.VarargType).OfType<Type>()
        .Where(ContainsTypeParameter).SelectMany(TypeParametersIn).DistinctBy(typeParameter => typeParameter.ID).Where(typeParameter => !IsFixed(typeParameter)).ToList();

    /// <summary>What the argument at <paramref name="position"/> alone tells about <paramref name="typeParameter"/>.</summary>
    private Type? ToldBy(PassContext pc, FunctionType function, CallArguments arguments, int position, TypeParameterType typeParameter)
    {
        if (ParameterAt(function, position) is not { } parameter || !ContainsTypeParameter(parameter)) return null;

        var told = new Dictionary<TypID, Type>();
        Bind(pc, parameter, GetType(pc, arguments.Types[position]), told);
        return told.GetValueOrDefault(typeParameter.ID);
    }

    /// <summary>
    /// Reports the argument at <paramref name="position"/>, which its parameter does not take, when the
    /// reason is a type parameter that would stand for a type violating its bound. Those that do already
    /// are in <paramref name="reported"/>.
    /// </summary>
    private bool ReportsBoundViolation(PassContext pc, FunctionType function, CallArguments arguments, int position, HashSet<TypID> reported)
    {
        if (ParameterAt(function, position) is not { } parameter || !ContainsTypeParameter(parameter)) return false;

        var bindings = BindingsOf(pc, function, arguments);
        foreach (var typeParameter in TypeParametersIn(parameter).Where(typeParameter => !IsFixed(typeParameter)))
        {
            if (ToldBy(pc, function, arguments, position, typeParameter) is not { } type) continue;
            if (ViolatedBound(pc, typeParameter, type.ID, bindings) is not { } violated) continue;

            if (reported.Add(typeParameter.ID)) ReportBoundViolation(pc, arguments, position, typeParameter, type, violated);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Checks what the type parameters of <paramref name="function"/> stand for once every argument fits
    /// its own parameter: a bound may name another type parameter, which other arguments tell.
    /// </summary>
    private void CheckBounds(PassContext pc, FunctionType function, CallArguments arguments)
    {
        var bounded = OpenTypeParametersOf(function).Where(typeParameter => BoundsOf(typeParameter).Exists(bound => ContainsTypeParameter(GetType(pc, bound)))).ToList();
        if (bounded.Count == 0) return;

        var bindings = BindingsOf(pc, function, arguments);
        foreach (var typeParameter in bounded)
        {
            if (!bindings.TryGetValue(typeParameter.ID, out var bound) || ViolatedBound(pc, typeParameter, bound.ID, bindings) is not { } violated) continue;

            var telling = Enumerable.Range(0, arguments.Types.Count).Where(position => ToldBy(pc, function, arguments, position, typeParameter) != null).ToList();
            if (telling.Count == 0) continue;

            var violating = telling.Where(position => ViolatedBound(pc, typeParameter, ToldBy(pc, function, arguments, position, typeParameter)!.ID, bindings) != null);
            var reported = violating.FirstOrDefault(telling[0]);
            ReportBoundViolation(pc, arguments, reported, typeParameter, ToldBy(pc, function, arguments, reported, typeParameter)!, violated);
            return;
        }
    }

    /// <summary>
    /// Reports an argument that makes <paramref name="typeParameter"/> stand for <paramref name="type"/>. A
    /// bound listing the names or literals it takes is reported as the type expected.
    /// </summary>
    private void ReportBoundViolation(PassContext pc, CallArguments arguments, int position, TypeParameterType typeParameter, Type type, TypID violated)
    {
        var written = arguments.WrittenAt(position);
        var span = written?.Span ?? arguments.Span;
        if (WantsLiteral(pc, violated)) CheckValue(pc, written, span, violated, type.ID);
        else pc.Diag.Report(span, DiagnosticCode.ErrTypeParamBoundViolation, TypeName(pc, WithoutLiterals(pc, type.ID)), TypeName(pc, violated), typeParameter.Name);
    }
}
