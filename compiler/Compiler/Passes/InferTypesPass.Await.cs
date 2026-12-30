using Nebra.Compiler.Codegen;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>A call that was checked: the function it turned out to run, the overload picked where there are several, and what it passes.</summary>
    private sealed record CheckedCall(FunctionType Function, CallArguments Arguments);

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
        if (called is not { Function: { IsAsync: true } function, Arguments: var arguments }) return result;

        SetCallbackPosition(call, function.IsVararg ? -1 : function.ParamTypes.Count - arguments.Receivers);
        if (isDiscarded || function.ReturnType.Kind is TypeKind.PrimitiveNil or TypeKind.PrimitiveAny) return pc.Types.PrimNil.ID;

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
        RecordCalled(call, called?.Function);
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
        if (called is not { Function: var function, Arguments: var arguments })
        {
            if (result != pc.Types.PrimAny.ID && pc.Diag.Diagnostics.Count == reported)
                pc.Diag.Report(awaitExpr.Span, DiagnosticCode.ErrAwaitNonAsync, DescribeCallee(inner));
            return pc.Types.PrimAny.ID;
        }

        if (function.IsAsync)
        {
            awaitExpr.CallbackPosition = function.ParamTypes.Count - arguments.Receivers;
            awaitExpr.CalleeHasVarargs = function.IsVararg;
            return result;
        }

        if (CallbackOf(pc, function) is not { } callback)
        {
            pc.Diag.Report(awaitExpr.Span, DiagnosticCode.ErrAwaitNonAsync, DescribeCallee(inner));
            return pc.Types.PrimAny.ID;
        }

        awaitExpr.CallbackPosition = function.ParamTypes.Count - 1 - arguments.Receivers;
        var received = SpecializedResult(pc, function, ValuesPassedTo(pc, callback), arguments);
        return inner is FunctionCallExpr { IsOptional: true } ? NullableResults(pc, received) : received;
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
