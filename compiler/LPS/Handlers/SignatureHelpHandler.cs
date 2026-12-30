using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Handlers;

public sealed class SignatureHelpHandler(NebraWorkspace workspace) : SignatureHelpHandlerBase
{
    public override async Task<SignatureHelp?> Handle(SignatureHelpParams request, CancellationToken ct)
    {
        var uri = request.TextDocument.Uri.ToString();
        var written = await workspace.GetResultAsync(uri, ct);
        if (written == null) return null;

        var text = written.SourceText;
        var offset = SourceText.Offset(text, request.Position.Line + 1, request.Position.Character + 1);
        var code = CodeAtCursor.Read(text, offset);
        if (code.Place == CursorPlace.Comment) return null;
        if (TryAnnotationSignatureHelp(written, code) is { } annotationHelp) return annotationHelp;
        if (code.Argument() is not { } argument) return null;
        if (await HelpAsync(uri, argument, ct) is { } help) return help;

        return argument.MissingSeparator is { } separator && CodeAtCursor.Read(text.Insert(separator, ";"), offset + 1).Argument() is { } separated
            ? await HelpAsync(uri, separated, ct)
            : null;
    }

    private async Task<SignatureHelp?> HelpAsync(string uri, ArgumentAtCursor argument, CancellationToken ct)
    {
        var result = await workspace.AnalyzeAsync(uri, argument.Texts, ct);
        if (result?.Placeholder is not { } placeholder || CallSignatures.CallAround(result, placeholder) is not { } call) return null;

        var signatures = CallSignatures.Of(result, call);
        if (signatures.Count == 0) return null;

        var active = CallSignatures.Fitting(result, signatures, CallSignatures.ArgumentsOf(call), argument.Index);
        var shown = signatures.Select(signature => Show(result, signature, argument.Index)).ToList();
        return new SignatureHelp
        {
            Signatures = new Container<SignatureInformation>(shown),
            ActiveSignature = active,
            ActiveParameter = shown[active].ActiveParameter
        };
    }

    private SignatureInformation Show(AnalysisResult result, CallSignature signature, int argument)
    {
        var function = signature.Function;
        var parameters = signature.Parameters
            .Select(index => (Name: function.WrittenParamName(index), Type: workspace.FormatType(result.Types, function.ParamTypes[index]), Index: index))
            .Select(parameter => ShowParameter(signature.Doc, parameter.Name ?? "",
                parameter.Name == null ? parameter.Type : $"{parameter.Name}: {parameter.Type}{(HasDefaultValue(function, parameter.Index) ? " = ..." : "")}"))
            .ToList();
        if (function.IsVararg)
        {
            parameters.Add(ShowParameter(signature.Doc, "...", $"...: {(function.VarargType != null ? workspace.FormatType(result.Types, function.VarargType) : "any")}"));
        }

        return new SignatureInformation
        {
            Label = $"{signature.Name}{NebraProject.FormatTypeParameters(result.Types, signature.TypeParameters)}({string.Join(", ", parameters.Select(parameter => parameter.Label.Label))}) -> {(signature.Created is { } created ? workspace.FormatType(result.Types, created) : NebraProject.FormatResult(result.Types, function))}",
            Parameters = new Container<ParameterInformation>(parameters),
            Documentation = signature.Doc is { IsEmpty: false } ? Markdown(Doc.DocMarkdown.Render(signature.Doc)) : null,
            ActiveParameter = Math.Min(argument, Math.Max(0, parameters.Count - 1))
        };
    }

    /// <summary>Whether the parameter has a default value; one that may be <c>nil</c> can be left out as well, which its type says already.</summary>
    private static bool HasDefaultValue(FunctionType function, int index)
    {
        return function.DefaultParams.Contains(index)
            && !(function.ParamTypes[index] is UnionType union && union.Types.Any(member => member.Kind == TypeKind.PrimitiveNil));
    }

    private static ParameterInformation ShowParameter(Doc.DocComment? doc, string name, string label)
    {
        return new ParameterInformation
        {
            Label = new ParameterInformationLabel(label),
            Documentation = Doc.DocMarkdown.ParamDescription(doc, name) is { } description ? Markdown(description) : null
        };
    }

    private static StringOrMarkupContent Markdown(string text) => new(new MarkupContent { Kind = MarkupKind.Markdown, Value = text });

    /// <summary>
    /// Signature help inside <c>@Name(...)</c>: the annotation's parameters, with the one being
    /// written highlighted. Read from the source, because applied annotations no longer appear
    /// in the analysed program.
    /// </summary>
    private static SignatureHelp? TryAnnotationSignatureHelp(AnalysisResult result, CodeAtCursor code)
    {
        var call = AnnotationCatalog.CallAt(code);
        if (call == null) return null;

        var entry = AnnotationCatalog.Find(result, call.Value.Name);
        if (entry == null) return null;

        var parameters = entry.Parameters
            .Select(parameter => new ParameterInformation { Label = new ParameterInformationLabel(AnnotationCatalog.Parameter(parameter)) })
            .ToList();

        var documentation = $"Applies to {AnnotationCatalog.TargetsText(entry)}";
        if (!string.IsNullOrEmpty(entry.Documentation)) documentation += $"\n\n{entry.Documentation}";

        return new SignatureHelp
        {
            Signatures = new Container<SignatureInformation>(new SignatureInformation
            {
                Label = AnnotationCatalog.Signature(entry),
                Parameters = new Container<ParameterInformation>(parameters),
                Documentation = new StringOrMarkupContent(new MarkupContent { Kind = MarkupKind.Markdown, Value = documentation })
            }),
            ActiveSignature = 0,
            ActiveParameter = ActiveParameter(entry, call.Value.Arguments)
        };
    }

    /// <summary>The parameter the argument being written fills: named by it, or by its position.</summary>
    private static int ActiveParameter(AnnotationEntry entry, List<string> arguments)
    {
        if (entry.TakesNames || entry.Parameters.Count == 0) return 0;

        var current = arguments[^1].Split('=');
        if (current.Length > 1)
        {
            var named = entry.Parameters.ToList().FindIndex(parameter => parameter.Name == current[0].Trim());
            if (named >= 0) return named;
        }

        return Math.Min(arguments.Count - 1, entry.Parameters.Count - 1);
    }

    protected override SignatureHelpRegistrationOptions CreateRegistrationOptions(
        SignatureHelpCapability capability, ClientCapabilities clientCapabilities)
    {
        return new SignatureHelpRegistrationOptions
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("nebra"),
            TriggerCharacters = new Container<string>("(", ",", "@", "=", " ")
        };
    }
}
