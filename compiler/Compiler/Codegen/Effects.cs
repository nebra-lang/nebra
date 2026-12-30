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

    /// <summary>
    /// Whether a table is used that could have a metatable its type does not tell of, such as an object
    /// with a getter behind a struct type. Such code is only looked out for where a variable it can
    /// reach changes in the same statement.
    /// </summary>
    private bool MayRunHiddenCode { get; set; }

    private bool ReadsTables { get; set; }

    /// <summary>Whether a field or element of a table is changed.</summary>
    public bool WritesTables { get; private set; }

    private bool UsesSharedVariables { get; set; }

    private bool WritesSharedVariables { get; set; }

    /// <summary>The effects of <paramref name="expressions"/>, whose values code of the program takes on if <paramref name="runsCode"/>.</summary>
    public static Effects Of(IEnumerable<Expr> expressions, VariableUsage usage, TypeTable types, bool runsCode = false)
    {
        var effects = new Effects { RunsCode = runsCode };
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
        if (WritesSharedVariables && other.MayRunHiddenCode) return true;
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
            case DotAccessExpr { Extension: not null } or IndexAccessExpr { Extension: not null } or IndexAccessExpr { Setter: not null }:
                RunsCode = true;
                break;
            case DotAccessExpr access when !IsStandardModule(access.Object, usage):
                ReadsTables = true;
                RunsCode |= MayRunCodeOnAccess(access.Object, access.FieldName.Name, types);
                MayRunHiddenCode = true;
                break;
            case IndexAccessExpr access:
                ReadsTables = true;
                RunsCode |= access.UsesIndexOperator || MayRunCodeOnAccess(access.Object, null, types);
                MayRunHiddenCode = true;
                break;
            case FunctionCallExpr or MethodCallExpr or NewExpr or SuperCallExpr or AwaitExpr:
                RunsCode = true;
                break;
            case IncDecExpr { Target: NameExpr target }:
                _writes.Add(target.Name.Sym);
                UsesSharedVariables |= usage.IsShared(target.Name);
                WritesSharedVariables |= usage.IsShared(target.Name);
                break;
            case IncDecExpr step:
                WritesTables = true;
                RunsCode |= step.Target is DotAccessExpr written && CallsSetter(written, types);
                break;
            case BinaryExpr { Op: not (BinaryOp.And or BinaryOp.Or or BinaryOp.NilCoalesce) } binary:
                RunsCode |= MayCallOperator(binary, types);
                MayRunHiddenCode |= IsTable(binary.Left, types) || IsTable(binary.Right, types);
                break;
            case UnaryExpr { Op: not UnaryOp.LogicalNot } unary:
                RunsCode |= unary.Extension != null || !IsPlain(unary.Operand, types);
                MayRunHiddenCode |= IsTable(unary.Operand, types);
                ReadsTables |= unary.Op == UnaryOp.Length;
                break;
            case InterpolatedStringExpr text:
                RunsCode |= text.Parts.OfType<InterpExprPart>().Any(part => MayHaveToString(part.Expression, types));
                break;
            case TypeCheckExpr check:
                ReadsTables = true;
                MayRunHiddenCode |= types.GetByID(check.TargetType.ResolvedType, out var tested) && tested is InterfaceType { IsContract: true };
                break;
            case InstanceOfExpr:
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
        switch (IR.Type.ClassOf(type) ?? type)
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

    private static bool CallsSetter(DotAccessExpr target, TypeTable types) =>
        types.GetByID(target.Object.Type, out var type) && type is ClassType classType
        && IR.Type.ClassChainOf(classType).Any(current => current.Setters.ContainsKey(target.FieldName.Name));

    private static bool MayCallOperator(BinaryExpr binary, TypeTable types)
    {
        if (binary.Extension != null || binary.IsRange || binary.CallsOperatorDirectly) return true;
        if (binary.Op is BinaryOp.Eq or BinaryOp.Neq) return !IsPlain(binary.Left, types) && !IsPlain(binary.Right, types);
        return !IsPlain(binary.Left, types) || !IsPlain(binary.Right, types);
    }

    /// <summary>Whether <c>tostring</c> may call the <c>__tostring</c> of the value.</summary>
    public static bool MayHaveToString(Expr expression, TypeTable types) => !IsPlain(expression, types) || IsTable(expression, types);

    /// <summary>Whether operators on the value are the ones built into Lua.</summary>
    private static bool IsPlain(Expr expression, TypeTable types) =>
        types.GetByID(expression.Type, out var type) && IsPlain(type);

    /// <summary>Whether the value is a list or a map, which have operators only where a metatable gives them some.</summary>
    private static bool IsTable(Expr expression, TypeTable types) =>
        types.GetByID(expression.Type, out var type) && type is TableArrayType or TableMapType;

    private static bool IsPlain(IR.Type type) => type switch
    {
        UnionType union => union.Types.All(IsPlain),
        LiteralType or EnumType or KeyOfType or TableArrayType or TableMapType => true,
        _ => type.Kind is TypeKind.PrimitiveNil or TypeKind.PrimitiveNumber or TypeKind.PrimitiveString or TypeKind.PrimitiveBool
            or TypeKind.Function or TypeKind.PrimitiveFunction,
    };
}
