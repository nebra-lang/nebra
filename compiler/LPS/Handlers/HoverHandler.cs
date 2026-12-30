using Nebra.Compiler;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Handlers;

/// <summary>
/// Shows what the name under the cursor is: a member where it is declared or used, a symbol, an
/// annotation, or failing those the type of the expression. <see cref="HoverRenderer"/> writes
/// the content.
/// </summary>
public sealed class HoverHandler(NebraWorkspace workspace) : HoverHandlerBase
{
    public override async Task<Hover?> Handle(HoverParams request, CancellationToken ct)
    {
        var uri = request.TextDocument.Uri.ToString();
        var result = await workspace.GetResultAsync(uri, ct);
        if (result == null) return null;

        var line = request.Position.Line + 1;
        var col = request.Position.Character + 1;
        var renderer = new HoverRenderer(result, workspace);

        var annotationHover = AnnotationHover(result, request.Position.Line, request.Position.Character);
        if (annotationHover != null) return annotationHover;

        var reflected = ReflectionInfo.TargetAt(ReflectionInfo.Registry(workspace, result), result, line, col);
        var reflectedNode = reflected == null ? null : NodeFinder.Find(result.Hir, line, col);
        if (reflected != null && reflectedNode != null)
        {
            return Create(ReflectionInfo.Describe(reflected.Value.Id, reflected.Value.Entry), reflectedNode.Span);
        }

        if (result.Snapshot.Names.NameAt(result, line, col) is { } written && renderer.ForName(written) is { } content)
        {
            return Create(content, written.Name.Span);
        }

        if (renderer.ForOperatorAt(line, col) is { } declared) return Create(declared.Content, declared.Span);

        if (NodeFinder.Find(result.Hir, line, col) is Expr expr && expr.Type != TypID.Invalid)
        {
            return Create(renderer.ForExpression(expr.Type), expr.Span);
        }

        return null;
    }

    /// <summary>
    /// The hover for an annotation name under the cursor, with what it expanded to when the
    /// build applied it at exactly this place.
    /// </summary>
    private static Hover? AnnotationHover(AnalysisResult result, int line, int character)
    {
        var found = AnnotationCatalog.NameAt(result, line, character);
        if (found == null) return null;

        var (name, start) = found.Value;
        var entry = AnnotationCatalog.Find(result, name);
        if (entry == null) return null;

        var expansion = result.Snapshot.Expansions.FirstOrDefault(candidate =>
            string.Equals(candidate.Annotation.Span.File, result.FilePath, SourcePaths.Comparison)
            && candidate.Annotation.Name.Span.StartLn == line + 1
            && candidate.Annotation.Name.Span.StartCol == start + 1);

        return new Hover
        {
            Contents = new MarkedStringsOrMarkupContent(new MarkupContent { Kind = MarkupKind.Markdown, Value = HoverRenderer.ForAnnotation(entry, expansion) }),
            Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(line, start - 1, line, start + name.Length)
        };
    }

    private static Hover Create(string markdown, Diagnostics.TextSpan span)
    {
        return new Hover
        {
            Contents = new MarkedStringsOrMarkupContent(new MarkupContent { Kind = MarkupKind.Markdown, Value = markdown }),
            Range = NebraWorkspace.SpanToRange(span)
        };
    }

    protected override HoverRegistrationOptions CreateRegistrationOptions(
        HoverCapability capability, ClientCapabilities clientCapabilities)
    {
        return new HoverRegistrationOptions
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("nebra")
        };
    }
}
