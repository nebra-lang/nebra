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

        var importTarget = TryResolveImportPath(result, request.Position);
        if (importTarget != null)
        {
            var location = new Location
            {
                Uri = DocumentUri.FromFileSystemPath(importTarget),
                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                    new Position(0, 0), new Position(0, 0))
            };
            return new LocationOrLocationLinks(location);
        }

        if (NodeFinder.FindName(result.Hir, line, col) is not { } written) return null;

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

        return occurrences.MeaningTheSame(declaration).Where(found => !found.IsDeclaration).Select(NameLocations.Of).ToList();
    }

    /// <summary>The file defining the annotation whose name is under the cursor; null for built-in annotations.</summary>
    private static string? AnnotationFileAt(AnalysisResult result, Position position)
    {
        var found = AnnotationCatalog.NameAt(result.SourceText, position.Line, position.Character);
        return found == null ? null : AnnotationCatalog.Find(result, found.Value.Name)?.SourcePath;
    }

    private string? TryResolveImportPath(AnalysisResult result, Position pos)
    {
        var lines = result.SourceText.Split('\n');
        if (pos.Line < 0 || pos.Line >= lines.Length) return null;
        var lineText = lines[pos.Line].TrimEnd('\r');

        foreach (var import in result.Hir.Imports)
        {
            if (import.Module.Span.StartLn - 1 != pos.Line) continue;

            var modStart = import.Module.Span.StartCol - 1;
            var modEnd = import.Module.Span.EndCol - 1;
            if (pos.Character < modStart || pos.Character > modEnd) continue;

            if (result.Snapshot.Resolved(import)?.Module.FilePath is { } resolved) return resolved;

            var moduleName = import.Module.Name;
            if (moduleName.EndsWith(".neb")) moduleName = moduleName[..^4];

            var dir = Path.GetDirectoryName(result.FilePath);
            if (dir == null) return null;

            var candidate = Path.GetFullPath(Path.Combine(dir, moduleName + ".neb"));
            if (File.Exists(candidate)) return candidate;

            var dCandidate = Path.GetFullPath(Path.Combine(dir, moduleName + ".d.neb"));
            if (File.Exists(dCandidate)) return dCandidate;

            return null;
        }

        return null;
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
