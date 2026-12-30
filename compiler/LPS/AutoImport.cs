using Nebra.Compiler;
using Nebra.Compiler.Passes;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using NebraSymbolKind = Nebra.IR.SymbolKind;

namespace Nebra.LPS;

/// <summary>A name a file can import, with the module it comes from and the edit that adds the import.</summary>
public sealed record AutoImport(string Name, NebraSymbolKind Kind, string Module, bool TypeOnly, TextEdit Edit)
{
    /// <summary>
    /// Everything <paramref name="result"/> can import but does not yet: what the other files of the
    /// project in <paramref name="exporters"/> export, what declared modules do and what the installed
    /// packages do. Only the names <paramref name="isWanted"/> accepts are looked at any further.
    /// </summary>
    public static IEnumerable<AutoImport> For(AnalysisResult result, WorkspaceSnapshot? exporters, Func<string, bool> isWanted)
    {
        var modules = DeclaredModules.Exports(exporters ?? result.Snapshot).Concat(DependencyExports.Of(result.Snapshot.Config))
            .Where(export => isWanted(export.Name))
            .DistinctBy(export => (export.Module, export.Name))
            .Select(export => (Export: export, Edit: ImportEdits.AddImport(result, export)))
            .Where(import => import.Edit != null)
            .Select(import => new AutoImport(import.Export.Name, import.Export.Kind, import.Export.Module, import.Export.TypeOnly, import.Edit!));

        return (exporters == null ? [] : OfProject(result, exporters, isWanted)).Concat(modules);
    }

    private static IEnumerable<AutoImport> OfProject(AnalysisResult result, WorkspaceSnapshot exporters, Func<string, bool> isWanted)
    {
        var sourceRoot = ImportEdits.SourceRoot(result);
        foreach (var exporter in exporters.ProjectResults())
        {
            if (string.Equals(exporter.FilePath, result.FilePath, SourcePaths.Comparison)) continue;

            foreach (var symbol in Exports(exporter).Where(export => isWanted(export.Name)))
            {
                if (ImportEdits.AddImport(result, symbol.Name, exporter.FilePath) is not { } edit) continue;

                yield return new AutoImport(symbol.Name, symbol.Kind, ImportEdits.ModuleSpecifier(result.FilePath, exporter.FilePath, sourceRoot), false, edit);
            }
        }
    }

    /// <summary>
    /// The names <paramref name="file"/> marks with <c>export</c>. A name it only passes on from
    /// another file of the project is imported from there, unless it gets a new name here.
    /// </summary>
    private static IEnumerable<(string Name, NebraSymbolKind Kind)> Exports(AnalysisResult file)
    {
        if (!file.Hir.Body.Any(statement => statement is ExportStmt or ImportStmt { IsReExport: true })) yield break;

        var snapshot = file.Snapshot;
        foreach (var (name, id) in ResolveImportsPass.ExportsOf(file.Package, file.File, null, null)!.Symbols)
        {
            var origin = snapshot.Origin(id);
            if (!snapshot.TryGetSymbol(origin, out var symbol)) continue;
            if (origin != id && symbol.Name == name && snapshot.IsProjectFile(snapshot.FileDeclaring(origin))) continue;

            yield return (name, symbol.Kind);
        }
    }
}
