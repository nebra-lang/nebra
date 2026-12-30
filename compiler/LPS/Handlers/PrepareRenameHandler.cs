using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Handlers;

/// <summary>
/// Tells the editor before it asks for a new name which text the rename replaces, or why the name
/// under the cursor cannot be renamed.
/// </summary>
public sealed class PrepareRenameHandler(NebraWorkspace workspace) : PrepareRenameHandlerBase
{
    public override async Task<RangeOrPlaceholderRange?> Handle(PrepareRenameParams request, CancellationToken ct)
    {
        var uri = request.TextDocument.Uri.ToString();
        var result = await workspace.GetWorkspaceResultAsync(uri, ct) ?? await workspace.GetResultAsync(uri, ct);
        if (result == null) return null;

        var occurrence = new RenamePlanner(result.Snapshot).Find(result, request.Position.Line + 1, request.Position.Character + 1, out var refusal);
        if (refusal != null) throw new RpcErrorException(RenameHandler.RequestFailed, null!, $"Cannot rename: {refusal}.");
        if (occurrence == null) return null;

        return new RangeOrPlaceholderRange(new PlaceholderRange
        {
            Range = NebraWorkspace.SpanToRange(occurrence.Span),
            Placeholder = occurrence.Name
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
