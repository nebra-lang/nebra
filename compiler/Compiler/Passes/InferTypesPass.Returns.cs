using Nebra.Compiler.Codegen;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    private static readonly HashSet<AccessPath> NoPlaces = [];

    /// <summary>The <c>match</c> statements and <c>if</c> chains with a branch for every value they may see.</summary>
    private readonly HashSet<Stmt> _handlingEveryCase = [];

    /// <summary>The type of the values in <c>...</c> of the function being resolved, <c>null</c> when nothing is known about them.</summary>
    private Type? _varargType;

    /// <summary>What the parameters written with <c>...</c> take, for those with a type.</summary>
    private readonly Dictionary<Parameter, Type> _varargTypes = new(ReferenceEqualityComparer.Instance);

    /// <summary>What the statements being resolved may do, which is up to the function around them.</summary>
    private readonly struct FunctionScope : IDisposable
    {
        private readonly InferTypesPass _pass;
        private readonly (bool, int, TypID, int, int, int, bool, bool, HashSet<string>?, Type?) _enclosing;

        public FunctionScope(InferTypesPass pass, bool isAsync, bool isDeferred)
        {
            _pass = pass;
            _enclosing = (pass._isAsync, pass._loopDepth, pass._declaredReturn, pass._tryDepth, pass._finallyDepth, pass._closeDepth, pass._isDeferred, pass._isConstructor, pass._enclosedLabels, pass._varargType);
            pass._isAsync = isAsync;
            pass._isDeferred = isDeferred;
            pass._isConstructor = false;
            pass._declaredReturn = TypID.Invalid;
            (pass._loopDepth, pass._tryDepth, pass._finallyDepth, pass._closeDepth, pass._enclosedLabels, pass._varargType) = (0, 0, 0, 0, null, null);
        }

        public void Dispose()
        {
            (_pass._isAsync, _pass._loopDepth, _pass._declaredReturn, _pass._tryDepth, _pass._finallyDepth, _pass._closeDepth, _pass._isDeferred, _pass._isConstructor, _pass._enclosedLabels, _pass._varargType) = _enclosing;
        }
    }

    /// <summary>
    /// Starts a function and ends it when the result is disposed. A loop, a try statement or an
    /// async function around it does not count inside of it.
    /// </summary>
    private FunctionScope EnterFunction(bool isAsync) => new(this, isAsync, isDeferred: false);

    /// <summary>
    /// Resolves the body of a function with <paramref name="parameters"/> and reports the statements in it
    /// that cannot run. Returns whether it can be left at its end, without a <c>return</c>.
    /// </summary>
    private bool ResolveFunctionBody(PassContext pc, List<Parameter> parameters, List<Stmt> body, ReturnStmt? tail = null, TypID? declaredReturn = null)
    {
        _varargType = parameters.Find(parameter => parameter.IsVararg) is { } rest ? _varargTypes.GetValueOrDefault(rest) : null;
        _declaredReturn = declaredReturn ?? TypID.Invalid;
        InFunction(pc, () => ResolveStmts(pc, body, tail));
        return FollowBody(pc, body, tail).ReachesEnd;
    }

    /// <summary>
    /// Resolves a deferred block. It runs as a function of its own when the function around it
    /// is left, whose results are known by then.
    /// </summary>
    private void ResolveDeferredBlock(PassContext pc, List<Stmt> block)
    {
        using var function = new FunctionScope(this, _isAsync, isDeferred: true);
        ResolveFunctionBody(pc, [], block);
    }

    /// <summary>Resolves the body of a getter, which has to return a value like any function, or of a setter.</summary>
    private void ResolveAccessorBody(PassContext pc, ClassType classType, ClassAccessorNode accessor)
    {
        if (accessor is { Kind: AccessorKind.Getter, ReturnType: null })
        {
            ResolveGetterInferringType(pc, classType, accessor);
            return;
        }

        using var function = EnterFunction(isAsync: false);
        var reachesEnd = ResolveFunctionBody(pc, accessor.Parameters, accessor.Body, accessor.ReturnStmt, accessor.ReturnType?.ResolvedType);
        if (accessor is { Kind: AccessorKind.Getter, ReturnType: { } returnType } && returnType.ResolvedType != TypID.Invalid)
            CheckReturnFlow(pc, returnType.ResolvedType, accessor.Body, accessor.ReturnStmt, reachesEnd, returnType.Span);
    }

    /// <summary>Whether the end of <paramref name="block"/> can be reached, so what follows it may run.</summary>
    private bool ReachesEnd(PassContext pc, List<Stmt> block) => FlowOf(pc, NoPlaces).Follow(block).ReachesEnd;

    private ControlFlow FlowOf(PassContext pc, IReadOnlySet<AccessPath> tracked) =>
        new(expression => IsDivergingCall(pc, expression), _handlingEveryCase.Contains, tracked);

    /// <summary>
    /// Follows the ways through a body and reports what cannot run, and variables read before
    /// they have a value. A statement behind a call that returns <c>never</c> is an error, since
    /// its signature states outright that it does not come back.
    /// </summary>
    private ControlFlow FollowBody(PassContext pc, List<Stmt> body, ReturnStmt? tail)
    {
        var unset = LocalsWithoutValue(pc, body);
        var flow = FlowOf(pc, unset.Count == 0 ? NoPlaces : unset.Keys.ToHashSet<AccessPath>()).Follow(body, tail);
        foreach (var (cause, statement) in flow.Unreachable)
        {
            if (cause is ExprStmt { Expression: var call })
                pc.Diag.Report(statement.Span, DiagnosticCode.ErrUnreachableAfterNever, DescribeCallee(call));
            else
                pc.Diag.Report(statement.Span, DiagnosticCode.WrnUnreachableCode);
        }

        foreach (var name in flow.Unset.DistinctBy(name => name.Name.Sym))
            pc.Diag.Report(name.Span, DiagnosticCode.ErrUsedBeforeValue, name.Name.Name, TypeName(pc, unset[new SymPath(name.Name.Sym)]));
        return flow;
    }

    /// <summary>
    /// The locals of a function body, under <c>strict_nil</c>, that are declared without a value
    /// although their type does not allow <c>nil</c>, with that type. A variable another function
    /// assigns is left out, as nothing tells when that one runs.
    /// </summary>
    private Dictionary<SymPath, TypID> LocalsWithoutValue(PassContext pc, List<Stmt> body)
    {
        var locals = new Dictionary<SymPath, TypID>();
        if (!pc.Config.Rules.StrictNil) return locals;

        foreach (var local in body.SelectMany(VariableUsage.OwnNodes).OfType<LocalDecl>())
        {
            if (local.Values.Count >= local.Variables.Count || (local.Values.Count > 0 && IsMultiReturnExpr(local.Values[^1]))) continue;

            foreach (var variable in local.Variables.Skip(local.Values.Count))
            {
                if (variable.Name.Sym == SymID.Invalid || variable.TypeAnnotation is not { ResolvedType: var type } || type == TypID.Invalid) continue;
                if (RequiresValue(pc, GetType(pc, type))) locals[new SymPath(variable.Name.Sym)] = type;
            }
        }

        if (locals.Count == 0) return locals;

        foreach (var function in body.SelectMany(VariableUsage.OwnNodes).Where(VariableUsage.IsFunction).Concat(DeferredBlocks(body)))
        {
            foreach (var assignment in NodeTree.Index(function).Values.OfType<AssignStmt>())
            {
                foreach (var target in assignment.Targets.OfType<NameExpr>()) locals.Remove(new SymPath(target.Name.Sym));
            }
        }

        return locals;
    }

    private static IEnumerable<Node> DeferredBlocks(List<Stmt> body) => DeferStmt.In(body).Where(defer => defer.Block != null);

    /// <summary>
    /// The values a body hands back at each <c>return</c> and <c>guard</c> in it, the functions
    /// inside of it left out.
    /// </summary>
    private static IEnumerable<(List<Expr> Values, TextSpan Span)> ReturnedValues(List<Stmt> body, ReturnStmt? tail)
    {
        foreach (var statement in tail == null ? body : body.Append(tail))
        {
            var nested = statement switch
            {
                ReturnStmt exit => [(exit.Values, exit.Span)],
                GuardStmt { ElseExpr: { } value } guard => [([value], guard.Span)],
                GuardStmt guard => [([], guard.Span)],
                DoBlockStmt block => ReturnedValues(block.Body, null),
                TryStmt attempt => ReturnedValues(attempt.Body, null).Concat(ReturnedValues(attempt.Catch?.Body ?? [], null)),
                IfStmt branch => ReturnedValues(branch.Body, null)
                    .Concat(branch.ElseIfs.SelectMany(clause => ReturnedValues(clause.Body, null)))
                    .Concat(ReturnedValues(branch.ElseBody ?? [], null)),
                MatchStmt match => match.Arms.SelectMany(arm => ReturnedValues(arm.Body, null)),
                WhileStmt loop => ReturnedValues(loop.Body, null),
                RepeatStmt loop => ReturnedValues(loop.Body, null),
                NumericForStmt loop => ReturnedValues(loop.Body, null),
                GenericForStmt loop => ReturnedValues(loop.Body, null),
                _ => (IEnumerable<(List<Expr>, TextSpan)>)[],
            };
            foreach (var returned in nested) yield return returned;
        }
    }

    private static bool ReturnsValue(List<Stmt> body, ReturnStmt? returnStmt) =>
        ReturnedValues(body, returnStmt).Any(returned => returned.Values.Count > 0);

    private List<TypID> CollectReturnTypes(PassContext pc, List<Stmt> body, ReturnStmt? tail) =>
        ReturnedValues(body, tail).Select(returned => ComputeReturnType(pc, returned.Values)).ToList();

    /// <summary>
    /// The return checks of every function with a declared return type: each returned value has to
    /// fit it, and one has to be returned on every way, so <paramref name="reachesEnd"/> has to be
    /// false and no <c>return</c> or <c>guard</c> may go without one, which is not known while a part of the file cannot be
    /// read. A <c>never</c> function may not return at all, neither with a value nor at its end.
    /// </summary>
    private void CheckReturnFlow(PassContext pc, TypID declared, List<Stmt> body, ReturnStmt? tail, bool reachesEnd, TextSpan reportSpan)
    {
        if (declared == pc.Types.PrimNever.ID)
        {
            foreach (var (values, span) in ReturnedValues(body, tail))
            {
                if (ComputeReturnType(pc, values) != pc.Types.PrimNever.ID) pc.Diag.Report(span, DiagnosticCode.ErrNeverFunctionReturnsValue);
            }

            if (reachesEnd) pc.Diag.Report(reportSpan, DiagnosticCode.ErrNeverFunctionCompletes);
            return;
        }

        var requiresValue = !pc.File!.HasSyntaxErrors && ReturnTypeRequiresValue(pc, declared);
        foreach (var (values, span) in ReturnedValues(body, tail))
        {
            if (values.Count > 0)
                CheckReturned(pc, declared, values, span);
            else if (requiresValue)
                pc.Diag.ReportWithHelp(span, DiagnosticCode.ErrMissingReturn, $"write the value behind it, as in `return value` or `guard ... else value`, or make the return type nilable ('{TypeName(pc, declared)}?')", null, TypeName(pc, declared));
        }

        if (reachesEnd && requiresValue)
            pc.Diag.Report(reportSpan, DiagnosticCode.ErrMissingReturn, TypeName(pc, declared));
    }
}
