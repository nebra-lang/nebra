using Nebra.Compiler.Passes;
using Nebra.IR;
using Nebra.PackageManager;

namespace Nebra.LPS;

/// <summary>
/// The modules the declaration files of a program describe with <c>declare module</c>: those of its
/// installed packages, of the directories in <c>globals</c> and of its own sources. The compiler reads
/// them whether they are imported or not, and an import finds them by the name in the block.
/// </summary>
public static class DeclaredModules
{
    /// <summary>The name of every declared module.</summary>
    public static IEnumerable<string> Names(WorkspaceSnapshot snapshot)
    {
        return snapshot.CompiledResults().SelectMany(Blocks).Select(block => block.ModuleName.Name).Distinct(StringComparer.Ordinal);
    }

    /// <summary>What the declared modules export. A module of a package with a <c>runtime_global</c> only has types to import.</summary>
    public static IEnumerable<ImportableExport> Exports(WorkspaceSnapshot snapshot)
    {
        var packages = InstalledPackages.Discover(snapshot.Config.ProjectRoot);
        return snapshot.CompiledResults().SelectMany(file => Exports(file, packages)).DistinctBy(export => (export.Module, export.Name));
    }

    /// <summary>The export <paramref name="name"/> of a module that the file at <paramref name="path"/> declares.</summary>
    public static ImportableExport? Find(WorkspaceSnapshot snapshot, string name, string path)
    {
        return snapshot.GetResult(path) is { } file
            ? Exports(file, InstalledPackages.Discover(snapshot.Config.ProjectRoot)).FirstOrDefault(export => export.Name == name)
            : null;
    }

    private static IEnumerable<ImportableExport> Exports(AnalysisResult file, IReadOnlyList<InstalledPackage> packages)
    {
        var typeOnly = Blocks(file).Any() && packages.Any(package => HidesModules(package, file.FilePath));
        foreach (var module in Blocks(file).DistinctBy(block => block.ModuleName.Name))
        {
            if (ResolveImportsPass.ExportsOf(file.Package, file.File, module, null) is not { } exports) continue;

            foreach (var (name, id) in exports.Symbols)
            {
                if (!file.Snapshot.TryGetSymbol(file.Snapshot.Origin(id), out var symbol)) continue;
                if (typeOnly && !DependencyExports.IsType(symbol.Kind)) continue;

                yield return new ImportableExport(name, symbol.Kind, module.ModuleName.Name, typeOnly);
            }
        }
    }

    private static IEnumerable<DeclareModuleDecl> Blocks(AnalysisResult file) => file.Hir.Body.OfType<DeclareModuleDecl>();

    /// <summary>Whether <paramref name="package"/> holds the file and offers its values through a global instead of its modules.</summary>
    private static bool HidesModules(InstalledPackage package, string path)
    {
        if (string.IsNullOrWhiteSpace(package.Manifest?.RuntimeGlobal) || !package.Holds(path)) return false;

        var sourceRoot = Path.GetFullPath(Path.Combine(package.RootPath, package.Manifest.Source));
        return Path.GetDirectoryName(path) != sourceRoot || Path.GetFileName(path) != "init.d.neb";
    }
}
