using Nebra.Compiler;
using Nebra.Compiler.Passes;
using Nebra.Diagnostics;
using Nebra.IR;

using LspSymbolKind = OmniSharp.Extensions.LanguageServer.Protocol.Models.SymbolKind;

namespace Nebra.LPS;

/// <summary>A function or method that can be called, identified by the name it was declared under.</summary>
public sealed record Callable(NameRef Name, TextSpan Span, LspSymbolKind Kind, string? Container, AnalysisResult File)
{
    /// <summary>What it is called in a list: its name, or the symbol of an operator.</summary>
    public string Title => Kind == LspSymbolKind.Operator ? "operator " + InferTypesPass.OperatorSymbol(Name.Name) : Name.Name;
}

/// <summary>
/// One call: where it happens, the names of the callables it is a call of - several for a value of
/// more than one type - and the callable it happens in, null for a call at the top level of a file.
/// </summary>
public sealed record CallSite(TextSpan Span, IReadOnlyList<NameRef> Callees, Callable? Caller, AnalysisResult File);

/// <summary>
/// The callables and calls of every file of the project. Calls are resolved the same way navigation
/// resolves them, so a call through an import, through a method of a base class or through an
/// extension reaches the declaration it would jump to. Creating an object is a call of the
/// constructor, reading and assigning a property one of its accessor.
/// </summary>
public sealed class CallGraph
{
    public IReadOnlyList<Callable> Callables { get; }
    public IReadOnlyList<CallSite> Calls { get; }

    private readonly WorkspaceSnapshot _snapshot;

    private CallGraph(WorkspaceSnapshot snapshot, IReadOnlyList<Callable> callables, IReadOnlyList<CallSite> calls)
    {
        _snapshot = snapshot;
        Callables = callables;
        Calls = calls;
    }

    public static CallGraph Build(WorkspaceSnapshot snapshot)
    {
        var results = snapshot.ProjectResults().OrderBy(result => result.FilePath, StringComparer.Ordinal).ToList();
        var byFile = results.ToDictionary(result => result, result => CollectCallables(result).Where(callable => !callable.Name.IsMissing).ToList());
        var accessors = snapshot.Nodes.OfType<ClassDecl>().SelectMany(declaration => declaration.Accessors).ToLookup(accessor => accessor.Name.Name);

        var calls = new List<CallSite>();
        foreach (var result in results)
        {
            foreach (var node in NodeFinder.BuildNodeRegistry(result.Hir).Values)
            {
                var (span, callees) = node switch
                {
                    DotAccessExpr { Extension: { Kind: ExtensionMemberKind.Getter } getter } read => (read.FieldName.Span, [getter.Name]),
                    DotAccessExpr access when accessors.Contains(access.FieldName.Name) => (access.FieldName.Span, AccessorsOf(result, access, accessors)),
                    _ => OperatorCalls.At(result, node) is { } operatorRun ? (node.Span, [operatorRun]) : ResolveCall(result, node),
                };
                if (callees.Count > 0) calls.Add(new CallSite(span, callees, Enclosing(byFile[result], span), result));
            }
        }

        return new CallGraph(snapshot, byFile.Values.SelectMany(callables => callables).ToList(), calls);
    }

    /// <summary>
    /// The calls that can run <paramref name="callee"/>: those of its own name, and those through the
    /// methods of base classes and interfaces it takes the place of.
    /// </summary>
    public IEnumerable<CallSite> CallsOf(Callable callee)
    {
        var names = _snapshot.Names.ReplacedBy(callee.Name).Prepend(callee.Name).ToHashSet<NameRef>(ReferenceEqualityComparer.Instance);
        return Calls.Where(call => call.Callees.Any(names.Contains));
    }

    /// <summary>
    /// The callable meant at a one-based position of <paramref name="file"/>: the one named there, or
    /// the constructor behind the words <c>constructor</c> and <c>super</c>.
    /// </summary>
    public Callable? At(AnalysisResult file, int line, int col)
    {
        if (NodeFinder.FindName(file.Hir, line, col) is { } written)
        {
            return _snapshot.Names.DeclarationsOf(file, written).Select(Find).FirstOrDefault(found => found != null);
        }

        return Callables.FirstOrDefault(callable => ReferenceEquals(callable.File, file) && SourceRegions.Contains(callable.Name.Span, line, col))
            ?? Calls.Where(call => ReferenceEquals(call.File, file) && SourceRegions.Contains(call.Span, line, col)).SelectMany(call => call.Callees).Select(Find).FirstOrDefault(found => found != null);
    }

    /// <summary>The callable declared under <paramref name="name"/>, if any.</summary>
    public Callable? Find(NameRef name)
    {
        return Callables.FirstOrDefault(callable => ReferenceEquals(callable.Name, name));
    }

    /// <summary>The callable whose name starts at a zero-based position in <paramref name="path"/>.</summary>
    public Callable? FindAt(string path, int line, int character)
    {
        return Callables.FirstOrDefault(callable =>
            string.Equals(callable.File.FilePath, path, SourcePaths.Comparison)
            && callable.Name.Span.StartLn - 1 == line
            && callable.Name.Span.StartCol - 1 == character);
    }

    private static (TextSpan Span, IReadOnlyList<NameRef> Callees) ResolveCall(AnalysisResult result, Node node)
    {
        return node switch
        {
            MethodCallExpr call => Named(new WrittenName(call.MethodName, WrittenRole.MemberAccess, call)),
            FunctionCallExpr call => WithoutParentheses(call.Callee) switch
            {
                DotAccessExpr access => Named(new WrittenName(access.FieldName, WrittenRole.MemberAccess, access)),
                NameExpr name => Named(new WrittenName(name.Name, WrittenRole.Use, name)),
                _ => (node.Span, []),
            },
            NewExpr creation => (creation.ClassName.Span, ConstructorOf(result, creation)),
            SuperCallExpr call => (FirstWord(call.Span, "super"), ConstructorOf(result, call)),
            _ => (node.Span, []),
        };

        (TextSpan, IReadOnlyList<NameRef>) Named(WrittenName called) => (called.Name.Span, result.Snapshot.Names.DeclarationsOf(result, called));
    }

    private static IReadOnlyList<NameRef> ConstructorOf(AnalysisResult result, Expr creation)
    {
        return CallSignatures.Called(result, creation)?.Declaration is { } constructor ? [constructor] : [];
    }

    /// <summary>The accessors a property read or assigned with <paramref name="access"/> runs.</summary>
    private static IReadOnlyList<NameRef> AccessorsOf(AnalysisResult result, DotAccessExpr access, ILookup<string, ClassAccessorNode> accessors)
    {
        var kind = result.AssignedExpressions.Contains(access) ? AccessorKind.Setter : AccessorKind.Getter;
        var declared = result.Snapshot.Names.DeclarationsOf(result, new WrittenName(access.FieldName, WrittenRole.MemberAccess, access)).ToHashSet<NameRef>(ReferenceEqualityComparer.Instance);
        return accessors[access.FieldName.Name].Where(accessor => accessor.Kind == kind && declared.Contains(accessor.Name)).Select(accessor => accessor.Name).ToList();
    }

    private static Expr WithoutParentheses(Expr expression) => expression is ParenExpr paren ? WithoutParentheses(paren.Inner) : expression;

    private static TextSpan FirstWord(TextSpan span, string word) => new(span.File, span.StartLn, span.StartCol, span.StartLn, span.StartCol + word.Length);

    private static Callable? Enclosing(List<Callable> callables, TextSpan span)
    {
        return callables
            .Where(callable => SourceRegions.Contains(callable.Span, span.StartLn, span.StartCol))
            .OrderBy(callable => callable.Span.EndLn - callable.Span.StartLn)
            .ThenBy(callable => callable.Span.EndCol - callable.Span.StartCol)
            .FirstOrDefault();
    }

    private static IEnumerable<Callable> CollectCallables(AnalysisResult result)
    {
        foreach (var node in NodeFinder.BuildNodeRegistry(result.Hir).Values)
        {
            switch (node)
            {
                case FunctionDecl function when function.NamePath.Count > 0:
                {
                    var name = function.MethodName ?? function.NamePath[^1];
                    var container = function.NamePath.Count > 1 || function.MethodName != null
                        ? string.Join(".", function.NamePath.Select(part => part.Name))
                        : null;
                    yield return new Callable(name, function.Span, LspSymbolKind.Function, container, result);
                    break;
                }
                case DeclareFunctionDecl { NamePath.Count: > 0 } function:
                    yield return new Callable(function.MethodName ?? function.NamePath[^1], function.Span, LspSymbolKind.Function, null, result);
                    break;
                case LocalFunctionDecl function:
                    yield return new Callable(function.Name, function.Span, LspSymbolKind.Function, null, result);
                    break;
                case ClassDecl classDecl:
                    foreach (var method in classDecl.Methods)
                        yield return new Callable(method.Name, method.Span, method.IsOperator ? LspSymbolKind.Operator : LspSymbolKind.Method, classDecl.Name.Name, result);
                    foreach (var constructor in classDecl.Constructors)
                        yield return new Callable(constructor.Name, constructor.Span, LspSymbolKind.Constructor, classDecl.Name.Name, result);
                    foreach (var accessor in classDecl.Accessors)
                        yield return new Callable(accessor.Name, accessor.Span, LspSymbolKind.Property, classDecl.Name.Name, result);
                    break;
                case InterfaceDecl interfaceDecl:
                    foreach (var method in interfaceDecl.Methods)
                        yield return new Callable(method.Name, method.Span, LspSymbolKind.Method, interfaceDecl.Name.Name, result);
                    break;
                case ExtendDecl extendDecl:
                    foreach (var method in extendDecl.Methods)
                        yield return new Callable(method.Name, method.Span, SymbolCollector.KindOf(method), "extend", result);
                    break;
            }
        }
    }
}
