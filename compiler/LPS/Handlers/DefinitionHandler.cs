using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Handlers;

public sealed class DefinitionHandler(NebraWorkspace workspace) : DefinitionHandlerBase
{
    public override async Task<LocationOrLocationLinks?> Handle(DefinitionParams request, CancellationToken ct)
    {
        var result = await workspace.GetResultAsync(request.TextDocument.Uri.ToString(), ct);
        if (result == null) return null;

        var line = request.Position.Line + 1;
        var col = request.Position.Character + 1;

        var annotationFile = AnnotationFileAt(result, request.Position);
        if (annotationFile != null)
        {
            return new LocationOrLocationLinks(new Location
            {
                Uri = DocumentUri.FromFileSystemPath(annotationFile),
                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(new Position(0, 0), new Position(0, 0))
            });
        }

        if (ModuleAt(result, request.Position) is { } module) return module;

        if (result.Snapshot.Names.NameAt(result, line, col) is not { } written) return null;

        var declarations = result.Snapshot.Names.DeclarationsOf(result, written);
        if (declarations.Contains(written.Name, ReferenceEqualityComparer.Instance)
            && await UsesAcrossWorkspaceAsync(request, line, col, ct) is { Count: > 0 } uses)
        {
            return new LocationOrLocationLinks(uses.Select(use => new LocationOrLocationLink(use)));
        }

        var locations = declarations
            .Select(declaration => NameLocations.Of(result.Snapshot, declaration))
            .OfType<Location>()
            .Select(location => new LocationOrLocationLink(location))
            .ToList();
        return locations.Count == 0 ? null : new LocationOrLocationLinks(locations);
    }

    /// <summary>
    /// The uses of the declaration under the cursor in every file. A snapshot of one document only
    /// knows that document and what it imports, so the name is looked up again in the one of the
    /// workspace.
    /// </summary>
    private async Task<List<Location>> UsesAcrossWorkspaceAsync(DefinitionParams request, int line, int col, CancellationToken ct)
    {
        var result = await workspace.GetWorkspaceResultAsync(request.TextDocument.Uri.ToString(), ct);
        if (result?.Snapshot.Occurrences is not { } occurrences || occurrences.At(result, line, col) is not { } declaration) return [];

        return occurrences.MeaningTheSame(declaration).Where(found => !found.IsDeclaration && found != declaration).Select(NameLocations.Of).ToList();
    }

    /// <summary>The file defining the annotation whose name is under the cursor; null for built-in annotations.</summary>
    private static string? AnnotationFileAt(AnalysisResult result, Position position)
    {
        var found = AnnotationCatalog.NameAt(result, position.Line, position.Character);
        return found == null ? null : AnnotationCatalog.Find(result, found.Value.Name)?.SourcePath;
    }

    /// <summary>
    /// The module the path under the cursor names in an import: the start of its file, or the block
    /// that declares it.
    /// </summary>
    private static LocationOrLocationLinks? ModuleAt(AnalysisResult result, Position position)
    {
        var import = result.Hir.Imports.FirstOrDefault(import => SourceText.Contains(import.Module.Span, position));
        if (import == null || result.Snapshot.Resolved(import) is not { } resolved) return null;
        if (resolved.DeclaredModule is { } module) return NameLocations.Of(result.Snapshot, module.ModuleName) is { } declared ? new LocationOrLocationLinks(declared) : null;

        var path = resolved.Module.FilePath;
        if (!File.Exists(path)) return null;

        var start = new Position(0, 0);
        return new LocationOrLocationLinks(new Location
        {
            Uri = DocumentUri.FromFileSystemPath(path),
            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(start, start)
        });
    }

    protected override DefinitionRegistrationOptions CreateRegistrationOptions(
        DefinitionCapability capability, ClientCapabilities clientCapabilities)
    {
        return new DefinitionRegistrationOptions
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("nebra")
        };
    }
}
