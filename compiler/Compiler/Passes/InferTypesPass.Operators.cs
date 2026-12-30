using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The <c>..</c> expressions that are an operand of another <c>..</c>. Three values in a row are
    /// joined as text, so <c>"x" .. n .. m</c> holds no range although <c>n .. m</c> is one alone.
    /// </summary>
    private readonly HashSet<Expr> _chainedConcats = new(ReferenceEqualityComparer.Instance);

    private static bool HoldsConcat(BinaryExpr concat) =>
        concat.Left is BinaryExpr { Op: BinaryOp.Concat } || concat.Right is BinaryExpr { Op: BinaryOp.Concat };

    /// <summary>The <c>..</c> expressions a <c>for</c> loops over, as in <c>for i in 1..count do</c>.</summary>
    private readonly HashSet<Expr> _loopedConcats = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Whether <paramref name="bin"/> is a range: it stands between two numbers. A loop cannot run
    /// over text, so there each of them may also be nilable, an enum or a value of unknown type.
    /// </summary>
    private bool IsRange(PassContext pc, BinaryExpr bin, TypID left, TypID right)
    {
        if (bin.Op != BinaryOp.Concat || _chainedConcats.Contains(bin) || HoldsConcat(bin)) return false;
        return IsBound(left) && IsBound(right);

        bool IsBound(TypID type) => _loopedConcats.Contains(bin)
            ? OperandsOf(pc, type).All(operand => operand.Kind is TypeKind.PrimitiveNumber or TypeKind.PrimitiveAny)
            : WithoutLiterals(pc, type) == pc.Types.PrimNumber.ID;
    }

    /// <summary>
    /// Whether the configuration makes the symbol of <paramref name="bin"/> join text and one side is a
    /// string: <c>+</c> unless <c>concat_operator</c> names another one.
    /// </summary>
    private bool IsTextOperator(PassContext pc, BinaryExpr bin, TypID left, TypID right) =>
        bin.Op != BinaryOp.Concat && bin.Op == Codegen.LuaGenerator.ConcatOperator(pc.Config) && (IsText(pc, ValueTypeOf(pc, bin.Left, left)) || IsText(pc, ValueTypeOf(pc, bin.Right, right)));

    /// <summary>
    /// The <paramref name="type"/> of <paramref name="operand"/>, or that of its value where it names a member of an
    /// enum: another member may have a value of another type.
    /// </summary>
    private TypID ValueTypeOf(PassContext pc, Expr operand, TypID type)
    {
        if (Unparen(operand) is DotAccessExpr member && GetType(pc, member.Object.Type) is not EnumTableType) return type;

        return ConstantOf(pc, operand)?.Member?.Value switch
        {
            string => pc.Types.PrimString.ID,
            long or double => pc.Types.PrimNumber.ID,
            _ => type,
        };
    }

    /// <summary>
    /// Marks <paramref name="bin"/> as joining text if it does. Next to a string the other side may be
    /// anything, <c>nil</c> included, as it goes through <c>tostring</c>. Where only a value that may
    /// be <c>nil</c> is the string, nothing tells that text is joined at all.
    /// </summary>
    private bool TryJoinText(PassContext pc, BinaryExpr bin, TypID left, TypID right)
    {
        if (!IsTextOperator(pc, bin, left, right)) return false;

        bin.JoinsText = true;
        (left, right) = (ValueTypeOf(pc, bin.Left, left), ValueTypeOf(pc, bin.Right, right));
        if (!IsCertain(left) && !IsCertain(right)) EnsureNotNil(pc, IsText(pc, left) ? bin.Left.Span : bin.Right.Span, IsText(pc, left) ? left : right);
        return true;

        bool IsCertain(TypID type) => IsText(pc, type) && !IsNullable(pc, type);
    }

    /// <summary>
    /// Whether arithmetic on a value of <paramref name="type"/> may give anything: it is unknown and
    /// may define the operators itself, as the vectors of many hosts do. Where every type has to be
    /// spelled out, it counts as a number.
    /// </summary>
    private static bool MayDefineOperators(PassContext pc, TypID type) => type == pc.Types.PrimAny.ID && pc.Config.Rules.AllowAny;

    /// <summary>The types an operand of <paramref name="type"/> has, with literals and enums as what they are made of, type parameters as their bound, and without <c>nil</c>.</summary>
    private List<Type> OperandsOf(PassContext pc, TypID type)
    {
        return MembersOf(pc, ApparentType(pc, StripNil(pc, type)))
            .SelectMany(member => member switch
            {
                LiteralType literal => [literal.BaseType],
                EnumType enumeration => MembersOf(pc, enumeration.BaseType),
                TypeParameterType { ExtendsBound: { } bound } => OperandsOf(pc, bound),
                _ => [member],
            })
            .ToList();
    }

    /// <summary>
    /// The type of an arithmetic operation: a <c>number</c>, and unknown next to a value of unknown
    /// type, since the operator may be one that value defines. The other operand may be anything then.
    /// </summary>
    private TypID InferArithmetic(PassContext pc, BinaryExpr bin, TypID left, TypID right)
    {
        var number = pc.Types.PrimNumber.ID;
        var any = pc.Types.PrimAny.ID;
        if (left == any && !IsTypeAssignable(pc, number, StripNil(pc, right)) || right == any && !IsTypeAssignable(pc, number, StripNil(pc, left))) return any;

        EnsureNumber(pc, bin, bin.Left, left);
        EnsureNumber(pc, bin, bin.Right, right);
        return MayDefineOperators(pc, left) || MayDefineOperators(pc, right) ? any : number;
    }

    /// <summary>
    /// Checks an operand of <paramref name="bin"/>. One that may be a number or text has no single meaning beside the
    /// symbol that joins text: it is added, as in Lua, and a warning says so.
    /// </summary>
    private void EnsureNumber(PassContext pc, BinaryExpr bin, Expr operand, TypID type)
    {
        type = ValueTypeOf(pc, operand, type);
        if (bin.Op != Codegen.LuaGenerator.ConcatOperator(pc.Config) || !MayBeTextOrNumber(pc, type))
        {
            EnsureAssignable(pc, operand.Span, pc.Types.PrimNumber.ID, type);
            return;
        }

        EnsureNotNil(pc, operand.Span, type);
        pc.Diag.Report(operand.Span, DiagnosticCode.WrnCalculatesWithText, OperatorSymbol(BinaryOpToMetamethod(bin.Op)!), TypeName(pc, type));
    }

    private bool MayBeTextOrNumber(PassContext pc, TypID type)
    {
        var kinds = OperandsOf(pc, type).Select(operand => operand.Kind).ToHashSet();
        return kinds.SetEquals([TypeKind.PrimitiveString, TypeKind.PrimitiveNumber]);
    }

    /// <summary>Checks the operands of <c>&lt;</c> and the like: two numbers or two strings, which Lua cannot compare with each other.</summary>
    private void CheckOrdered(PassContext pc, BinaryExpr bin, TypID left, TypID right)
    {
        EnsureNotNil(pc, bin.Left.Span, left);
        EnsureNotNil(pc, bin.Right.Span, right);
        if (!IsOrdered(left, bin.Left.Span) | !IsOrdered(right, bin.Right.Span)) return;

        var kinds = OperandsOf(pc, left).Select(operand => operand.Kind).Where(kind => kind != TypeKind.PrimitiveAny).Distinct().ToList();
        var others = OperandsOf(pc, right).Select(operand => operand.Kind).Where(kind => kind != TypeKind.PrimitiveAny).Distinct().ToList();
        if (kinds.Count == 1 && others.Count == 1 && kinds[0] != others[0])
            pc.Diag.Report(bin.Right.Span, DiagnosticCode.ErrTypeMismatch, kinds[0] == TypeKind.PrimitiveNumber ? "number" : "string", TypeName(pc, right));

        bool IsOrdered(TypID type, TextSpan span)
        {
            var operands = OperandsOf(pc, type);
            var isOrdered = operands.All(operand => operand.Kind is TypeKind.PrimitiveNumber or TypeKind.PrimitiveAny)
                || operands.All(operand => operand.Kind is TypeKind.PrimitiveString or TypeKind.PrimitiveAny);
            if (!isOrdered) ReportOperand(pc, span, NumberOrString, type, "`<`, `>`, `<=` and `>=` compare two numbers or two strings; find out first which one the value is");
            return isOrdered;
        }
    }

    private const string NumberOrString = "number' or 'string";

    /// <summary>Reports an operand of the type <paramref name="actual"/> where an operator takes one of several types.</summary>
    private void ReportOperand(PassContext pc, TextSpan span, string expected, TypID actual, string help) =>
        pc.Diag.ReportWithHelp(span, DiagnosticCode.ErrTypeMismatch, help, null, expected, TypeName(pc, actual));

    /// <summary>
    /// Warns about <c>==</c> between values that are never equal: a literal the other side cannot be,
    /// such as a misspelled member of a union, members of two enums, or a table and a number. Two values
    /// that may both be <c>nil</c> are equal then, whatever their types are.
    /// </summary>
    private void CheckComparable(PassContext pc, BinaryExpr bin)
    {
        if (LiteralValue.Of(Unparen(bin.Left)) is { } first && LiteralValue.Of(Unparen(bin.Right)) is { } second && first.Kind == second.Kind) return;

        var (left, right) = (ComparedTypes(pc, bin.Left), ComparedTypes(pc, bin.Right));
        if (left == null || right == null) return;
        if (left.Any(one => right.Any(other => CouldBeEqual(pc, one, other)))) return;
        if (!Presence.IsNeverNil(pc.Types, bin.Left, pc.Config.Rules.StrictNil) && !Presence.IsNeverNil(pc.Types, bin.Right, pc.Config.Rules.StrictNil)) return;

        if (left is [EnumType enumeration] && right is [EnumType other])
        {
            pc.Diag.ReportWithHelp(bin.Span, DiagnosticCode.WrnNeverEqual, $"compare with a member of '{enumeration.Name}'", null,
                $"tells nothing: '{enumeration.Name}' and '{other.Name}' are two enums, whose values are equal only by chance");
            return;
        }

        pc.Diag.Report(bin.Span, DiagnosticCode.WrnNeverEqual,
            $"is always {(bin.Op == BinaryOp.Eq ? "false" : "true")}: a value of type '{NameOf(left)}' never equals one of type '{NameOf(right)}'");

        static string NameOf(List<Type> types) => string.Join(" | ", types.Select(FormatTypeName));
    }

    private bool CouldBeEqual(PassContext pc, Type one, Type other) => (one, other) switch
    {
        (EnumType enumeration, LiteralType literal) => HasValue(enumeration, literal.Value),
        (LiteralType literal, EnumType enumeration) => HasValue(enumeration, literal.Value),
        (ClassType { IsCompiledFromSource: true }, ClassType { IsCompiledFromSource: true }) => IsTypeAssignable(pc, one.ID, other.ID) || IsTypeAssignable(pc, other.ID, one.ID),
        _ when !IsPlainValue(one) || !IsPlainValue(other) => LuaTypeNames(one).Intersect(LuaTypeNames(other)).Any(),
        _ => IsTypeAssignable(pc, one.ID, other.ID) || IsTypeAssignable(pc, other.ID, one.ID),
    };

    /// <summary>Whether a member of <paramref name="enumeration"/> has the value <paramref name="literal"/>, or may have it as its value is not declared.</summary>
    private static bool HasValue(EnumType enumeration, LiteralValue literal) => enumeration.Members.Count == 0 || enumeration.Members.Exists(member => member.Value switch
    {
        string text => LiteralValue.Of(text) == literal,
        bool truth => LiteralValue.Of(truth) == literal,
        long number => LiteralValue.Of((double)number) == literal,
        double number => LiteralValue.Of(number) == literal,
        _ => true,
    });

    /// <summary>
    /// The types an operand of <c>==</c> is declared with, regardless of what conditions told about
    /// it since; <c>null</c> when nothing is known about one of them, so equal values cannot be ruled out.
    /// </summary>
    private List<Type>? ComparedTypes(PassContext pc, Expr operand)
    {
        operand = Unparen(operand);
        if (LiteralValue.Of(operand) is { } literal) return [pc.Types.LiteralOf(literal)];

        var members = MembersOf(pc, Evaluate(pc, DeclaredTypeOf(pc, operand))).Where(member => member.Kind != TypeKind.PrimitiveNil).ToList();
        return members.Count > 0 && members.TrueForAll(member => LuaTypeNames(member).Length < AllLuaTypeNames.Length) ? members : null;
    }

    private static bool IsPlainValue(Type type) => type is LiteralType or EnumType
        || type.Kind is TypeKind.PrimitiveString or TypeKind.PrimitiveNumber or TypeKind.PrimitiveBool;

    /// <summary>The type a typed <paramref name="value"/> is declared with, regardless of what conditions told about it since.</summary>
    private TypID DeclaredTypeOf(PassContext pc, Expr value) =>
        GetAccessPath(Unparen(value)) is { } path ? Knowing(_narrowed.Clear(), () => ResolveAccessPathType(pc, path)) : FirstValue(pc, value.Type);

    /// <summary>
    /// What <paramref name="value"/> may be when it is neither <c>nil</c> nor <c>false</c>, as the
    /// left side of <c>or</c> is when it gives the result: <c>cond and a</c> is <c>a</c> then,
    /// whatever <c>cond</c> is. <c>null</c> when it is never truthy.
    /// </summary>
    private TypID? TruthyPartOf(PassContext pc, Expr value)
    {
        switch (Unparen(value))
        {
            case BinaryExpr { Op: BinaryOp.And } both:
                return TruthyPartOf(pc, both.Right);
            case BinaryExpr { Op: BinaryOp.Or } either:
                return TruthyPartOf(pc, either.Left) is not { } left ? TruthyPartOf(pc, either.Right)
                    : TruthyPartOf(pc, either.Right) is { } right ? UnionOfValues(pc, [GetType(pc, left), GetType(pc, right)]) : left;
            default:
                return Split(pc, TruthOr(pc, value, FirstValue(pc, value.Type)), Truthiness(pc)).Passing is { } truthy ? WithoutFalse(pc, truthy) : null;
        }
    }
}
