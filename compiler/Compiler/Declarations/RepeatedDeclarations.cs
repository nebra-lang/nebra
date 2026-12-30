using Nebra.Compiler.Passes;
using Nebra.IR;
using Nebra.PackageManager;

namespace Nebra.Compiler.Declarations;

/// <summary>
/// The declarations generated for a package are complete by themselves: they repeat what its exports
/// use of the declaration files the package was built with, such as the classes of a host. A project
/// that has these files as well, from the package or on its own, would know everything twice.
/// </summary>
internal static class RepeatedDeclarations
{
    /// <summary>
    /// Drops from the generated declarations of the installed packages what a file written by hand
    /// declares, or the generated declarations of a package before. Interfaces stay, as they merge.
    /// </summary>
    public static void Drop(PassContext context)
    {
        var packages = InstalledPackages.Of(context.Cache, context.Config);
        if (packages.Count == 0) return;

        var files = context.Pkgs.SelectMany(package => package.Files)
            .Where(file => file is { IsDeclarationFile: true, Filename: not null } && !file.Filename.StartsWith(ResolveLibsPass.EmbeddedRoot, StringComparison.Ordinal))
            .Where(file => !file.Hir.Body.Any(statement => statement is ExportStmt))
            .ToLookup(file => packages.Any(package => package.IsGeneratedDeclaration(file.Filename!)));
        var known = files[false].SelectMany(NamesIn).ToHashSet();
        foreach (var file in files[true])
        {
            file.Hir.Body.RemoveAll(statement => statement is Decl declaration and not DeclareModuleDecl && IsRepeated(known, "", declaration));
            foreach (var module in file.Hir.Body.OfType<DeclareModuleDecl>())
            {
                module.Members.RemoveAll(member => IsRepeated(known, module.ModuleName.Name, member));
                module.Hidden.IntersectWith(module.Members);
            }

            known.UnionWith(NamesIn(file));
        }
    }

    private static bool IsRepeated(HashSet<(string Module, string Name)> known, string module, Decl declaration)
    {
        return declaration is not InterfaceDecl && ResolveImportsPass.DeclaredNames(declaration).Any(name => known.Contains((module, name.Name)));
    }

    /// <summary>What <paramref name="file"/> declares, with the module it belongs to; a global belongs to none.</summary>
    private static IEnumerable<(string Module, string Name)> NamesIn(PreparsedFile file)
    {
        var globals = file.Hir.Body.OfType<Decl>().Where(declaration => declaration is not DeclareModuleDecl).Select(declaration => (Module: "", Declaration: declaration));
        var members = file.Hir.Body.OfType<DeclareModuleDecl>().SelectMany(module => module.Members, (module, member) => (Module: module.ModuleName.Name, Declaration: member));
        return globals.Concat(members).SelectMany(entry => ResolveImportsPass.DeclaredNames(entry.Declaration), (entry, name) => (entry.Module, name.Name));
    }
}
