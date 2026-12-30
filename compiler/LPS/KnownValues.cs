using Nebra.Compiler.Codegen;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// Tells which values are known to be a number or a text whatever happens at runtime, for code that
/// moves away from the check protecting it. Types promise more than that: an element or a field
/// typed <c>number</c> may be missing, and so may the result of a call.
/// </summary>
internal sealed class KnownValues
{
    private readonly AnalysisResult _result;
    private readonly HashSet<SymID> _tested = [];
    private readonly ILookup<SymID, Expr?> _assigned;
    private readonly Dictionary<SymID, bool> _certain = [];

    public KnownValues(AnalysisResult result)
    {
        _result = result;

        var nodes = NodeTree.Index(result.Hir).Values;
        foreach (var node in nodes) _tested.UnionWith(TestedBy(node));
        _assigned = nodes.OfType<AssignStmt>()
            .SelectMany(assignment => assignment.Targets.Select((target, index) => (Target: target as NameExpr, Value: assignment.Values.ElementAtOrDefault(index))))
            .Where(pair => pair.Target != null)
            .ToLookup(pair => pair.Target!.Name.Sym, pair => pair.Value);
    }

    /// <summary>The kind of value <paramref name="expression"/> gives for certain when it gives one, or null when only its type says so.</summary>
    public TypeKind? KindOf(Expr expression)
    {
        return expression switch
        {
            NumberLiteralExpr or StringLiteralExpr or BoolLiteralExpr or InterpolatedStringExpr or UnaryExpr => TypeKindOf(expression.Type),
            ParenExpr paren => KindOf(paren.Inner),
            TypeCastExpr cast => KindOf(cast.Inner),
            NonNilAssertExpr assertion => KindOf(assertion.Inner),
            BinaryExpr { Op: BinaryOp.And } choice => IsCertain(choice.Left) && IsCertain(choice.Right) ? TypeKindOf(choice.Type) : null,
            BinaryExpr { Op: BinaryOp.Or or BinaryOp.NilCoalesce } choice => IsCertain(choice.Right) ? TypeKindOf(choice.Type) : null,
            BinaryExpr => TypeKindOf(expression.Type),
            NameExpr { EnumMember: null } name => IsKept(name) ? TypeKindOf(name.Type) : null,
            _ => null
        };
    }

    /// <summary>
    /// Whether <paramref name="moved"/> knows more about a variable than what is known where
    /// <paramref name="statement"/> starts, since the statement checks it on the way.
    /// </summary>
    public static bool IsNarrowedOnTheWay(Expr moved, Stmt statement)
    {
        var first = FirstUses(statement);
        return FirstUses(moved).Any(use => first.TryGetValue(use.Key, out var earlier) && earlier.Type != use.Value.Type);
    }

    private static Dictionary<SymID, NameExpr> FirstUses(Node node)
    {
        return NodeTree.Index(node).Values.OfType<NameExpr>()
            .GroupBy(name => name.Name.Sym)
            .ToDictionary(uses => uses.Key, uses => uses.MinBy(use => (use.Span.StartLn, use.Span.StartCol))!);
    }

    /// <summary>
    /// Whether the variable holds what its type says. One that is checked although its type leaves
    /// nothing to check may hold something else, and a type a check gave it is right behind it.
    /// </summary>
    private bool IsKept(NameExpr name)
    {
        var id = name.Name.Sym;
        if (!_result.Syms.GetByID(id, out var symbol) || !_assigned[id].All(IsCertain)) return false;
        return TypeKindOf(symbol.Type) != TypeKindOf(name.Type) || !_tested.Contains(id) && IsCertain(id);
    }

    private bool IsCertain(SymID id)
    {
        if (_certain.TryGetValue(id, out var known)) return known;

        _certain[id] = true;
        return _certain[id] = _assigned[id].All(IsCertain) && StartsCertain(id);
    }

    /// <summary>Whether the variable gets a value of its type where it is declared.</summary>
    private bool StartsCertain(SymID id)
    {
        if (!_result.Snapshot.TryGetSymbol(id, out var symbol) || !_result.Snapshot.TryGetNode(symbol.DeclaringNode, out var node, out _)) return false;

        return node switch
        {
            Parameter parameter => !parameter.IsVararg && (parameter.TypeAnnotation != null || parameter.DefaultValue != null),
            NumericForStmt => true,
            GenericForStmt loop => loop.RunsOverRange || loop.VarNames[0].Sym == id || loop.Iterators is [FunctionCallExpr { Callee: NameExpr { Name.Name: "pairs" or "ipairs" } }],
            LocalDecl local => IsCertain(local.Values.ElementAtOrDefault(local.Variables.FindIndex(variable => variable.Name.Sym == id))),
            ImportStmt when symbol.ImportedFrom != SymID.Invalid => IsCertain(symbol.ImportedFrom),
            MatchStmt match => match.Arms.Any(arm => arm.Pattern is { TypeRef: not null, Binding: { } binding } && binding.Sym == id),
            MatchExpr match => match.Arms.Any(arm => arm.Pattern is { TypeRef: not null, Binding: { } binding } && binding.Sym == id),
            _ => false
        };
    }

    private bool IsCertain(Expr? value)
    {
        return value switch
        {
            null or MissingExpr or VarargExpr or DotAccessExpr or IndexAccessExpr or FunctionCallExpr or MethodCallExpr or AwaitExpr or MatchExpr => false,
            ParenExpr paren => IsCertain(paren.Inner),
            TypeCastExpr cast => IsCertain(cast.Inner),
            NonNilAssertExpr assertion => IsCertain(assertion.Inner),
            BinaryExpr { Op: BinaryOp.And } choice => IsCertain(choice.Left) && IsCertain(choice.Right),
            BinaryExpr { Op: BinaryOp.Or or BinaryOp.NilCoalesce } choice => IsCertain(choice.Right),
            NameExpr { EnumMember: null } name => IsKept(name),
            _ => true
        };
    }

    private TypeKind? TypeKindOf(TypID id)
    {
        if (!_result.Types.GetByID(id, out var type)) return null;
        return type is LiteralType literal ? literal.BaseType.Kind : type.Kind;
    }

    /// <summary>The variables <paramref name="node"/> checks for being nil or for their type.</summary>
    private static IEnumerable<SymID> TestedBy(Node node)
    {
        return (node switch
        {
            BinaryExpr { Op: BinaryOp.And or BinaryOp.Or or BinaryOp.NilCoalesce } choice => [choice.Left, choice.Right],
            BinaryExpr { Op: BinaryOp.Eq or BinaryOp.Neq, Right: NilLiteralExpr } comparison => [comparison.Left],
            BinaryExpr { Op: BinaryOp.Eq or BinaryOp.Neq, Left: NilLiteralExpr } comparison => [comparison.Right],
            UnaryExpr { Op: UnaryOp.LogicalNot } negation => [negation.Operand],
            IfStmt branch => [branch.Condition, .. branch.ElseIfs.Select(clause => clause.Condition)],
            WhileStmt loop => [loop.Condition],
            RepeatStmt loop => [loop.Condition],
            GuardStmt guard => [guard.Condition],
            MatchStmt match => [match.Scrutinee, .. match.Arms.Select(arm => arm.Guard)],
            MatchExpr match => [match.Scrutinee, .. match.Arms.Select(arm => arm.Guard)],
            TypeCheckExpr check => [check.Inner],
            TypeOfExpr check => [check.Inner],
            NonNilAssertExpr assertion => [assertion.Inner],
            FunctionCallExpr { Callee: NameExpr { Name.Name: "type" or "assert" }, Arguments: [var subject, ..] } => [subject],
            _ => Enumerable.Empty<Expr?>()
        }).Select(Unwrapped).OfType<NameExpr>().Select(name => name.Name.Sym);
    }

    private static Expr? Unwrapped(Expr? expression) => expression is ParenExpr paren ? Unwrapped(paren.Inner) : expression;
}
