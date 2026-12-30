using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>The argument of the <c>reflect.Of</c> being typed, which may name any type.</summary>
    private Expr? _reflected;

    /// <summary>The type of <paramref name="symbol"/> used as a value.</summary>
    private static TypID TypeOfSymbol(PassContext pc, Symbol symbol) =>
        symbol.Type == TypID.Invalid ? pc.Types.PrimAny.ID : NamedValueType(pc, symbol, symbol.Type);

    /// <summary>
    /// The type of the value <paramref name="symbol"/> names, which is declared as <paramref name="type"/>.
    /// The name of an enum is the table with its members, not one of them.
    /// </summary>
    private static TypID NamedValueType(PassContext pc, Symbol symbol, TypID type) =>
        ClassReference.KindOf(symbol) == SymbolKind.Enum && pc.Types.GetByID(type, out var named) && named is EnumType enumeration
            ? pc.Types.TableOf(enumeration).ID
            : type;

    /// <summary>
    /// Reports the name of an interface, a contract or a type parameter used as a value. It is gone
    /// once compiled; only what a declaration says the host provides under that name exists.
    /// </summary>
    private bool ReportsTypeAsValue(PassContext pc, NameExpr name)
    {
        return !ReferenceEquals(name, _reflected) && pc.Pkg!.Syms.GetByID(name.Name.Sym, out var symbol) && !symbol.Flags.HasFlag(SymbolFlags.TypeImport)
            && ReportsTypeAsValue(pc, name.Name, symbol);
    }

    private bool ReportsTypeAsValue(PassContext pc, NameRef name, Symbol symbol)
    {
        if (DescribeTypeOnly(GetType(pc, symbol.Type), ClassReference.KindOf(symbol)) is not { } description) return false;

        pc.Diag.Report(name.Span, DiagnosticCode.ErrTypeUsedAsValue, name.Name, description);
        return true;
    }

    /// <summary>
    /// Reports <paramref name="extended"/> where <paramref name="declaration"/> cannot extend it: an
    /// interface extends other interfaces, and a contract other contracts as well.
    /// </summary>
    private static void CheckExtended(PassContext pc, InterfaceDecl declaration, NameRef extended)
    {
        if (!pc.Pkg!.Syms.GetByID(extended.Sym, out var symbol) || !pc.Types.GetByID(symbol.Type, out var type)) return;

        var kind = ClassReference.KindOf(symbol);
        var given = type switch
        {
            InterfaceType { IsContract: true } => declaration.IsContract ? null : "a contract",
            InterfaceType => null,
            _ when kind == SymbolKind.Class => "a class",
            _ when kind == SymbolKind.Enum => "an enum",
            _ => DescribeTypeOnly(type, kind),
        };
        if (given != null)
            pc.Diag.Report(extended.Span, DiagnosticCode.ErrExtendsNonInterface, extended.Name, given, declaration.IsContract ? "neither a contract nor an interface" : "not an interface");
    }

    /// <summary>What a name is that only exists as a type, in words; <c>null</c> for one that has a value.</summary>
    private static string? DescribeTypeOnly(Type type, SymbolKind kind) => kind switch
    {
        SymbolKind.TypeParam => "a type parameter",
        SymbolKind.Interface when type is InterfaceType { IsIntrinsic: true } => "a type of the compiler",
        SymbolKind.Interface when type is InterfaceType { IsContract: true, Origin: not null } => "a contract",
        SymbolKind.Interface when type is InterfaceType { Origin: not null } => "an interface",
        _ => null,
    };

    /// <summary>
    /// Whether <paramref name="value"/> of type <paramref name="actual"/> fits <paramref name="expected"/>.
    /// The type of the name of a class is that of its instances, so where one is written, it is looked
    /// at as well whether the class itself does. What a test told about a value of a type parameter
    /// does not make another value fit that.
    /// </summary>
    private bool Fits(PassContext pc, TypID expected, TypID actual, Expr? value) =>
        IsTypeAssignable(pc, expected, actual) && (value == null || (!NamesClass(pc, value) || FitsWithClasses(pc, value, expected)) && !OnlyFitsTestedValue(pc, expected, actual, value));

    /// <summary>Whether <paramref name="value"/>, or a part of it that it may be or hold, is the name of a class.</summary>
    private static bool NamesClass(PassContext pc, Expr value) => value switch
    {
        ParenExpr paren => NamesClass(pc, paren.Inner),
        BinaryExpr { Op: BinaryOp.And } both => NamesClass(pc, both.Right),
        BinaryExpr { Op: BinaryOp.Or or BinaryOp.NilCoalesce } either => NamesClass(pc, either.Right) || NamesClass(pc, either.Left),
        MatchExpr match => match.Arms.Exists(arm => NamesClass(pc, arm.Value)),
        TableConstructorExpr table => table.Fields.Exists(field => NamesClass(pc, field.Value)),
        _ => IsClassName(pc, value),
    };

    private bool FitsWithClasses(PassContext pc, Expr value, TypID expected) => IsClassName(pc, value)
        ? TakesClass(pc, expected, value.Type)
        : PartsWithin(pc, value, expected).All(part => part.Part.Type == TypID.Invalid || FitsWithClasses(pc, part.Part, part.Expected));

    /// <summary>
    /// Whether the class <paramref name="given"/> itself may be used where an <paramref name="expected"/>
    /// is, which its instances fit. An interface or a table type only takes it for its static members.
    /// </summary>
    private bool TakesClass(PassContext pc, TypID expected, TypID given)
    {
        var wanted = GetType(pc, Evaluate(pc, expected));
        if (GetType(pc, given) is not ClassType classType) return true;

        return wanted switch
        {
            ClassType => false,
            UnionType union => union.Types.Any(member => IsTypeAssignable(pc, member.ID, given) && TakesClass(pc, member.ID, given)),
            InterfaceType shape => Type.BaseInterfacesOf(shape).Prepend(shape).SelectMany(part => part.Fields.Keys.Concat(part.Methods.Keys)).ToList() is { Count: > 0 } members
                && members.TrueForAll(IsStatic),
            StructType shape => shape.Fields.Where(field => !field.IsMeta).All(field => IsStatic(field.Name.Name) || TakesNil(pc, field.Type.ID)),
            _ => true,
        };

        bool IsStatic(string name) => classType.MembersNamed(name).FirstOrDefault() is { IsStatic: true };
    }

    /// <summary>
    /// Reports an operator applied to the class <paramref name="operand"/> names. The operators of a
    /// class belong to its instances, so the class of type <paramref name="type"/> itself has none.
    /// </summary>
    private bool ReportsOperatorOfClass(PassContext pc, Expr operand, TypID type)
    {
        if (!IsClassName(pc, operand)) return false;

        ReportMismatch(pc, operand, type, type);
        return true;
    }

    /// <summary>The type of <paramref name="value"/> in words, which tells a class from an instance of it.</summary>
    private string GivenName(PassContext pc, Expr? value, TypID type) =>
        value != null && IsClassName(pc, value) ? $"class {TypeName(pc, type)}" : TypeName(pc, type);

    /// <summary>What to write instead of <paramref name="value"/>, which names a class or an enum, for a value of it.</summary>
    private string? NamedTypeHelp(PassContext pc, Expr value, TypID expected, Type actual)
    {
        if (actual is EnumTableType { Enum: var enumeration })
            return enumeration.Members.Count == 0 ? null : $"'{enumeration.Name}' is the enum itself, not a value of it; write one of its members, such as '{enumeration.Name}.{enumeration.Members[0].Name}'";
        if (actual is not ClassType classType || !IsClassName(pc, value) || !IsTypeAssignable(pc, expected, actual.ID)) return null;

        return classType.IsAbstract
            ? $"'{classType.Name}' is the class itself, not an instance of it; create an object of a class extending it"
            : $"'{classType.Name}' is the class itself, not an instance of it; 'new {classType.Name}(...)' creates one";
    }
}
