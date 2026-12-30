using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Handlers;

/// <summary>
/// Lists every place of the project that names what the name under the cursor stands for: a
/// variable, function, type or member, in every file and under every name an import gives it.
/// </summary>
public sealed class ReferencesHandler(NebraWorkspace workspace) : ReferencesHandlerBase
{
    public override async Task<LocationContainer?> Handle(ReferenceParams request, CancellationToken ct)
    {
        var uri = request.TextDocument.Uri.ToString();
        var result = await workspace.GetWorkspaceResultAsync(uri, ct) ?? await workspace.GetResultAsync(uri, ct);
        if (result == null) return null;

        var snapshot = result.Snapshot;
        var occurrence = snapshot.Occurrences.At(result, request.Position.Line + 1, request.Position.Character + 1);
        if (occurrence == null || occurrence.Targets.All(target => target is UnknownMemberTarget)) return null;

        var occurrences = snapshot.Occurrences.MeaningTheSame(occurrence);
        var locations = occurrences
            .Where(found => request.Context.IncludeDeclaration || !found.IsDeclaration)
            .Select(NameLocations.Of);

        return new LocationContainer(request.Context.IncludeDeclaration
            ? OutsideDeclarations(snapshot, occurrences).Concat(locations)
            : locations);
    }

    /// <summary>The declarations written in a package or an annotation file, which are no part of the program and its occurrences.</summary>
    private static IEnumerable<Location> OutsideDeclarations(WorkspaceSnapshot snapshot, IEnumerable<Occurrence> occurrences)
    {
        return occurrences
            .SelectMany(occurrence => occurrence.Targets)
            .Distinct()
            .SelectMany(snapshot.Names.DeclarationsOf)
            .Distinct<NameRef>(ReferenceEqualityComparer.Instance)
            .Where(declaration => !snapshot.IsProjectFile(declaration.Span.File) || snapshot.GetResult(declaration.Span.File!) == null)
            .Select(declaration => NameLocations.Of(snapshot, declaration))
            .OfType<Location>();
    }

    protected override ReferenceRegistrationOptions CreateRegistrationOptions(
        ReferenceCapability capability, ClientCapabilities clientCapabilities)
    {
        return new ReferenceRegistrationOptions
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("nebra")
        };
    }
}
