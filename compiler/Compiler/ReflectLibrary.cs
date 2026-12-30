using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>The library <c>reflect</c>, by which code finds the declarations of a build while it runs.</summary>
public static class ReflectLibrary
{
    /// <summary>Whether code of <paramref name="package"/> uses the library, under its name or through <c>_G</c>.</summary>
    public static bool IsUsedBy(IEnumerable<Node> code, PackageContext package) => code.Any(node => node switch
    {
        NameExpr { Name: { Name: "reflect" } name } => name.Sym == SymID.Invalid
            || package.Syms.GetByID(name.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.External),
        DotAccessExpr { FieldName.Name: "reflect", Object: NameExpr { Name.Name: "_G" } } => true,
        StringLiteralExpr { Value: "reflect" } => true,
        _ => false,
    });
}
