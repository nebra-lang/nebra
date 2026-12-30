using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>
/// Expands a side-effect import whose path holds a glob, such as <c>import "models/*.neb"</c>,
/// into one import per matching file. <c>*</c> matches within a directory and <c>**</c> across
/// directories. Like any bare path, the glob is tried against the importing file's directory
/// first and the source root of its project or package after it.
/// </summary>
public static class GlobImports
{
    private const string SourceExtension = ".neb";
    private const string DeclarationExtension = ".d.neb";

    /// <summary>Replaces every glob import of <paramref name="file"/> by the imports it stands for.</summary>
    public static void Expand(PreparsedFile file, string sourceRoot, DiagnosticsBag diagnostics, IDAlloc<NodeID> nodes)
    {
        foreach (var import in file.Hir.Body.OfType<ImportStmt>().Where(IsGlob).ToList()) ExpandIn(file.Hir.Body, import);

        foreach (var nested in file.Hir.NestedImports.Where(nested => IsGlob(nested.Import)).ToList())
        {
            file.Hir.NestedImports.Remove(nested);
            file.Hir.NestedImports.AddRange(ExpandIn(nested.Block, nested.Import).Select(import => nested with { Import = import }));
        }

        List<ImportStmt> ExpandIn(List<Stmt> block, ImportStmt import)
        {
            var modules = Modules(import.Module.Name, file.Filename, sourceRoot);
            if (modules.Count == 0) diagnostics.Report(import.Module.Span, DiagnosticCode.WarnGlobImportEmpty, import.Module.Name);

            var expanded = modules.Select(module => Expanded(import, module, nodes)).ToList();
            var index = block.IndexOf(import);
            block.RemoveAt(index);
            block.InsertRange(index, expanded);
            return expanded;
        }
    }

    /// <summary>The modules <paramref name="import"/>, written in the file at <paramref name="importerPath"/>, stands for: those its glob matches, or the one it names.</summary>
    public static IReadOnlyList<string> ModulesOf(ImportStmt import, string importerPath, string sourceRoot) =>
        IsGlob(import) ? Modules(import.Module.Name, importerPath, sourceRoot) : [import.Module.Name];

    private static bool IsGlob(ImportStmt import) => import.Kind == ImportKind.SideEffect && import.Module.Name.Contains('*');

    private static ImportStmt Expanded(ImportStmt import, string module, IDAlloc<NodeID> nodes)
    {
        return new ImportStmt(nodes.Next(), import.Span, ImportKind.SideEffect, new NameRef(module, import.Module.Span))
        {
            ExpandedFrom = import.Module.Name
        };
    }

    /// <summary>The modules <paramref name="glob"/> matches from the first directory where it matches anything, in a stable order.</summary>
    private static List<string> Modules(string glob, string importerPath, string sourceRoot)
    {
        if (!SourcePaths.CanNameFile(glob)) return [];

        var pattern = Normalized(glob);
        var importer = Path.GetFullPath(importerPath);
        string[] directories =
        [
            Path.GetDirectoryName(importer)!,
            sourceRoot
        ];

        foreach (var directory in directories)
        {
            var modules = ModulesBelow(directory, pattern, importer);
            if (modules.Count > 0) return modules;
        }

        return [];
    }

    private static string Normalized(string glob)
    {
        var pattern = glob.Replace('\\', '/');
        if (pattern.StartsWith("./", StringComparison.Ordinal)) pattern = pattern[2..];

        return pattern.EndsWith(SourceExtension, StringComparison.OrdinalIgnoreCase) ? pattern[..^SourceExtension.Length] : pattern;
    }

    private static List<string> ModulesBelow(string directory, string pattern, string importer)
    {
        var root = Path.GetFullPath(Path.Combine(directory, LiteralPrefix(pattern)));
        if (!Directory.Exists(root)) return [];

        return Directory.EnumerateFiles(root, "*" + SourceExtension, SearchOption.AllDirectories)
            .Where(path => IsModule(path, importer))
            .Select(path => ModuleName(directory, path))
            .Where(module => !SourcePaths.IsInstalled(module))
            .Where(module => SidesResolver.Match(pattern, module))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The directories of <paramref name="pattern"/> before its first glob.</summary>
    private static string LiteralPrefix(string pattern)
    {
        var glob = pattern.IndexOf('*');
        var separator = pattern.LastIndexOf('/', glob);
        return separator < 0 ? "" : pattern[..separator];
    }

    private static bool IsModule(string path, string importer)
    {
        if (path.EndsWith(DeclarationExtension, StringComparison.OrdinalIgnoreCase)) return false;
        return !SourcePaths.Comparer.Equals(Path.GetFullPath(path), importer);
    }

    private static string ModuleName(string directory, string path)
    {
        var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
        return relative[..^SourceExtension.Length];
    }
}
