using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>Tells a class from an object of it, which the type of an expression does not.</summary>
internal static class ClassReference
{
    /// <summary>
    /// Whether <paramref name="expression"/> names a class itself: one declared here, one imported by
    /// name or one of a module imported as a whole, as in <c>shapes.Circle</c>.
    /// </summary>
    public static bool IsClass(PackageContext package, Expr expression) => expression switch
    {
        NameExpr name => package.Syms.GetByID(name.Name.Sym, out var symbol) && IsClass(symbol),
        DotAccessExpr member => MemberOfModule(package, member) is { } exported && IsClass(exported),
        ParenExpr inner => IsClass(package, inner.Inner),
        _ => false,
    };

    /// <summary>The export <paramref name="member"/> reads from a module imported as a whole, if it does.</summary>
    public static Symbol? MemberOfModule(PackageContext package, DotAccessExpr? member)
    {
        return member == null ? null : ModuleOf(package, member.Object)?.Members.GetValueOrDefault(member.FieldName.Name);
    }

    /// <summary>The module <paramref name="expression"/> names, if an import bound the name to a whole one.</summary>
    public static ImportedModule? ModuleOf(PackageContext package, Expr expression)
    {
        return expression is NameExpr name && package.Syms.GetByID(name.Name.Sym, out var symbol) ? symbol.Module : null;
    }

    private static bool IsClass(Symbol symbol) => (symbol.ImportedKind ?? symbol.Kind) == SymbolKind.Class;
}
