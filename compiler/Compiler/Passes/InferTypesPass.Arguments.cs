using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The values a call passes: the receiver of a method call, then one for each argument written.
    /// A call or <c>...</c> written last passes every value it gives, as in Lua, so there may be more
    /// values than arguments, and further ones whose number is not known.
    /// </summary>
    private sealed class CallArguments(TextSpan span, IReadOnlyList<Expr> written, List<TypID> types, TypID? rest = null, int receivers = 0)
    {
        /// <summary>The whole call, for what concerns no single argument.</summary>
        public TextSpan Span { get; } = span;

        /// <summary>The arguments as they are written, without the receiver.</summary>
        public IReadOnlyList<Expr> Written { get; } = written;

        /// <summary>The type of every value known to be passed, the receiver first where there is one.</summary>
        public List<TypID> Types { get; } = types;

        /// <summary>The type of the values that may follow those in <see cref="Types"/>; <c>null</c> when there are none.</summary>
        public TypID? Rest { get; } = rest;

        /// <summary>How many values come before the written arguments: 1 for a call passing its receiver.</summary>
        public int Receivers { get; } = receivers;

        /// <summary>The argument that gives the value at <paramref name="position"/>, or <c>null</c> for a receiver.</summary>
        public Expr? WrittenAt(int position) =>
            position < Receivers || Written.Count == 0 ? null : Written[Math.Min(position - Receivers, Written.Count - 1)];

        /// <summary>The same arguments passed after <paramref name="receiver"/>.</summary>
        public CallArguments WithReceiver(TypID receiver) => new(Span, Written, [receiver, .. Types], Rest, Receivers + 1);

        /// <summary>The same arguments followed by values that are not written, such as the callback an <c>await</c> passes.</summary>
        public CallArguments FollowedBy(IEnumerable<TypID> values) => new(Span, Written, [.. Types, .. values], Rest, Receivers);
    }

    /// <summary>
    /// The arguments written for a call. One whose type depends on the parameter it is given to is
    /// not typed yet, see <see cref="WaitsForContext"/>: <see cref="AdoptArguments"/> does it once
    /// the function is known.
    /// </summary>
    private CallArguments SynthesizeArguments(PassContext pc, TextSpan span, IReadOnlyList<Expr> written)
    {
        var types = new List<TypID>(written.Count);
        TypID? rest = null;
        for (var i = 0; i < written.Count; i++)
        {
            if (TakesTypeFromContext(written[i]) || MayChooseTested(written[i]))
            {
                _waiting[written[i]] = _narrowed;
                types.Add(LiteralOr(pc, written[i], pc.Types.PrimAny.ID));
                continue;
            }

            var type = SynthesizeExpr(pc, written[i]);
            if (i < written.Count - 1)
            {
                types.Add(FirstValue(pc, type));
                continue;
            }

            var (values, further) = ValuesOf(pc, written[i], type);
            types.AddRange(values);
            rest = further;
        }

        return new CallArguments(span, written, types, rest);
    }

    /// <summary>
    /// The values <paramref name="value"/> gives as the last of a list: those a call returns, the
    /// first ones by their types and the type of any that may follow. Every other expression gives one.
    /// </summary>
    private (List<TypID> Values, TypID? Further) ValuesOf(PassContext pc, Expr value, TypID type)
    {
        if (!IsMultiReturnExpr(value)) return ([FirstValue(pc, type)], null);
        if (type == pc.Types.PrimAny.ID && value is VarargExpr) return ([], type);
        if (!pc.Pkg!.Types.GetByID(type, out var returned)) return ([type], null);

        return returned switch
        {
            TupleType { Fields: [.. var first, { Type: VariadicType tail }] } => (first.Select(field => field.Type.ID).ToList(), tail.ElementType.ID),
            TupleType tuple => (tuple.Fields.Select(field => field.Type.ID).ToList(), null),
            VariadicType variadic => ([], variadic.ElementType.ID),
            { Kind: TypeKind.PrimitiveAny } => ([type], type),
            _ => ([type], null),
        };
    }

    /// <summary>The type of the parameter of <paramref name="function"/> taking the argument at <paramref name="position"/>.</summary>
    private static Type? ParameterAt(FunctionType function, int position) =>
        position < function.ParamTypes.Count ? function.ParamTypes[position] : function.IsVararg ? function.VarargType : null;

    /// <summary>
    /// Types the arguments that wait for the parameter of <paramref name="function"/> they are given
    /// to. Function literals without parameter types come last, so <c>map(items, function(item) ... end)</c>
    /// sees the element type of <c>items</c>.
    /// </summary>
    private void AdoptArguments(PassContext pc, FunctionType function, CallArguments arguments)
    {
        foreach (var index in Enumerable.Range(0, arguments.Written.Count).OrderBy(index => HoldsUntypedFunction(arguments.Written[index])))
        {
            var value = arguments.Written[index];
            if (!_waiting.ContainsKey(value)) continue;

            var position = index + arguments.Receivers;
            var parameter = ParameterAt(function, position);
            if (parameter != null && ContainsTypeParameter(parameter)) parameter = Specialize(pc, parameter, function, arguments);
            arguments.Types[position] = SynthesizeFor(pc, value, parameter?.ID ?? TypID.Invalid);
        }
    }

    /// <summary>
    /// <paramref name="parameter"/> with the type parameters of <paramref name="function"/> filled in
    /// from the arguments that are typed already.
    /// </summary>
    private Type Specialize(PassContext pc, Type parameter, FunctionType function, CallArguments arguments)
    {
        var bindings = BindingsOf(pc, function, arguments, position => arguments.WrittenAt(position) is not { } written || !_waiting.ContainsKey(written));
        return bindings.Count == 0 ? parameter : pc.Pkg!.Types.Substitute(parameter, bindings);
    }

    private void Bind(PassContext pc, Type parameter, Type argument, Dictionary<TypID, Type> bindings) => Bind(pc, parameter, argument, bindings, bindings);

    /// <summary>What the type parameters of <paramref name="function"/> stand for, told by the arguments at the positions that count.</summary>
    private Dictionary<TypID, Type> BindingsOf(PassContext pc, FunctionType function, CallArguments arguments, Func<int, bool>? counts = null)
    {
        var bindings = new Dictionary<TypID, Type>();
        var taken = new Dictionary<TypID, Type>();
        for (var position = 0; position < arguments.Types.Count; position++)
        {
            if (counts?.Invoke(position) == false) continue;
            if (ParameterAt(function, position) is { } parameter && pc.Pkg!.Types.GetByID(arguments.Types[position], out var argument))
                Bind(pc, parameter, argument, bindings, taken);
        }

        if (arguments.Rest is { } rest && counts?.Invoke(arguments.Types.Count - 1) != false)
        {
            foreach (var parameter in function.ParamTypes.Skip(arguments.Types.Count)) Bind(pc, parameter, GetType(pc, rest), bindings, taken);
        }

        foreach (var (typeParameter, type) in taken) bindings.TryAdd(typeParameter, type);

        for (var position = 0; position < arguments.Types.Count; position++)
        {
            if (arguments.WrittenAt(position) is { } written && _waiting.ContainsKey(written)) continue;
            if (ParameterAt(function, position) is UtilityType utility)
                BindThroughUtility(pc, utility, GetType(pc, arguments.Types[position]), bindings);
        }

        if (bindings.Count > 0) BindThroughBounds(pc, function, bindings);
        return bindings;
    }

    /// <summary>
    /// Fills in what only an argument for <c>Partial&lt;T&gt;</c>, <c>Required&lt;T&gt;</c> or <c>Pick&lt;T, K&gt;</c> can
    /// tell: <c>T</c> is what has those fields then, and <c>K</c> their names.
    /// </summary>
    private void BindThroughUtility(PassContext pc, UtilityType utility, Type argument, Dictionary<TypID, Type> bindings)
    {
        if (Type.PublicFieldNamesOf(argument) is not { Count: > 0 } names) return;

        if (utility.Utility is UtilityKind.Partial or UtilityKind.Required && utility.Target is TypeParameterType target)
            bindings.TryAdd(target.ID, argument);
        if (utility.Utility is not UtilityKind.Pick || utility.Keys is not TypeParameterType keys) return;

        var known = Type.PublicFieldNamesOf(pc.Pkg!.Types.Substitute(utility.Target, bindings))?.Intersect(names).ToList();
        if (known is { Count: > 0 }) bindings.TryAdd(keys.ID, GetType(pc, JoinTypes(pc, known.Select(name => pc.Types.LiteralOf(LiteralValue.Of(name))))));
    }

    /// <summary>
    /// The return type of a call with the function's type parameters filled in from the arguments:
    /// <c>first(items, "x")</c> with <c>first&lt;T&gt;(items: { [string]: T }, key: string): T?</c>
    /// and items a map of <c>Item</c> returns an <c>Item?</c>. A type parameter no argument tells is <c>any</c>.
    /// </summary>
    private TypID SpecializedReturn(PassContext pc, FunctionType function, CallArguments arguments) => SpecializedResult(pc, function, function.ReturnType, arguments);

    /// <summary>What a call of <paramref name="function"/> with <paramref name="arguments"/> gives for <paramref name="result"/>, see <see cref="SpecializedReturn"/>.</summary>
    private TypID SpecializedResult(PassContext pc, FunctionType function, Type result, CallArguments arguments)
    {
        var returned = Specialized(pc, function, result, arguments);
        if (!ContainsTypeParameter(GetType(pc, returned))) return returned;

        var untold = function.TypeParams.Where(typeParameter => !IsFixed(typeParameter)).ToDictionary(typeParameter => typeParameter.ID, Type (_) => pc.Types.PrimAny);
        return untold.Count == 0 ? returned : pc.Types.Substitute(GetType(pc, returned), untold).ID;
    }

    /// <summary><paramref name="type"/>, a part of the signature of <paramref name="function"/>, as a call with <paramref name="arguments"/> has it.</summary>
    private TypID Specialized(PassContext pc, FunctionType function, Type type, CallArguments arguments)
    {
        if (!ContainsTypeParameter(type)) return type.ID;

        var bindings = BindingsOf(pc, function, arguments);
        return bindings.Count == 0 ? type.ID : pc.Pkg!.Types.Substitute(type, bindings).ID;
    }

    /// <summary>Reports the arguments <paramref name="function"/> does not take: too few, too many, or of another type than its parameters.</summary>
    private void CheckArguments(PassContext pc, FunctionType function, CallArguments arguments)
    {
        function = WithDependentParameters(pc, function, arguments);
        if (!ReportArgumentCount(pc, function, arguments)) return;

        var violated = new HashSet<TypID>();
        var fitting = Enumerable.Range(0, arguments.Types.Count).Count(position => FitsParameter(pc, function, arguments, position, violated));
        if (fitting == arguments.Types.Count) CheckBounds(pc, function, arguments);
        CheckFurtherArguments(pc, function, arguments);
    }

    /// <summary>
    /// Whether the argument at <paramref name="position"/> fits its parameter, reporting one that does
    /// not, but only the first that violates the bound of a type parameter, which joins <paramref name="violated"/>.
    /// </summary>
    private bool FitsParameter(PassContext pc, FunctionType function, CallArguments arguments, int position, HashSet<TypID> violated)
    {
        if (ParameterAt(function, position) is not { } type) return true;

        var parameter = TakingDefault(pc, function, position, type.ID);
        var argument = arguments.Types[position];
        var written = arguments.WrittenAt(position);
        if (Fits(pc, parameter, argument, written))
        {
            if (CallbackExpected(pc, function, arguments, position) is not { } callback || IsTypeAssignable(pc, callback, argument)) return true;
            parameter = callback;
        }

        if (ReportsBoundViolation(pc, function, arguments, position, violated)) return false;

        var name = position < function.ParamNames.Count ? function.ParamNames[position] : "...";
        CheckValue(pc, written, written?.Span ?? arguments.Span, ExpectedForMessage(pc, parameter), argument,
            name == ResultCallback ? "a call of an async function without 'await' takes a function for its result after its arguments"
            : name == $"arg{position}" ? null
            : $"it is given to the parameter '{name}'");
        return false;
    }

    /// <summary>
    /// The type of the function the parameter at <paramref name="position"/> takes, with the type
    /// parameters it is called with filled in: <c>(number) -> nil</c> for the <c>(T) -> nil</c> of
    /// <c>apply(1, callback)</c>. <c>null</c> for a parameter that takes something else.
    /// </summary>
    private TypID? CallbackExpected(PassContext pc, FunctionType function, CallArguments arguments, int position)
    {
        if (ParameterAt(function, position) is not { } type || GetType(pc, StripNil(pc, type.ID)) is not FunctionType callback || !callback.ParamTypes.Any(ContainsTypeParameter)) return null;

        var bindings = BindingsOf(pc, function, arguments);
        return bindings.Count == 0 ? null : TakingDefault(pc, function, position, pc.Pkg!.Types.Substitute(type, bindings).ID);
    }

    /// <summary>
    /// Checks the values that may follow the known ones of a last argument giving several, such as
    /// <c>table.unpack(numbers)</c>, against the parameters left for them. How many there are is not
    /// known: they may just as well be enough, and need not reach a parameter that can be left out,
    /// such as the base in <c>tonumber(text:match("%d+"))</c>.
    /// </summary>
    private void CheckFurtherArguments(PassContext pc, FunctionType function, CallArguments arguments)
    {
        if (arguments.Rest is not { } rest || arguments.Written.Count == 0) return;

        var known = arguments.Types.Count;
        var parameters = function.ParamTypes.Where((_, position) => position == known || position > known && position < function.MinParamCount).Append(function.VarargType).OfType<Type>();
        var given = StripNil(pc, rest);
        if (parameters.FirstOrDefault(parameter => !IsTypeAssignable(pc, parameter.ID, given)) is { } mismatch)
            CheckValue(pc, arguments.Written[^1], arguments.Written[^1].Span, ExpectedForMessage(pc, mismatch.ID), given);
    }

    /// <summary>The type a parameter takes from a caller: <c>nil</c> as well where it has a default value, which <c>nil</c> asks for.</summary>
    private TypID TakingDefault(PassContext pc, FunctionType function, int position, TypID parameter) =>
        function.DefaultParams.Contains(position) ? MakeNullable(pc, parameter) : parameter;

    /// <summary>Whether <paramref name="function"/> takes the number of arguments given, reporting it otherwise.</summary>
    private static bool ReportArgumentCount(PassContext pc, FunctionType function, CallArguments arguments)
    {
        if (TakesCount(function, arguments)) return true;

        var least = function.MinParamCount - arguments.Receivers;
        var most = function.ParamTypes.Count - arguments.Receivers;
        var given = arguments.Types.Count - arguments.Receivers;
        var expected = function.IsVararg ? $"at least {least}" : least == most ? least.ToString() : $"{least} to {most}";
        if (given < least)
        {
            pc.Diag.Report(arguments.Span, DiagnosticCode.ErrFuncParamMismatch, expected, given);
            return false;
        }

        var help = most == 0 ? "remove the arguments" : given - most == 1 ? "remove the last argument" : $"remove the last {given - most} arguments";
        pc.Diag.ReportWithHelp(arguments.Written[most].Span, DiagnosticCode.ErrFuncParamMismatch, help, null, expected, given);
        return false;
    }

    /// <summary>
    /// Whether <paramref name="function"/> takes the number of arguments given. Values a last call
    /// gives beyond its parameters are dropped as in Lua. An argument written beyond them is an
    /// error, unless the last parameter has no type: such a function is plain Lua.
    /// </summary>
    private static bool TakesCount(FunctionType function, CallArguments arguments)
    {
        var given = arguments.Types.Count;
        if (given < function.MinParamCount && arguments.Rest == null) return false;
        if (function.IsVararg) return true;

        var written = arguments.Written.Count == 0 ? given : arguments.Receivers + arguments.Written.Count;
        return Math.Min(given, written) <= function.ParamTypes.Count || !function.IsAsync && function.ParamTypes is [.., { Kind: TypeKind.PrimitiveAny }];
    }
}
