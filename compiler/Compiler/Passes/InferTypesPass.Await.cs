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

    /// <summary><paramref name="function"/> as it is called through <c>await</c>, which passes the callback at its end.</summary>
    private FunctionType WithoutCallback(PassContext pc, FunctionType function)
    {
        if (CallbackOf(pc, function) == null) return function;

        var count = function.ParamTypes.Count - 1;
        return new FunctionType(function.ParamTypes.Take(count), function.ParamNames.Take(count).ToList(), function.ReturnType,
            function.IsVararg, function.VarargType, function.DefaultParams.Where(index => index < count).ToList());
    }

    /// <summary>
    /// The type of a call that is not awaited. That of an async function gives no value: its
    /// result reaches only an <c>await</c>, or the callback the call was given.
    /// </summary>
    private TypID InferCall(PassContext pc, Expr call)
    {
        var isDiscarded = ReferenceEquals(call, _discardedCall);
        var result = InferCall(pc, call, isAwaited: false, out var called);
        if (called is not { Function: { IsAsync: true } function }) return result;
        if (isDiscarded || function.ReturnType.Kind is TypeKind.PrimitiveNil or TypeKind.PrimitiveAny) return pc.Types.PrimNil.ID;

        pc.Diag.Report(call.Span, DiagnosticCode.ErrMissingAwait, DescribeCallee(call));
        return pc.Types.PrimAny.ID;
    }

    private TypID InferCall(PassContext pc, Expr call, bool isAwaited, out CheckedCall? called) => call is MethodCallExpr method
        ? InferMethodCall(pc, method, isAwaited, out called)
        : InferFunctionCall(pc, (FunctionCallExpr)call, isAwaited, out called);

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
        return Specialized(pc, function, ValuesPassedTo(pc, callback), arguments);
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
