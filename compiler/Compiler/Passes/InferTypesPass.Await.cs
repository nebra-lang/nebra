using Nebra.Compiler.Codegen;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>A call that was checked: the function it turned out to run, the overload picked where there are several, and what it passes.</summary>
    private sealed record CheckedCall(FunctionType Function, CallArguments Arguments)
    {
        /// <summary>The function as it is declared, where <see cref="Function"/> stands for several.</summary>
        public FunctionType Declared { get; init; } = Function;

        /// <summary>The calls it may be instead, one for each further type of a union the function or its object is of.</summary>
        public IReadOnlyList<CheckedCall> Others { get; init; } = [];

        public IEnumerable<CheckedCall> All => Others.Prepend(this);
    }

    /// <summary>The call written as a statement of its own, whose values nobody uses.</summary>
    private Expr? _discardedCall;

    private FunctionType? CallbackOf(PassContext pc, FunctionType function) =>
        !function.IsAsync && function.ParamTypes.Count > 0 && pc.Types.GetByID(StripNil(pc, function.ParamTypes[^1].ID), out var last)
            ? last as FunctionType
            : null;

    /// <summary>
    /// <paramref name="function"/> as it is called through <c>await</c>, which passes the callback
    /// behind the last argument: no other callback, and no values for varargs behind it.
    /// </summary>
    private FunctionType WithoutCallback(PassContext pc, FunctionType function)
    {
        if (!function.IsAsync && CallbackOf(pc, function) == null) return function;

        var count = function.ParamTypes.Count - (function.IsAsync ? 0 : 1);
        return new FunctionType(function.ParamTypes.Take(count), function.ParamNames.Take(count).ToList(), function.ReturnType,
            function.IsAsync && function.IsVararg, function.VarargType, function.DefaultParams.Where(index => index < count).ToList())
        {
            Predicate = function.Predicate,
            TypeParams = function.TypeParams,
        };
    }

    /// <summary>The name of the parameter <see cref="WithResultCallback"/> adds, which no declaration can write.</summary>
    private const string ResultCallback = "(result)";

    /// <summary>
    /// <paramref name="function"/> as a call takes it: without the callback an <c>await</c> passes,
    /// and with one for the result where an async function is only started.
    /// </summary>
    private FunctionType AsCalled(PassContext pc, FunctionType function, CallArguments arguments, bool isAwaited) =>
        isAwaited ? WithoutCallback(pc, function) : WithResultCallback(pc, function, arguments);

    /// <summary>
    /// An async <paramref name="function"/> with the function it calls with its result as one more
    /// parameter, where an argument is written for it. One taking <c>...</c> has no place for it.
    /// </summary>
    private FunctionType WithResultCallback(PassContext pc, FunctionType function, CallArguments arguments)
    {
        if (!function.IsAsync || function.IsVararg || arguments.Receivers + arguments.Written.Count <= function.ParamTypes.Count) return function;

        var results = function.ReturnType switch
        {
            TupleType { Fields: [.. var first, { Type: VariadicType tail }] } => pc.Types.FuncOf(first.Select(field => field.Type), pc.Types.PrimNil, true, tail.ElementType),
            TupleType tuple => pc.Types.FuncOf(tuple.Fields.Select(field => field.Type), pc.Types.PrimNil),
            VariadicType variadic => pc.Types.FuncOf(new List<Type>(), pc.Types.PrimNil, true, variadic.ElementType),
            { Kind: TypeKind.PrimitiveNil } => pc.Types.FuncOf(new List<Type>(), pc.Types.PrimNil),
            var single => pc.Types.FuncOf([single], pc.Types.PrimNil),
        };
        return new FunctionType(function.ParamTypes.Append(GetType(pc, MakeNullable(pc, results))), function.ParamNames.Append(ResultCallback).ToList(),
            function.ReturnType, false, null, function.DefaultParams, true);
    }

    /// <summary>
    /// The type of a call that is not awaited. That of an async function gives no value: its
    /// result reaches only an <c>await</c>, or the callback the call was given.
    /// </summary>
    private TypID InferCall(PassContext pc, Expr call)
    {
        var isDiscarded = ReferenceEquals(call, _discardedCall);
        var result = InferCall(pc, call, isAwaited: false, out var called);
        var started = called?.All.Where(one => one.Function.IsAsync).ToList() ?? [];
        if (started.Count == 0) return result;

        SetCallbackPosition(call, started.Min(one => one.Function.IsVararg ? -1 : one.Function.ParamTypes.Count - one.Arguments.Receivers));
        if (isDiscarded) return pc.Types.PrimNil.ID;
        if (started.TrueForAll(one => one.Function.ReturnType.Kind is TypeKind.PrimitiveNil or TypeKind.PrimitiveAny)) return started.Count == called!.All.Count() ? pc.Types.PrimNil.ID : result;

        pc.Diag.Report(call.Span, DiagnosticCode.ErrMissingAwait, DescribeCallee(call));
        return pc.Types.PrimAny.ID;
    }

    private static void SetCallbackPosition(Expr call, int position)
    {
        if (call is MethodCallExpr method) method.CallbackPosition = position;
        else ((FunctionCallExpr)call).CallbackPosition = position;
    }

    /// <summary>Notes on the name <paramref name="call"/> calls which function runs, so that tooling shows the overload that was picked.</summary>
    private static void RecordCalled(Expr call, FunctionType? function)
    {
        switch (call is FunctionCallExpr named ? Unparen(named.Callee) : call)
        {
            case NameExpr name:
                name.Called = function;
                break;
            case DotAccessExpr access:
                access.Called = function;
                break;
            case MethodCallExpr method when method == call:
                method.Called = function;
                break;
        }
    }

    private TypID InferCall(PassContext pc, Expr call, bool isAwaited, out CheckedCall? called)
    {
        var result = call is MethodCallExpr method
            ? InferMethodCall(pc, method, isAwaited, out called)
            : InferFunctionCall(pc, (FunctionCallExpr)call, isAwaited, out called);
        RecordCalled(call, called?.Declared);
        return result;
    }

    private TypID InferAwaitExpr(PassContext pc, AwaitExpr awaitExpr)
    {
        var inner = Unparen(awaitExpr.Expression);
        if (inner is not (FunctionCallExpr or MethodCallExpr))
        {
            SynthesizeExpr(pc, awaitExpr.Expression);
            pc.Diag.Report(awaitExpr.Span, DiagnosticCode.ErrAwaitNonCallable);
            return pc.Types.PrimAny.ID;
        }

        ReportMisplacedAwait(pc, awaitExpr);
        var reported = pc.Diag.Diagnostics.Count;
        var result = inner.Type = InferCall(pc, inner, isAwaited: true, out var called);
        if (called == null)
        {
            if (result != pc.Types.PrimAny.ID && pc.Diag.Diagnostics.Count == reported)
                pc.Diag.Report(awaitExpr.Span, DiagnosticCode.ErrAwaitNonAsync, DescribeCallee(inner));
            return pc.Types.PrimAny.ID;
        }

        if (called.All.Any(call => !call.Function.IsAsync && CallbackOf(pc, call.Function) == null))
        {
            pc.Diag.Report(awaitExpr.Span, DiagnosticCode.ErrAwaitNonAsync, DescribeCallee(inner));
            return pc.Types.PrimAny.ID;
        }

        var places = called.All.Select(CallbackPlace).Distinct().ToList();
        if (places.Count > 1)
        {
            pc.Diag.Report(awaitExpr.Span, DiagnosticCode.ErrAwaitDifferentFunctions, DescribeCallee(inner));
            return pc.Types.PrimAny.ID;
        }

        (awaitExpr.CallbackPosition, awaitExpr.CalleeHasVarargs) = places[0];
        if (called.All.All(call => call.Function.IsAsync)) return result;

        var received = JoinResults(pc, called.All.Select(call => AwaitedValues(pc, call)).ToList());
        return inner is FunctionCallExpr { IsOptional: true } ? NullableResults(pc, received) : received;
    }

    /// <summary>How many arguments <paramref name="call"/> passes before its callback, and whether varargs may add to them.</summary>
    private static (int Position, bool HasVarargs) CallbackPlace(CheckedCall call)
    {
        var parameters = call.Function.ParamTypes.Count - call.Arguments.Receivers;
        return call.Function.IsAsync ? (parameters, call.Function.IsVararg) : (parameters - 1, false);
    }

    /// <summary>What awaiting <paramref name="call"/> gives: the result of an async function, or what another one passes to its callback.</summary>
    private TypID AwaitedValues(PassContext pc, CheckedCall call)
    {
        var values = call.Function.IsAsync ? call.Function.ReturnType : ValuesPassedTo(pc, CallbackOf(pc, call.Function)!);
        return SpecializedResult(pc, call.Function, values, call.Arguments);
    }

    /// <summary>What a call that may not happen gives: every one of the values, or <c>nil</c> in its place.</summary>
    private TypID NullableResults(PassContext pc, TypID results)
    {
        if (!pc.Types.GetByID(results, out var type) || type is not TupleType { Fields.Count: > 0 } tuple) return MakeNullable(pc, results);

        return pc.Types.TupleOf(tuple.Fields.Select(field => field.Type is VariadicType ? field : new TupleType.Field(field.Name, GetType(pc, MakeNullable(pc, field.Type.ID)))));
    }

    private void ReportMisplacedAwait(PassContext pc, AwaitExpr awaitExpr)
    {
        if (!_isAsync) pc.Diag.Report(awaitExpr.Span, DiagnosticCode.ErrAwaitOutsideAsync);
        if (LuaFeatureSet.For(pc.Config.Target).CanYieldAcrossPcall) return;

        if (_tryDepth > 0) pc.Diag.Report(awaitExpr.Span, DiagnosticCode.ErrAwaitInTryOnLua51, TargetName(pc));
        else if (_closeDepth > 0) pc.Diag.Report(awaitExpr.Span, DiagnosticCode.ErrAwaitBeforeCloseOnLua51, TargetName(pc));
    }

    /// <summary>What an <c>await</c> gives that hands <paramref name="callback"/> to the function it calls.</summary>
    private Type ValuesPassedTo(PassContext pc, FunctionType callback)
    {
        var values = callback.IsVararg ? callback.ParamTypes.Append(pc.Types.VariadicOf(callback.VarargType ?? pc.Types.PrimAny)).ToList() : callback.ParamTypes;
        return values.Count switch
        {
            0 => pc.Types.PrimNil,
            1 => values[0],
            _ => GetType(pc, pc.Types.TupleOf(values.Select(value => new TupleType.Field(null, value)))),
        };
    }

    /// <summary>
    /// Whether an async function can stand where <paramref name="expected"/> is called. The call
    /// gives no value, so none may be expected of it, except where the caller passes a callback at
    /// the end: the function calls it with its result.
    /// </summary>
    private bool TakesAsyncFunction(PassContext pc, FunctionType expected, FunctionType function)
    {
        if (RequiresValue(pc, expected.ReturnType)) return false;
        if (expected.ParamTypes.Count != function.ParamTypes.Count + 1 || CallbackOf(pc, expected) is not { ParamTypes: [var received] }) return true;

        return IsTypeAssignable(pc, received.ID, function.ReturnType.ID);
    }
}
