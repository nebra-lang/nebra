using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Handlers;

/// <summary>
/// Renames what is under the cursor in every file of the project, or answers with the reason why
/// that cannot be done without changing the program.
/// </summary>
public sealed class RenameHandler(NebraWorkspace workspace) : RenameHandlerBase
{
    /// <summary><c>RequestFailed</c>: the request is fine, but the server cannot carry it out.</summary>
    internal const int RequestFailed = -32803;

    public override async Task<WorkspaceEdit?> Handle(RenameParams request, CancellationToken ct)
    {
        var uri = request.TextDocument.Uri.ToString();
        var result = await workspace.GetWorkspaceResultAsync(uri, ct) ?? await workspace.GetResultAsync(uri, ct);
        if (result == null) return null;

        var plan = new RenamePlanner(result.Snapshot).Plan(result, request.Position.Line + 1, request.Position.Character + 1, request.NewName, ct);
        if (plan.Refusal != null) throw new RpcErrorException(RequestFailed, null!, $"Cannot rename: {plan.Refusal}.");

        return new WorkspaceEdit
        {
            Changes = plan.Edits.GroupBy(edit => edit.File.Uri).ToDictionary(
                group => DocumentUri.Parse(group.Key),
                group => (IEnumerable<TextEdit>)group.Select(edit => new TextEdit { Range = NebraWorkspace.SpanToRange(edit.Span), NewText = edit.NewText }).ToList())
        };
    }

    protected override RenameRegistrationOptions CreateRegistrationOptions(
        RenameCapability capability, ClientCapabilities clientCapabilities)
    {
        return new RenameRegistrationOptions
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("nebra"),
            PrepareProvider = true
        };
    }
}
