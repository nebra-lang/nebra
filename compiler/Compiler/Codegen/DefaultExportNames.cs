using System.Runtime.CompilerServices;
using Nebra.Compiler.Passes;
using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// The names a module exports the default methods of its interfaces by, for classes elsewhere that
/// cannot hold a copy of their bodies, such as <c>__default_Named_describe</c>. Overloads after the
/// first are numbered. So is a name something else has: a default of another interface, as
/// <c>A.b_c</c> and <c>A_b.c</c> read the same, or an export of the program.
/// </summary>
internal static class DefaultExportNames
{
    private static readonly ConditionalWeakTable<IRScript, Dictionary<InterfaceMethodNode, string>> Known = new();

    /// <summary>The name <paramref name="file"/> exports the default <paramref name="method"/> of one of its interfaces by.</summary>
    public static string Of(PreparsedFile file, InterfaceMethodNode method) => Known.GetValue(file.Hir, NamesIn)[method];

    private static Dictionary<InterfaceMethodNode, string> NamesIn(IRScript script)
    {
        var taken = script.Body.SelectMany(ExportedBy).ToHashSet(StringComparer.Ordinal);
        var names = new Dictionary<InterfaceMethodNode, string>(ReferenceEqualityComparer.Instance);
        foreach (var declaration in script.Body.Select(statement => (statement as ExportStmt)?.Declaration ?? statement).OfType<InterfaceDecl>())
        {
            foreach (var overloads in declaration.Methods.GroupBy(method => method.Name.Name, StringComparer.Ordinal))
            {
                foreach (var (position, method) in overloads.Index().Where(overload => overload.Item.IsDefault))
                {
                    var name = $"__default_{declaration.Name.Name}_{method.Name.Name}" + (position > 0 ? $"_{position + 1}" : "");
                    var unused = name;
                    for (var number = 2; !taken.Add(unused); number++) unused = $"{name}_{number}";
                    names[method] = unused;
                }
            }
        }

        return names;
    }

    private static IEnumerable<string> ExportedBy(Stmt statement) => statement switch
    {
        ExportStmt { Declaration: { } declaration } => ResolveImportsPass.DeclaredNames(declaration).Select(name => name.Name),
        ImportStmt { IsReExport: true } reExport => reExport.Specifiers.Select(specifier => (specifier.Alias ?? specifier.Name).Name),
        _ => [],
    };
}
