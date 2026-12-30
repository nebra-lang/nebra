using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// What code of a block reaches while it runs: the definitions it names, and the functions, constructors and members
/// it calls, whose bodies run as well. A function that is only passed on or stored runs at a time nobody knows and
/// is left out.
/// </summary>
internal sealed partial class RunningCode
{
    /// <summary>
    /// Something <paramref name="Name"/> stands for at <paramref name="Span"/>: a definition by its symbol or extension,
    /// or a <see cref="Call"/>.
    /// </summary>
    public sealed record Reference(object Target, string Name, TextSpan Span);

    /// <summary>The body a call runs, by what it belongs to: a function, an extension, a <see cref="Creation"/> or a <see cref="Member"/>.</summary>
    public readonly record struct Call(object Body);

    /// <summary>What <c>new</c> runs of a class: its constructor, the default values of its fields, and the same of its base class.</summary>
    private sealed record Creation(SymID Class);

    /// <summary>A member of a class with a body. <paramref name="Kind"/> tells a getter and a setter from a method.</summary>
    private sealed record Member(SymID Class, string Name, MemberKind Kind);

    private readonly Dictionary<object, List<Reference>> _bodies = [];
    private readonly HashSet<(string Name, MemberKind Kind)> _overridden = [];

    private readonly TypeTable _types;

    public RunningCode(IEnumerable<Stmt> declarations, TypeTable types)
    {
        _types = types;
        var statements = declarations.ToList();
        var members = new HashSet<(string Name, MemberKind Kind)>();
        foreach (var member in statements.OfType<ClassDecl>().Where(declaration => !declaration.IsDeclare).SelectMany(MembersOf))
        {
            if (!members.Add(member)) _overridden.Add(member);
        }

        foreach (var declaration in statements)
        {
            switch (declaration)
            {
                case LocalFunctionDecl function:
                    Add(function.Name.Sym, function, function.IsAsync);
                    break;
                case FunctionDecl { NamePath: [var name], MethodName: null } function:
                    Add(name.Sym, function, function.IsAsync);
                    break;
                case ExtendDecl { IsDeclare: false } extend:
                    foreach (var member in extend.Methods) Add(member, new FunctionParts(member.Parameters, member.Body, member.ReturnStmt), member.IsAsync);
                    break;
                case ClassDecl { IsDeclare: false } classDecl:
                    AddClass(classDecl);
                    break;
                case InterfaceDecl { IsDeclare: false } contract:
                    foreach (var methods in contract.Methods.Where(method => method.IsDefault).GroupBy(method => method.Name.Name))
                    {
                        if (methods.ToList() is [var method])
                            Add(new Member(contract.Name.Sym, method.Name.Name, MemberKind.Method), new FunctionParts(method.Parameters, method.Body!, method.ReturnStmt), method.IsAsync);
                    }
                    break;
            }
        }

        AddHeldFunctions(statements);
    }

    private static IEnumerable<(string Name, MemberKind Kind)> MembersOf(ClassDecl declaration) =>
        declaration.Methods.Select(method => (method.Name.Name, MemberKind.Method))
            .Concat(declaration.Accessors.Select(accessor => (accessor.Name.Name, KindOf(accessor)))).Distinct();

    private static MemberKind KindOf(ClassAccessorNode accessor) => accessor.Kind == AccessorKind.Getter ? MemberKind.Getter : MemberKind.Setter;

    private void AddClass(ClassDecl declaration)
    {
        var symbol = declaration.Name.Sym;
        var created = declaration.Fields.Where(field => !field.IsStatic && field.DefaultValue != null).SelectMany(field => ReferencesOf(field.DefaultValue!)).ToList();
        if (declaration.Constructors is [var constructor]) created.AddRange(ReferencesOf(new FunctionParts(constructor.Parameters, constructor.Body, constructor.ReturnStmt), false));
        if (declaration.BaseClass is { } baseClass) created.Add(new Reference(new Call(new Creation(baseClass.Sym)), baseClass.Name, baseClass.Span));
        _bodies.TryAdd(new Creation(symbol), created);

        foreach (var methods in declaration.Methods.Where(method => !method.IsAbstract).GroupBy(method => method.Name.Name))
        {
            if (methods.ToList() is [var method])
                Add(new Member(symbol, method.Name.Name, MemberKind.Method), new FunctionParts(method.Parameters, method.Body, method.ReturnStmt), method.IsAsync);
        }

        foreach (var accessor in declaration.Accessors)
            Add(new Member(symbol, accessor.Name.Name, KindOf(accessor)), new FunctionParts(accessor.Parameters, accessor.Body, accessor.ReturnStmt), false);
    }

    private void Add(object body, Stmt function, bool isAsync) => Add(body, NodeTree.FunctionsOf(function).First(), isAsync);

    private void Add(object body, FunctionParts function, bool isAsync) => _bodies.TryAdd(body, ReferencesOf(function, isAsync));

    /// <summary>
    /// The first reference that <paramref name="call"/> in the statement at <paramref name="index"/>, and what it calls
    /// in turn, makes to something <paramref name="isMissing"/> holds for.
    /// </summary>
    public Reference? FirstMissing(Call call, int index, Func<object, bool> isMissing)
    {
        var visited = new HashSet<object>();
        var pending = new Stack<object>();
        pending.Push(call.Body);
        while (pending.TryPop(out var current))
        {
            if (!visited.Add(current) || !_bodies.TryGetValue(current, out var references) || _heldSince.GetValueOrDefault(current, -1) >= index) continue;

            foreach (var reference in references)
            {
                if (reference.Target is Call { Body: var callee }) pending.Push(callee);
                else if (isMissing(reference.Target)) return reference;
            }
        }

        return null;
    }

    /// <summary>
    /// The references a statement makes while it runs. Function bodies run later and are
    /// left out, and so are the blocks of a <c>defer</c>, which run when the function is left; a class runs its base
    /// class lookup and its static field defaults right away.
    /// </summary>
    public IEnumerable<Reference> ReferencesOf(Stmt statement)
    {
        switch (statement is ExportStmt export ? export.Declaration : statement)
        {
            case LocalFunctionDecl or FunctionDecl or ExtendDecl or InterfaceDecl:
                return [];
            case ClassDecl declaration:
                var defaults = declaration.Fields.Where(field => field is { IsStatic: true, DefaultValue: not null }).SelectMany(field => ReferencesOf(field.DefaultValue!));
                return declaration.BaseClass is { } baseClass ? defaults.Prepend(new Reference(baseClass.Sym, baseClass.Name, baseClass.Span)) : defaults;
            default:
                return RunningNodes(statement, withDeferred: false).SelectMany(ReferencesOf);
        }
    }

    private IEnumerable<Reference> ReferencesOf(Expr expression) => RunningNodes(expression, withDeferred: false).SelectMany(ReferencesOf);

    /// <summary>What a call of <paramref name="function"/> reaches. What an async function does after its first <c>await</c> may happen later.</summary>
    private List<Reference> ReferencesOf(FunctionParts function, bool isAsync)
    {
        IEnumerable<Node> statements = function.Return == null ? function.Body : [.. function.Body, function.Return];
        var nodes = function.Parameters.Select(parameter => parameter.DefaultValue).OfType<Node>().Concat(statements).SelectMany(node => RunningNodes(node, withDeferred: true));
        return (isAsync ? nodes.TakeWhile(node => node is not AwaitExpr) : nodes).SelectMany(ReferencesOf).ToList();
    }

    /// <summary>
    /// What runs beneath <paramref name="node"/> and then <paramref name="node"/> itself, without the bodies of functions,
    /// unless they are called where they stand. The blocks of a <c>defer</c> only count <paramref name="withDeferred"/>,
    /// where the function around them is left as well.
    /// </summary>
    private static IEnumerable<Node> RunningNodes(Node node, bool withDeferred)
    {
        if (node is DeferStmt { Block: not null } && !withDeferred) yield break;

        if (node is not (FunctionDecl or LocalFunctionDecl or FunctionDefExpr or ClassDecl or InterfaceDecl or ExtendDecl))
        {
            foreach (var nested in RunningChildren(node).SelectMany(child => RunningNodes(child, withDeferred))) yield return nested;
            foreach (var nested in CalledAtOnce(node).SelectMany(child => RunningNodes(child, withDeferred: true))) yield return nested;
        }

        yield return node;
    }

    private static IEnumerable<Node> RunningChildren(Node node) => node switch
    {
        AssignStmt assignment => assignment.Targets.SelectMany(target => target is DotAccessExpr or IndexAccessExpr ? NodeTree.Children(target) : [target]).Concat(assignment.Values),
        _ => NodeTree.Children(node),
    };

    /// <summary>What a function that is called where it stands is made of.</summary>
    private static IEnumerable<Node> CalledAtOnce(Node node) =>
        node is FunctionCallExpr { Callee: var callee } && Unwrap(callee) is FunctionDefExpr { IsAsync: false } called ? NodeTree.Children(called) : [];

    private static Expr Unwrap(Expr expression) => expression is ParenExpr { Inner: var inner } ? Unwrap(inner) : expression;

    /// <summary>The classes and enums a test against <paramref name="type"/> reads.</summary>
    private static IEnumerable<Reference> TypeNames(TypeRef? type) => type switch
    {
        NamedTypeRef named => [new Reference(named.Name.Sym, named.Name.Name, named.Span)],
        GenericTypeRef generic => [new Reference(generic.Name.Sym, generic.Name.Name, generic.Span)],
        NullableTypeRef nullable => TypeNames(nullable.InnerType),
        UnionTypeRef union => union.Types.SelectMany(TypeNames),
        ArrayTypeRef array => TypeNames(array.ElementType),
        MapTypeRef map => TypeNames(map.KeyType).Concat(TypeNames(map.ValueType)),
        _ => [],
    };

    private IEnumerable<Reference> ReferencesOf(Node node) => node switch
    {
        NameExpr { Name: var name } when name.Sym != SymID.Invalid => [new Reference(name.Sym, name.Name, node.Span)],
        NewExpr { ClassName: var name } when name.Sym != SymID.Invalid => [new Reference(name.Sym, name.Name, node.Span), new Reference(new Call(new Creation(name.Sym)), name.Name, node.Span)],
        TypeCheckExpr check => TypeNames(check.TargetType),
        InstanceOfExpr { ClassName: var name } when name.Sym != SymID.Invalid => [new Reference(name.Sym, name.Name, node.Span)],
        MatchStmt match => match.Arms.SelectMany(arm => TypeNames(arm.Pattern.TypeRef)),
        MatchExpr match => match.Arms.SelectMany(arm => TypeNames(arm.Pattern.TypeRef)),
        AssignStmt assignment => assignment.Targets.SelectMany(AssignmentTo),
        IncDecExpr step => AssignmentTo(step.Target),
        GenericForStmt { Joined: null, Iterators: [var iterator, ..] } when _types.GetByID(iterator.Type, out var type) && type is FunctionType => Called(Unwrap(iterator), iterator.Span),
        FunctionCallExpr { Extension: { } extension } => Extended(extension, "operator ()", node.Span),
        FunctionCallExpr call => Called(Unwrap(call.Callee), call.Span),
        MethodCallExpr { Extension: { } extension, MethodName: var name } => Extended(extension, name.Name, name.Span),
        MethodCallExpr { MethodName: var name } call => MemberOf(call.Object, name.Name, MemberKind.Method, name.Name, name.Span, call.IsSuper).Concat(HeldBy(call.Object, name)),
        DotAccessExpr { Extension: { } extension, FieldName: var name } => Extended(extension, name.Name, name.Span),
        DotAccessExpr { FieldName: var name } access => MemberOf(access.Object, name.Name, MemberKind.Getter, name.Name, name.Span),
        IndexAccessExpr { Extension: { } extension } => Extended(extension, "operator []", node.Span),
        IndexAccessExpr access => OperatorOf(access.Object, "__op_index", node.Span),
        BinaryExpr { Extension: { } extension } => Extended(extension, Spelled(extension.Name.Name), node.Span),
        BinaryExpr binary => OperatorOf(binary.Left, InferTypesPass.BinaryOpToMetamethod(binary.Op), node.Span),
        UnaryExpr { Extension: { } extension } => Extended(extension, Spelled(extension.Name.Name), node.Span),
        UnaryExpr unary => OperatorOf(unary.Operand, InferTypesPass.UnaryOpToMetamethod(unary.Op), node.Span),
        _ => [],
    };

    private IEnumerable<Reference> AssignmentTo(Expr target) => target switch
    {
        DotAccessExpr { Extension: { } extension, FieldName: var name } => Extended(extension, name.Name, name.Span),
        DotAccessExpr { FieldName: var name } access => MemberOf(access.Object, name.Name, MemberKind.Setter, name.Name, name.Span),
        IndexAccessExpr access when (access.Setter ?? access.Extension) is { } extension => Extended(extension, "operator []=", target.Span),
        IndexAccessExpr access => OperatorOf(access.Object, "__op_newindex", target.Span),
        _ => [],
    };

    private IEnumerable<Reference> Called(Expr callee, TextSpan span) => callee switch
    {
        NameExpr { Name: var name } => CallOperatorOf(callee, span).Prepend(new Reference(new Call(name.Sym), name.Name, callee.Span)),
        DotAccessExpr { FieldName: var name } access => [.. MemberOf(access.Object, name.Name, MemberKind.Method, name.Name, name.Span), .. HeldBy(access.Object, name), .. CallOperatorOf(callee, span)],
        _ => CallOperatorOf(callee, span),
    };

    private IEnumerable<Reference> CallOperatorOf(Expr callee, TextSpan span) =>
        OperatorOf(callee, "__op_call", span).Concat(MemberOf(callee, "__call", MemberKind.Method, "__call", span));

    private static IEnumerable<Reference> Extended(ExtensionMethodNode extension, string name, TextSpan span) =>
        [new Reference(extension, name, span), new Reference(new Call(extension), name, span)];

    private static string Spelled(string metamethod) => "operator " + InferTypesPass.OperatorSymbol(metamethod);

    private IEnumerable<Reference> OperatorOf(Expr operand, string? metamethod, TextSpan span) =>
        metamethod == null ? [] : MemberOf(operand, metamethod, MemberKind.Method, Spelled(metamethod), span);

    /// <summary>
    /// The member of a class that <paramref name="receiver"/> is asked for, or none when a class of the block may have
    /// replaced it.
    /// </summary>
    private IEnumerable<Reference> MemberOf(Expr receiver, string name, MemberKind kind, string shown, TextSpan span, bool isSuper = false)
    {
        if (!isSuper && _overridden.Contains((name, kind))) return [];
        if (!_types.GetByID(receiver.Type, out var type) || Nebra.IR.Type.ClassOf(type) is not { } classType) return [];

        var owner = Nebra.IR.Type.ClassChainOf(classType).Skip(isSuper ? 1 : 0).FirstOrDefault(current => current.OwnMembersNamed(name).Any(member => member.Kind == kind));
        var taken = owner?.Definition.InheritedDefaults.Find(method => kind == MemberKind.Method && method.Name == name);
        return (taken?.Contract.DeclaredAt ?? owner?.Definition.DeclaredAt) is { } declared ? [new Reference(new Call(new Member(declared.Sym, name, kind)), shown, span)] : [];
    }
}
