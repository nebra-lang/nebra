using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using NebraSymbolKind = Nebra.IR.SymbolKind;

namespace Nebra.LPS;

/// <summary>
/// Offers what other project files and installed packages export but the current file has not imported yet. Accepting
/// an item writes the import along with the name. The exports come from the latest workspace
/// snapshot, which may be a few edits old, so completion never waits for the whole workspace, and
/// from the installed packages. Every export is offered whatever has been typed: a client asks
/// once at the start of a word, often before its first letter, and filters that list itself.
/// </summary>
public static class AutoImportCompletion
{
    public static IEnumerable<CompletionItem> Items(AnalysisResult result, WorkspaceSnapshot? exporters, bool typeContext, IReadOnlySet<string> visible)
    {
        return AutoImport.For(result, exporters, name => !visible.Contains(name))
            .Where(import => typeContext ? DependencyExports.IsType(import.Kind) : !import.TypeOnly)
            .Select(Item);
    }

    private static CompletionItem Item(AutoImport import)
    {
        return new CompletionItem
        {
            Label = import.Name,
            Kind = KindOf(import.Kind),
            Detail = $"import from \"{import.Module}\"",
            LabelDetails = new CompletionItemLabelDetails { Description = import.Module },
            SortText = "~" + import.Name,
            AdditionalTextEdits = new TextEditContainer(import.Edit)
        };
    }

    public static CompletionItemKind KindOf(NebraSymbolKind kind)
    {
        return kind switch
        {
            NebraSymbolKind.Function => CompletionItemKind.Function,
            NebraSymbolKind.Enum => CompletionItemKind.Enum,
            NebraSymbolKind.Class => CompletionItemKind.Class,
            NebraSymbolKind.Interface => CompletionItemKind.Interface,
            NebraSymbolKind.TypeParam => CompletionItemKind.TypeParameter,
            _ => CompletionItemKind.Variable
        };
    }
}
