using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler;

/// <summary>Tells the name of a class, an enum or another type from a value of it.</summary>
internal static class ClassReference
{
    /// <summary>
    /// Whether <paramref name="expression"/> names a class itself: one declared here, one imported by
    /// name or one of a module imported as a whole, as in <c>shapes.Circle</c>.
    /// </summary>
    public static bool IsClass(PackageContext package, Expr expression) => SymbolOf(package, expression) is { } symbol && KindOf(symbol) == SymbolKind.Class;

    /// <summary>The declaration <paramref name="expression"/> names, by itself or as a member of a module imported as a whole.</summary>
    public static Symbol? SymbolOf(PackageContext package, Expr expression) => expression switch
    {
        NameExpr name => package.Syms.GetByID(name.Name.Sym, out var symbol) ? symbol : null,
        DotAccessExpr member => MemberOfModule(package, member),
        ParenExpr inner => SymbolOf(package, inner.Inner),
        _ => null,
    };

    /// <summary>What <paramref name="symbol"/> names, which for an import is what the other module declares.</summary>
    public static SymbolKind KindOf(Symbol symbol) => symbol.ImportedKind ?? symbol.Kind;

    /// <summary>
    /// The type of the value <paramref name="symbol"/> names, which is declared as <paramref name="type"/>. The name of
    /// an enum is the table with its members, not one of them, and that of a class the class, not an object of it.
    /// </summary>
    public static Type ValueTypeOf(TypeTable types, Symbol symbol, Type type) => (KindOf(symbol), type) switch
    {
        (SymbolKind.Enum, EnumType enumeration) => types.TableOf(enumeration),
        (SymbolKind.Class, ClassType classType) => types.TableOf(classType),
        _ => type,
    };

    /// <summary>The export <paramref name="member"/> reads from a module imported as a whole, if it does.</summary>
    public static Symbol? MemberOfModule(PackageContext package, DotAccessExpr? member)
    {
        return member == null ? null : ModuleOf(package, member.Object)?.Members.GetValueOrDefault(member.FieldName.Name);
    }

    /// <summary>
    /// The overloads of the function <paramref name="member"/> reads from a module imported as a whole, a single symbol
    /// for any other export.
    /// </summary>
    public static List<Symbol> OverloadsOfExport(PackageContext package, DotAccessExpr member)
    {
        if (ModuleOf(package, member.Object) is not { } module || !module.Members.TryGetValue(member.FieldName.Name, out var exported)) return [];

        var declaring = module.Exports.Package;
        return declaring.Scopes.LookupInScope(exported.Owner, exported.Name)
            .Select(overload => declaring.Syms.GetByID(overload, out var symbol) ? symbol : null)
            .OfType<Symbol>().ToList();
    }

    /// <summary>The module <paramref name="expression"/> names, if an import bound the name to a whole one.</summary>
    public static ImportedModule? ModuleOf(PackageContext package, Expr expression)
    {
        return expression is NameExpr name && package.Syms.GetByID(name.Name.Sym, out var symbol) ? symbol.Module : null;
    }
}
