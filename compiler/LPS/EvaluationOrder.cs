using Nebra.Compiler.Codegen;
using Nebra.Diagnostics;
using Nebra.IR;

using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Answers whether an expression can be evaluated at another place of a file without the program
/// noticing: what runs before it, whether it runs at all, what it depends on and what it changes.
/// </summary>
public sealed class EvaluationOrder(AnalysisResult result)
{
    private readonly VariableUsage _usage = new(result.Package, result.Hir);
    private readonly Lazy<KnownValues> _known = new(() => new KnownValues(result));

    /// <summary>
    /// What a statement evaluates before <paramref name="target"/>, one of the expressions in it.
    /// Null when the statement may evaluate it not at all or more than once.
    /// </summary>
    public List<Expr>? EvaluatedBefore(Stmt statement, Expr target)
    {
        var before = new List<Expr>();
        return Parts(statement) is { } parts && Reach(parts, target, before) ? before : null;
    }

    /// <summary>
    /// What a statement standing between two others evaluates, with a write for every variable or
    /// table it assigns. Null for a statement that does more than that, such as one that branches.
    /// </summary>
    public static List<Expr>? Evaluated(Stmt statement)
    {
        return statement switch
        {
            LocalFunctionDecl => [],
            LocalDecl local when !local.Variables.Any(variable => variable.IsClosed) => local.Values,
            ExprStmt expression => [expression.Expression],
            AssignStmt assignment => [.. assignment.Values, .. assignment.Targets.Select(Write)],
            _ => null
        };
    }

    /// <summary>
    /// Whether <paramref name="expression"/> gives the same value wherever and however often it is
    /// evaluated, and evaluating it does nothing else. It may move out of <paramref name="statement"/>
    /// to the place in front of it then, where the checks inside of the statement say nothing yet.
    /// </summary>
    public bool IsSettled(Expr expression, Stmt? statement = null)
    {
        if (!IsConstant(expression)) return false;
        return expression is NameExpr or DotAccessExpr || !HasEffects(expression) && !MayFail(expression, statement);
    }

    /// <summary>Whether <paramref name="expression"/> is made of nothing but values that stay the same.</summary>
    private bool IsConstant(Expr expression)
    {
        return expression switch
        {
            NumberLiteralExpr or StringLiteralExpr or BoolLiteralExpr or NilLiteralExpr => true,
            NameExpr name => name.EnumMember != null || _usage.IsConstant(name.Name),
            DotAccessExpr access => IsEnum(access.Object) || IsStandardValue(access),
            ParenExpr or TypeCastExpr or NonNilAssertExpr or BinaryExpr or UnaryExpr or InterpolatedStringExpr => Children(expression).All(IsConstant),
            _ => false
        };
    }

    /// <summary>
    /// Whether evaluating <paramref name="moved"/> before instead of after <paramref name="others"/>,
    /// or the other way round, makes no difference. When it moves to the place in front of
    /// <paramref name="statement"/>, the checks inside of the statement say nothing yet.
    /// </summary>
    public bool CanSwap(Expr moved, IReadOnlyCollection<Expr> others, Stmt? statement = null)
    {
        if (others.Count == 0) return true;
        if (Of([moved]).ConflictsWith(Of(others))) return false;
        return !(HasEffects(moved) && others.Any(other => MayFail(other))) && !(others.Any(HasEffects) && MayFail(moved, statement));
    }

    /// <summary>Whether <paramref name="expression"/> may give another number of values than one.</summary>
    public bool MayGiveSeveralValues(Expr expression)
    {
        return expression switch
        {
            VarargExpr => true,
            FunctionCallExpr or MethodCallExpr or AwaitExpr or SuperCallExpr => !GivesOneValue(expression.Type) || StartsCoroutine(expression),
            MatchExpr match => match.Arms.Any(arm => MayGiveSeveralValues(arm.Value)),
            TypeCastExpr cast => MayGiveSeveralValues(cast.Inner),
            NonNilAssertExpr assertion => MayGiveSeveralValues(assertion.Inner),
            _ => false
        };
    }

    /// <summary>
    /// Whether <paramref name="expression"/> stands last in a list that takes every value it gives,
    /// such as the arguments of a call.
    /// </summary>
    public static bool TakesEveryValue(IEnumerable<Node> nodes, Expr expression)
    {
        return nodes.Any(node => node switch
        {
            FunctionCallExpr call => IsLast(call.Arguments, expression),
            MethodCallExpr call => IsLast(call.Arguments, expression),
            NewExpr creation => IsLast(creation.Arguments, expression),
            SuperCallExpr call => IsLast(call.Arguments, expression),
            ReturnStmt returned => IsLast(returned.Values, expression),
            GenericForStmt loop => IsLast(loop.Iterators, expression),
            LocalDecl local => local.Variables.Count != local.Values.Count && IsLast(local.Values, expression),
            AssignStmt assignment => assignment.Targets.Count != assignment.Values.Count && IsLast(assignment.Values, expression),
            TableConstructorExpr table => table.Fields.LastOrDefault() is { Kind: TableFieldKind.Positional } field && ReferenceEquals(field.Value, expression),
            TypeCastExpr cast => ReferenceEquals(cast.Inner, expression),
            NonNilAssertExpr assertion => ReferenceEquals(assertion.Inner, expression),
            _ => false
        });
    }

    private static bool IsLast(List<Expr> expressions, Expr expression)
    {
        return expressions.Count > 0 && ReferenceEquals(expressions[^1], expression);
    }

    private bool GivesOneValue(TypID id)
    {
        return result.Types.GetByID(id, out var type) && type switch
        {
            UnionType union => union.Types.All(member => member.Kind != TypeKind.PrimitiveNil && GivesOneValue(member.ID)),
            TupleType or VariadicType or TypeParameterType => false,
            _ => type.Kind is not (TypeKind.PrimitiveNil or TypeKind.PrimitiveAny or TypeKind.PrimitiveNever)
        };
    }

    /// <summary>Whether an async function is called without <c>await</c>, which gives no value whatever its type says.</summary>
    private bool StartsCoroutine(Expr expression)
    {
        return expression switch
        {
            FunctionCallExpr call => result.Types.GetByID(call.Callee.Type, out var type) && type is FunctionType { IsAsync: true },
            MethodCallExpr { Extension: { } extension } => extension.IsAsync,
            MethodCallExpr call => result.Types.GetByID(call.Object.Type, out var type) && MethodsOf(type).Any(methods => methods.GetValueOrDefault(call.MethodName.Name) is { IsAsync: true }),
            _ => false
        };
    }

    private static IEnumerable<Dictionary<string, FunctionType>> MethodsOf(Type type)
    {
        if (type is InterfaceType member) return Type.BaseInterfacesOf(member).Prepend(member).Select(owner => owner.Methods);

        var methods = new List<Dictionary<string, FunctionType>>();
        for (var owner = Type.ClassOf(type); owner != null; owner = owner.BaseClass) methods.Add(owner.Methods);
        return methods;
    }

    private Effects Of(IEnumerable<Expr> expressions) => Effects.Of(expressions, _usage, result.Types);

    /// <summary>Whether evaluating the expression does something besides giving a value.</summary>
    private bool HasEffects(Expr expression)
    {
        return Of([expression]).RunsCode || VariableUsage.OwnNodes(expression).Any(node => node is IncDecExpr);
    }

    /// <summary>
    /// Whether evaluating the expression may stop with an error, in front of <paramref name="statement"/>
    /// when it is taken out of one. Types alone do not rule that out: a value read from a table may
    /// be missing, and a check on the way to the expression narrows what is not known before it.
    /// </summary>
    private bool MayFail(Expr expression, Stmt? statement = null)
    {
        if (statement != null && KnownValues.IsNarrowedOnTheWay(expression, statement)) return true;

        return VariableUsage.OwnNodes(expression).Any(node => node switch
        {
            DotAccessExpr access => !IsEnum(access.Object) && !IsStandardValue(access),
            IndexAccessExpr or IncDecExpr { Target: not NameExpr } => true,
            FunctionCallExpr or MethodCallExpr or NewExpr or SuperCallExpr or AwaitExpr or MatchExpr => true,
            TableConstructorExpr table => table.Fields.Any(field => field.Key is { } key && KindOf(key) == null),
            BinaryExpr binary => binary.Op switch
            {
                BinaryOp.And or BinaryOp.Or or BinaryOp.NilCoalesce or BinaryOp.Eq or BinaryOp.Neq => false,
                BinaryOp.Add or BinaryOp.Sub or BinaryOp.Mul or BinaryOp.Div or BinaryOp.Pow => !AreAll(TypeKind.PrimitiveNumber, binary.Left, binary.Right),
                BinaryOp.Concat => !IsText(binary.Left) || !IsText(binary.Right),
                BinaryOp.Lt or BinaryOp.Lte or BinaryOp.Gt or BinaryOp.Gte =>
                    !AreAll(TypeKind.PrimitiveNumber, binary.Left, binary.Right) && !AreAll(TypeKind.PrimitiveString, binary.Left, binary.Right),
                _ => true
            },
            UnaryExpr { Op: UnaryOp.Negate } negation => !AreAll(TypeKind.PrimitiveNumber, negation.Operand),
            UnaryExpr { Op: not UnaryOp.LogicalNot } => true,
            _ => false
        });
    }

    private bool AreAll(TypeKind kind, params Expr[] expressions) => expressions.All(expression => KindOf(expression) == kind);

    private bool IsText(Expr expression) => KindOf(expression) is TypeKind.PrimitiveString or TypeKind.PrimitiveNumber;

    private TypeKind? KindOf(Expr expression)
    {
        if (expression is DotAccessExpr access && IsStandardValue(access)) return result.Types.GetByID(access.Type, out var type) ? type.Kind : null;
        return _known.Value.KindOf(expression);
    }

    private bool IsEnum(Expr expression) => result.Types.GetByID(expression.Type, out var type) && type is EnumTableType && expression is NameExpr;

    /// <summary>Whether an access reads a member of a standard module, such as <c>math.pi</c>, which no program replaces.</summary>
    private bool IsStandardValue(DotAccessExpr access)
    {
        return access.Object is NameExpr { Name.Name: "math" or "string" or "table" or "utf8" } module && _usage.IsConstant(module.Name)
            && !result.Snapshot.TryGetNode(SymbolOf(module)?.DeclaringNode ?? NodeID.Invalid, out _, out _);
    }

    private Symbol? SymbolOf(NameExpr name) => result.Syms.GetByID(name.Name.Sym, out var symbol) ? symbol : null;

    private static IEnumerable<Expr> Children(Expr expression) => NodeTree.Children(expression).OfType<Expr>();

    /// <summary>An expression with the effect of assigning <paramref name="target"/>.</summary>
    private static Expr Write(Expr target) => new IncDecExpr(NodeID.Invalid, target.Span, target, false, true);

    /// <summary>The expressions a statement evaluates once itself, in order, or null when it is not known to evaluate any.</summary>
    private static List<Expr>? Parts(Stmt statement)
    {
        return statement switch
        {
            ExportStmt export => Parts(export.Declaration),
            LocalDecl local => local.Values,
            ExprStmt expression => [expression.Expression],
            ReturnStmt returned => returned.Values,
            AssignStmt assignment => [.. assignment.Targets.SelectMany(OperandsOf), .. assignment.Values],
            IfStmt branch => [branch.Condition],
            GuardStmt guard => [guard.Condition],
            NumericForStmt loop => loop.Step == null ? [loop.Start, loop.Limit] : [loop.Start, loop.Limit, loop.Step],
            GenericForStmt loop => loop.Iterators,
            MatchStmt match => [match.Scrutinee],
            _ => null
        };
    }

    /// <summary>What is evaluated to know where an assignment to <paramref name="target"/> goes.</summary>
    private static IEnumerable<Expr> OperandsOf(Expr target) => target is NameExpr ? [] : Children(target);

    private bool Reach(List<Expr> parts, Expr target, List<Expr> before)
    {
        foreach (var part in parts)
        {
            if (ReferenceEquals(part, target)) return true;
            if (Contains(part, target)) return Operands(part, target) is { } operands && Reach(operands, target, before);
            before.Add(part);
        }

        return false;
    }

    private static bool Contains(Node node, Expr target)
    {
        return ReferenceEquals(node, target) || NodeTree.Children(node).Any(child => Contains(child, target));
    }

    /// <summary>
    /// What <paramref name="expression"/> evaluates in order, down to the operand holding
    /// <paramref name="target"/>. Null when that operand is not evaluated every time.
    /// </summary>
    private List<Expr>? Operands(Expr expression, Expr target)
    {
        switch (expression)
        {
            case FunctionDefExpr:
            case BinaryExpr { Op: BinaryOp.And or BinaryOp.Or or BinaryOp.NilCoalesce } choice when !Contains(choice.Left, target):
            case FunctionCallExpr call when IsOptional(call) && !Contains(call.Callee, target):
            case MethodCallExpr method when IsOptional(method) && !Contains(method.Object, target):
            case IndexAccessExpr index when IsOptional(index) && !Contains(index.Object, target):
            case MatchExpr match when !Contains(match.Scrutinee, target):
            case IncDecExpr { Target: NameExpr }:
                return null;
            case IncDecExpr incDec:
                return OperandsOf(incDec.Target).ToList();
            case MethodCallExpr method when !HasFixedMethods(method.Object):
                return [method.Object, new DotAccessExpr(NodeID.Invalid, method.Span, method.Object, method.MethodName), .. method.Arguments];
            case InterpolatedStringExpr text:
                return text.Parts.OfType<InterpExprPart>()
                    .Select(part => Contains(part.Expression, target) ? part.Expression : new InterpolatedStringExpr(NodeID.Invalid, part.Span, [part]))
                    .ToList<Expr>();
            default:
                return Children(expression).ToList();
        }
    }

    /// <summary>Whether no argument of a call can replace the method the call looked up on <paramref name="receiver"/> before.</summary>
    private bool HasFixedMethods(Expr receiver)
    {
        return result.Types.GetByID(receiver.Type, out var type)
            && (Type.ClassOf(type) is { IsCompiledFromSource: true } || type.Kind == TypeKind.PrimitiveString);
    }

    /// <summary>Whether a <c>?.</c> or <c>?()</c> before the last step of a chain may skip the rest of it.</summary>
    private static bool IsOptional(Expr expression) => expression switch
    {
        DotAccessExpr access => access.IsOptional || IsOptional(access.Object),
        FunctionCallExpr call => call.IsOptional || IsOptional(call.Callee),
        MethodCallExpr call => IsOptional(call.Object),
        IndexAccessExpr access => IsOptional(access.Object),
        _ => false
    };
}
