using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Handlers;

/// <summary>
/// Marks every occurrence in the open file of the symbol or member under the cursor, telling
/// writes - its declaration and assignments to it - from reads.
/// </summary>
public sealed class DocumentHighlightHandler(NebraWorkspace workspace) : DocumentHighlightHandlerBase
{
    public override async Task<DocumentHighlightContainer?> Handle(DocumentHighlightParams request, CancellationToken ct)
    {
        var result = await workspace.GetResultAsync(request.TextDocument.Uri.ToString(), ct);
        if (result == null) return null;

        var occurrences = result.Snapshot.Occurrences;
        var occurrence = occurrences.At(result, request.Position.Line + 1, request.Position.Character + 1);
        if (occurrence == null || occurrence.Targets.Count == 0) return null;

        return new DocumentHighlightContainer(occurrences.MeaningTheSame(occurrence)
            .Where(found => ReferenceEquals(found.File, result))
            .Select(found => new DocumentHighlight
            {
                Range = NebraWorkspace.SpanToRange(found.Span),
                Kind = found.IsDeclaration || found.Written.Owner is Expr written && found.IsAssigned(written)
                    ? DocumentHighlightKind.Write
                    : DocumentHighlightKind.Read
            }));
    }

    protected override DocumentHighlightRegistrationOptions CreateRegistrationOptions(
        DocumentHighlightCapability capability, ClientCapabilities clientCapabilities)
    {
        return new DocumentHighlightRegistrationOptions
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("nebra")
        };
    }
}
