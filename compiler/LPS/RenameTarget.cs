using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// The name a rename at a position changes, the symbol it stands for and where that is declared.
/// </summary>
public sealed record RenameTarget(NameRef Name, Symbol Symbol, string DeclaringFile, TextSpan DeclaringSpan)
{
    /// <summary>
    /// The target at a one-based <paramref name="line"/> and <paramref name="col"/>, or null where
    /// nothing can be renamed: outside of names, on <c>self</c>, and on names that something outside
    /// of the project's own sources gives, such as the standard library, a declaration file or an
    /// installed package.
    /// </summary>
    public static RenameTarget? At(AnalysisResult result, int line, int col)
    {
        if (result.Snapshot.IsStale(result.FilePath)) return null;

        var name = NodeFinder.FindNameRef(result.Hir, line, col);
        if (name == null || name.Name == "self" || name.Sym == SymID.Invalid) return null;
        if (!result.Syms.GetByID(name.Sym, out var symbol) || symbol.Flags.HasFlag(SymbolFlags.External)) return null;

        var declaration = DeclarationOf(result, name, symbol);
        return declaration is var (file, span) && IsProjectSource(result, file) ? new RenameTarget(name, symbol, file, span) : null;
    }

    private static (string File, TextSpan Span)? DeclarationOf(AnalysisResult result, NameRef name, Symbol symbol)
    {
        if (result.ImportedDeclarations.TryGetValue(name.Sym, out var imported)) return (imported.FilePath, imported.Span);
        if (!result.NodeRegistry.TryGetValue(symbol.DeclaringNode, out var node)) return null;

        return (result.FileMap.GetValueOrDefault(symbol.DeclaringNode, result.FilePath), node.Span);
    }

    private static bool IsProjectSource(AnalysisResult result, string file)
    {
        return result.Snapshot.SourcePaths.Contains(Path.GetFullPath(file), StringComparer.OrdinalIgnoreCase);
    }
}
