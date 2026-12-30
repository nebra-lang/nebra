using Nebra.Compiler.Annotations;
using Nebra.Compiler.Passes;
using Nebra.IR;

namespace Nebra.Compiler.Declarations;

/// <summary>
/// A generated declaration repeats a type another package keeps to itself when an export mentions it.
/// In a project that has the other package loaded, or a second repetition, all of them are one type,
/// so a value of it from one package fits a parameter of the other.
/// </summary>
internal static class CopiedTypes
{
    /// <summary>A name whose declaration was dropped, and the symbol of the type it stands for.</summary>
    internal readonly record struct Copy(PackageContext Target, SymID Name, PackageContext Source, SymID Original);

    private sealed record Declared(PackageContext Package, DeclareModuleDecl Module, Decl Type, NameRef Name);

    /// <summary>Drops the repetitions of types that are declared elsewhere in the build.</summary>
    public static List<Copy> Replace(PassContext context)
    {
        var declared = context.Pkgs
            .SelectMany(package => package.Files.SelectMany(file => file.Hir.Body).OfType<DeclareModuleDecl>().Select(module => (package, module)))
            .SelectMany(entry => entry.module.Hidden.Select(type => (entry.package, entry.module, type, name: DeclarationGenerator.NameOf(type), origin: OriginOf(type))))
            .Where(entry => entry is { name: not null, origin: not null })
            .Select(entry => (Copy: new Declared(entry.package, entry.module, entry.type, entry.name!), Origin: entry.origin!))
            .ToList();
        if (declared.Count == 0) return [];

        var originals = Originals(context, declared.Select(entry => entry.Origin).ToHashSet(StringComparer.Ordinal));
        var copies = new List<Copy>();
        foreach (var (copy, origin) in declared)
        {
            if (originals.TryAdd((origin, copy.Name.Name), (copy.Package, copy.Name.Sym))) continue;

            var (package, symbol) = originals[(origin, copy.Name.Name)];
            copies.Add(new Copy(copy.Package, copy.Name.Sym, package, symbol));
            copy.Module.Members.Remove(copy.Type);
            copy.Module.Hidden.Remove(copy.Type);
        }

        return copies;
    }

    private static Dictionary<(string Module, string Name), (PackageContext Package, SymID Symbol)> Originals(PassContext context, HashSet<string> modules)
    {
        var names = new ModuleNames(context);
        var originals = new Dictionary<(string, string), (PackageContext, SymID)>();
        foreach (var package in context.Pkgs)
        {
            foreach (var file in package.Files)
            {
                foreach (var module in file.Hir.Body.OfType<DeclareModuleDecl>().Where(module => modules.Contains(module.ModuleName.Name)))
                    Add(package, module.ModuleName.Name, module.Members.Where(member => OriginOf(member) == null));

                if (string.IsNullOrEmpty(file.Filename) || file.IsDeclarationFile || names.Of(file.Filename) is not { } name || !modules.Contains(name)) continue;
                Add(package, name, file.Hir.Body.Select(statement => (statement as ExportStmt)?.Declaration ?? statement as Decl).OfType<Decl>());
            }
        }

        return originals;

        void Add(PackageContext package, string module, IEnumerable<Decl> declarations)
        {
            foreach (var name in declarations.Select(DeclarationGenerator.NameOf).OfType<NameRef>()) originals.TryAdd((module, name.Name), (package, name.Sym));
        }
    }

    private static string? OriginOf(Decl type) => type switch
    {
        ClassDecl declared => BuiltinAnnotations.ExtractCompiled(declared.Annotations, BuiltinAnnotations.Origin),
        InterfaceDecl declared => BuiltinAnnotations.ExtractCompiled(declared.Annotations, BuiltinAnnotations.Origin),
        EnumDecl declared => BuiltinAnnotations.ExtractCompiled(declared.Annotations, BuiltinAnnotations.Origin),
        _ => null,
    };
}
