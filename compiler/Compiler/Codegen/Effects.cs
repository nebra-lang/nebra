using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// What evaluating an expression depends on and changes, as far as another expression evaluated
/// before instead of after it could tell.
/// </summary>
public sealed class Effects
{
    private readonly HashSet<SymID> _reads = [];
    private readonly HashSet<SymID> _writes = [];

    /// <summary>Whether code outside the expression runs, which may read and change anything it reaches.</summary>
    public bool RunsCode { get; private set; }

    private bool ReadsTables { get; set; }
    /// <summary>Whether a field or element of a table is changed.</summary>
    public bool WritesTables { get; private set; }

    private bool UsesSharedVariables { get; set; }

    public static Effects Of(IEnumerable<Expr> expressions, VariableUsage usage, TypeTable types)
    {
        var effects = new Effects();
        foreach (var expression in expressions) effects.Add(expression, usage, types);
        return effects;
    }

    /// <summary>Whether the order in which two expressions are evaluated can make a difference.</summary>
    public bool ConflictsWith(Effects other)
    {
        return Disturbs(other) || other.Disturbs(this);
    }

    private bool Disturbs(Effects other)
    {
        if (RunsCode && (other.RunsCode || other.ReadsTables || other.WritesTables || other.UsesSharedVariables)) return true;
        if (WritesTables && (other.ReadsTables || other.WritesTables)) return true;
        return _writes.Overlaps(other._reads) || _writes.Overlaps(other._writes);
    }

    private void Add(Expr expression, VariableUsage usage, TypeTable types)
    {
        switch (expression)
        {
            case FunctionDefExpr:
                return;
            case NameExpr { EnumMember: null } name when !usage.IsConstant(name.Name):
                _reads.Add(name.Name.Sym);
                UsesSharedVariables |= usage.IsShared(name.Name);
                break;
            case DotAccessExpr { Extension: not null } or IndexAccessExpr { Extension: not null }:
                RunsCode = true;
                break;
            case DotAccessExpr access when !IsStandardModule(access.Object, usage):
                ReadsTables = true;
                RunsCode |= MayRunCodeOnAccess(access.Object, access.FieldName.Name, types);
                break;
            case IndexAccessExpr access:
                ReadsTables = true;
                RunsCode |= access.UsesIndexOperator || MayRunCodeOnAccess(access.Object, null, types);
                break;
            case FunctionCallExpr or MethodCallExpr or NewExpr or SuperCallExpr or AwaitExpr:
                RunsCode = true;
                break;
            case IncDecExpr { Target: NameExpr target }:
                _writes.Add(target.Name.Sym);
                UsesSharedVariables |= usage.IsShared(target.Name);
                break;
            case IncDecExpr:
                WritesTables = true;
                break;
            case BinaryExpr binary:
                RunsCode |= MayCallOperator(binary, types);
                break;
            case UnaryExpr { Op: not UnaryOp.LogicalNot } unary:
                RunsCode |= unary.Extension != null || !IsPlain(unary.Operand, types);
                ReadsTables |= unary.Op == UnaryOp.Length;
                break;
            case InterpolatedStringExpr text:
                RunsCode |= text.Parts.OfType<InterpExprPart>().Any(part => !IsPlain(part.Expression, types));
                break;
            case TypeCheckExpr or InstanceOfExpr:
                ReadsTables = true;
                break;
        }

        foreach (var child in NodeTree.Children(expression).OfType<Expr>()) Add(child, usage, types);
    }

    private static readonly HashSet<string> StandardModules = ["bit", "bit32", "coroutine", "debug", "io", "math", "os", "string", "table", "utf8"];

    /// <summary>Whether <paramref name="owner"/> is a module such as <c>math</c>, whose functions are not replaced at runtime.</summary>
    private static bool IsStandardModule(Expr owner, VariableUsage usage) =>
        owner is NameExpr name && StandardModules.Contains(name.Name.Name) && usage.IsConstant(name.Name);

    /// <summary>Whether reading a member of <paramref name="owner"/> may run a getter or a metamethod.</summary>
    private static bool MayRunCodeOnAccess(Expr owner, string? member, TypeTable types)
    {
        if (!types.GetByID(owner.Type, out var type)) return true;
        switch (type)
        {
            case ClassType classType:
                for (var current = classType; current != null; current = current.BaseClass)
                {
                    if (!current.IsCompiledFromSource || current.Methods.ContainsKey("__op_index")) return true;
                    if (member == null ? current.Getters.Count > 0 : current.Getters.ContainsKey(member)) return true;
                }
                return false;
            case StructType or TableArrayType or TableMapType or TupleType or EnumType:
                return false;
            default:
                return true;
        }
    }

    private static bool MayCallOperator(BinaryExpr binary, TypeTable types)
    {
        if (binary.Extension != null || binary.IsRange || binary.CallsOperatorDirectly) return true;
        if (binary.Op is BinaryOp.And or BinaryOp.Or or BinaryOp.NilCoalesce) return false;
        if (binary.Op is BinaryOp.Eq or BinaryOp.Neq) return !IsPlain(binary.Left, types) && !IsPlain(binary.Right, types);
        return !IsPlain(binary.Left, types) || !IsPlain(binary.Right, types);
    }

    /// <summary>Whether operators on the value are the ones built into Lua.</summary>
    private static bool IsPlain(Expr expression, TypeTable types) =>
        types.GetByID(expression.Type, out var type) && IsPlain(type);

    private static bool IsPlain(IR.Type type) => type switch
    {
        UnionType union => union.Types.All(IsPlain),
        LiteralType or EnumType or KeyOfType or TableArrayType or TableMapType => true,
        _ => type.Kind is TypeKind.PrimitiveNil or TypeKind.PrimitiveNumber or TypeKind.PrimitiveString or TypeKind.PrimitiveBool
            or TypeKind.Function or TypeKind.PrimitiveFunction,
    };
}
