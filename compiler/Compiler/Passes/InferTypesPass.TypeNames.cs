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
        symbol.Type == TypID.Invalid ? pc.Types.PrimAny.ID : pc.Types.GetByID(symbol.Type, out var type) ? ClassReference.ValueTypeOf(pc.Types, symbol, type).ID : symbol.Type;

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
    /// What a test told about a value of a type parameter does not make another value fit that.
    /// </summary>
    private bool Fits(PassContext pc, TypID expected, TypID actual, Expr? value) =>
        IsTypeAssignable(pc, expected, actual) && (value == null || !OnlyFitsTestedValue(pc, expected, actual, value));

    /// <summary>What to write instead of <paramref name="value"/>, which is a class or an enum itself, for a value of it.</summary>
    private string? NamedTypeHelp(PassContext pc, Expr value, TypID expected, Type actual)
    {
        if (actual is EnumTableType { Enum: var enumeration })
            return enumeration.Members.Count == 0 ? null : $"'{enumeration.Name}' is the enum itself, not a value of it; write one of its members, such as '{enumeration.Name}.{enumeration.Members[0].Name}'";
        if (actual is not ClassTableType { Class: var classType } || !IsTypeAssignable(pc, expected, classType.ID)) return null;

        var isName = IsClassName(pc, value);
        var given = isName ? $"'{classType.Name}' is the class itself, not an instance of it" : $"this is the class '{classType.Name}' itself, not an instance of it";
        if (classType.IsAbstract) return $"{given}; create an object of a class extending it";
        return isName ? $"{given}; 'new {classType.Name}(...)' creates one" : Unparen(value) is NameExpr variable ? $"{given}; 'new {variable.Name.Name}(...)' creates one" : given;
    }
}
