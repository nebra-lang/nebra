using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Handlers;

/// <summary>
/// Tells the editor before it asks for a new name whether the name under the cursor can be renamed
/// and which text the rename replaces.
/// </summary>
public sealed class PrepareRenameHandler(NebraWorkspace workspace) : PrepareRenameHandlerBase
{
    public override async Task<RangeOrPlaceholderRange?> Handle(PrepareRenameParams request, CancellationToken ct)
    {
        var result = await workspace.GetWorkspaceResultAsync(request.TextDocument.Uri.ToString(), ct);
        var target = result == null ? null : RenameTarget.At(result, request.Position.Line + 1, request.Position.Character + 1);
        if (target == null) return null;

        return new RangeOrPlaceholderRange(new PlaceholderRange
        {
            Range = NebraWorkspace.SpanToRange(target.Name.Span),
            Placeholder = target.Name.Name
        });
    }

    protected override RenameRegistrationOptions CreateRegistrationOptions(RenameCapability capability, ClientCapabilities clientCapabilities)
    {
        return new RenameRegistrationOptions
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("nebra"),
            PrepareProvider = true
        };
    }
}
