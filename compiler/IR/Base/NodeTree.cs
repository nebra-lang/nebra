namespace Nebra.IR;

/// <summary>
/// Walks a program tree: every statement, expression and parameter beneath a node. Shared by
/// passes that look at every node and by the language server. A tree recovered from a syntax error
/// may lack a part, such as the value of an unfinished <c>x = </c>; the walk skips what is missing.
/// </summary>
public static class NodeTree
{
    /// <summary>The script and every node in it, by ID.</summary>
    public static Dictionary<NodeID, Node> Index(IRScript script)
    {
        var nodes = new Dictionary<NodeID, Node> { [script.ID] = script };
        foreach (var statement in script.Body) Register(statement, nodes);
        Register(script.Return, nodes);
        return nodes;
    }

    /// <summary><paramref name="node"/> and every node nested inside it, by ID.</summary>
    public static Dictionary<NodeID, Node> Index(Node node)
    {
        var nodes = new Dictionary<NodeID, Node>();
        Register(node, nodes);
        return nodes;
    }

    private static void Register(Node? node, Dictionary<NodeID, Node> nodes)
    {
        if (node == null) return;

        nodes[node.ID] = node;
        foreach (var child in Children(node)) Register(child, nodes);
    }

    /// <summary>
    /// The statements, expressions and parameters directly beneath <paramref name="node"/>, in the
    /// order they are written, the bodies of functions and class members included.
    /// </summary>
    public static List<Node> Children(Node node)
    {
        var children = new List<Node>();
        switch (node)
        {
            case Stmt statement:
                AddStatementChildren(statement, children);
                break;
            case Expr expression:
                AddExpressionChildren(expression, children);
                break;
            case Parameter parameter:
                Add(children, parameter.DefaultValue);
                break;
            case CatchClause clause:
                children.AddRange(clause.Body);
                break;
        }

        return children;
    }

    /// <summary>
    /// The functions <paramref name="node"/> itself declares: one, or the members of a type. A
    /// deferred block runs in a function of its own as well.
    /// </summary>
    public static IEnumerable<FunctionParts> FunctionsOf(Node node) => node switch
    {
        FunctionDecl function => [new FunctionParts(function.Parameters, function.Body, function.ReturnStmt)],
        LocalFunctionDecl function => [new FunctionParts(function.Parameters, function.Body, function.ReturnStmt)],
        FunctionDefExpr function => [new FunctionParts(function.Parameters, function.Body, function.ReturnStmt)],
        DeferStmt { Block: { } deferred } => [new FunctionParts([], deferred, null)],
        ClassDecl declaration =>
        [
            .. declaration.Constructors.Select(constructor => new FunctionParts(constructor.Parameters, constructor.Body, constructor.ReturnStmt)),
            .. declaration.Methods.Select(method => new FunctionParts(method.Parameters, method.Body, method.ReturnStmt)),
            .. declaration.Accessors.Select(accessor => new FunctionParts(accessor.Parameters, accessor.Body, accessor.ReturnStmt)),
        ],
        InterfaceDecl declaration => declaration.Methods.Where(method => method.IsDefault)
            .Select(method => new FunctionParts(method.Parameters, method.Body!, method.ReturnStmt)),
        ExtendDecl extend => extend.Methods.Select(method => new FunctionParts(method.Parameters, method.Body, method.ReturnStmt)),
        _ => [],
    };

    /// <summary>The parameters and statements of a method of an interface, which is no node itself.</summary>
    public static List<Node> Children(InterfaceMethodNode method)
    {
        var children = new List<Node>();
        AddFunction(children, method.Parameters, method.Body ?? [], method.ReturnStmt);
        return children;
    }

    /// <summary>The blocks of <paramref name="statement"/> that run as part of the same function.</summary>
    public static IEnumerable<List<Stmt>> BlocksOf(Stmt statement) => statement switch
    {
        DoBlockStmt block => [block.Body],
        WhileStmt loop => [loop.Body],
        RepeatStmt loop => [loop.Body],
        NumericForStmt loop => [loop.Body],
        GenericForStmt loop => [loop.Body],
        IfStmt branch => [branch.Body, .. branch.ElseIfs.Select(clause => clause.Body), .. branch.ElseBody is { } otherwise ? [otherwise] : (List<Stmt>[])[]],
        MatchStmt match => match.Arms.Select(arm => arm.Body),
        TryStmt tryStatement => tryStatement.Blocks,
        _ => [],
    };

    private static void AddStatementChildren(Stmt statement, List<Node> children)
    {
        switch (statement)
        {
            case FunctionDecl function:
                AddFunction(children, function.Parameters, function.Body, function.ReturnStmt);
                break;
            case LocalFunctionDecl function:
                AddFunction(children, function.Parameters, function.Body, function.ReturnStmt);
                break;
            case DeclareFunctionDecl function:
                children.AddRange(function.Parameters);
                break;
            case DeclareModuleDecl module:
                children.AddRange(module.Imports);
                children.AddRange(module.Members);
                break;
            case LocalDecl local:
                Add(children, local.Values);
                break;
            case EnumDecl enumeration:
                foreach (var member in enumeration.Members) Add(children, member.Value);
                break;
            case AssignStmt assignment:
                Add(children, assignment.Targets);
                Add(children, assignment.Values);
                break;
            case ExprStmt expression:
                Add(children, expression.Expression);
                break;
            case DoBlockStmt block:
                children.AddRange(block.Body);
                break;
            case TryStmt tryStmt:
                children.AddRange(tryStmt.Body);
                Add(children, tryStmt.Catch);
                if (tryStmt.Finally != null) children.AddRange(tryStmt.Finally);
                break;
            case WhileStmt loop:
                Add(children, loop.Condition);
                children.AddRange(loop.Body);
                break;
            case RepeatStmt loop:
                children.AddRange(loop.Body);
                Add(children, loop.Condition);
                break;
            case IfStmt branch:
                Add(children, branch.Condition);
                children.AddRange(branch.Body);
                foreach (var elseIf in branch.ElseIfs)
                {
                    Add(children, elseIf.Condition);
                    children.AddRange(elseIf.Body);
                }
                if (branch.ElseBody != null) children.AddRange(branch.ElseBody);
                break;
            case NumericForStmt loop:
                Add(children, loop.Start);
                Add(children, loop.Limit);
                Add(children, loop.Step);
                children.AddRange(loop.Body);
                break;
            case GenericForStmt loop:
                Add(children, loop.Iterators);
                children.AddRange(loop.Body);
                break;
            case ReturnStmt returnStmt:
                Add(children, returnStmt.Values);
                break;
            case ExportStmt export:
                Add(children, export.Declaration);
                break;
            case MatchStmt match:
                Add(children, match.Scrutinee);
                foreach (var arm in match.Arms)
                {
                    Add(children, arm.Pattern?.ValueExpr);
                    Add(children, arm.Guard);
                    children.AddRange(arm.Body);
                }
                break;
            case DeferStmt defer:
                Add(children, defer.Call);
                if (defer.Block != null) children.AddRange(defer.Block);
                break;
            case GuardStmt guard:
                Add(children, guard.Condition);
                Add(children, guard.ElseExpr);
                break;
            case ClassDecl classDecl:
                foreach (var field in classDecl.Fields) Add(children, field.DefaultValue);
                foreach (var constructor in classDecl.Constructors) AddFunction(children, constructor.Parameters, constructor.Body, constructor.ReturnStmt);
                foreach (var method in classDecl.Methods) AddFunction(children, method.Parameters, method.Body, method.ReturnStmt);
                foreach (var accessor in classDecl.Accessors) AddFunction(children, accessor.Parameters, accessor.Body, accessor.ReturnStmt);
                break;
            case InterfaceDecl interfaceDecl:
                foreach (var method in interfaceDecl.Methods) children.AddRange(Children(method));
                break;
            case ExtendDecl extend:
                foreach (var method in extend.Methods) AddFunction(children, method.Parameters, method.Body, method.ReturnStmt);
                break;
        }
    }

    private static void AddExpressionChildren(Expr expression, List<Node> children)
    {
        switch (expression)
        {
            case ParenExpr paren:
                Add(children, paren.Inner);
                break;
            case BinaryExpr binary:
                Add(children, binary.Left);
                Add(children, binary.Right);
                break;
            case UnaryExpr unary:
                Add(children, unary.Operand);
                break;
            case DotAccessExpr access:
                Add(children, access.Object);
                break;
            case IndexAccessExpr access:
                Add(children, access.Object);
                Add(children, access.Index);
                break;
            case FunctionCallExpr call:
                Add(children, call.Callee);
                Add(children, call.Arguments);
                break;
            case MethodCallExpr call:
                Add(children, call.Object);
                Add(children, call.Arguments);
                break;
            case FunctionDefExpr function:
                AddFunction(children, function.Parameters, function.Body, function.ReturnStmt);
                break;
            case TableConstructorExpr table:
                foreach (var field in table.Fields)
                {
                    Add(children, field.Key);
                    Add(children, field.Value);
                }
                break;
            case InterpolatedStringExpr text:
                foreach (var part in text.Parts.OfType<InterpExprPart>()) Add(children, part.Expression);
                break;
            case NonNilAssertExpr assertion:
                Add(children, assertion.Inner);
                break;
            case IncDecExpr incDec:
                Add(children, incDec.Target);
                break;
            case TypeCheckExpr check:
                Add(children, check.Inner);
                break;
            case TypeCastExpr cast:
                Add(children, cast.Inner);
                break;
            case TypeOfExpr typeOf:
                Add(children, typeOf.Inner);
                break;
            case InstanceOfExpr instanceOf:
                Add(children, instanceOf.Inner);
                break;
            case AwaitExpr awaited:
                Add(children, awaited.Expression);
                break;
            case MatchExpr match:
                Add(children, match.Scrutinee);
                foreach (var arm in match.Arms)
                {
                    Add(children, arm.Pattern?.ValueExpr);
                    Add(children, arm.Guard);
                    Add(children, arm.Value);
                }
                break;
            case NewExpr creation:
                Add(children, creation.Arguments);
                break;
            case SuperCallExpr call:
                Add(children, call.Arguments);
                break;
        }
    }

    private static void AddFunction(List<Node> children, List<Parameter> parameters, List<Stmt> body, ReturnStmt? returnStmt)
    {
        children.AddRange(parameters);
        children.AddRange(body);
        Add(children, returnStmt);
    }

    private static void Add(List<Node> children, Node? node)
    {
        if (node != null) children.Add(node);
    }

    private static void Add(List<Node> children, List<Expr> expressions)
    {
        foreach (var expression in expressions) Add(children, expression);
    }
}

/// <summary>The parts of a function, however it is declared.</summary>
public sealed record FunctionParts(List<Parameter> Parameters, List<Stmt> Body, ReturnStmt? Return);
