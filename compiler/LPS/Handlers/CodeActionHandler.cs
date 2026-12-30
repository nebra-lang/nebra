using Nebra.IR;
using MediatR;
using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;

namespace Nebra.LPS.Handlers;

/// <summary>
/// Provides quick fixes and refactor actions: import suggestions for unresolved
/// symbols, "implement missing members" stubs for classes that fail interface or
/// abstract checks, and a 'Compile this file' command pointing at the server-side
/// <see cref="ExecuteCompileCommandHandler"/>.
/// </summary>
public sealed class CodeActionHandler(NebraWorkspace workspace) : CodeActionHandlerBase
{
    public override async Task<CommandOrCodeActionContainer?> Handle(CodeActionParams request, CancellationToken ct)
    {
        var actions = new List<CommandOrCodeAction>();

        var uri = request.TextDocument.Uri.ToString();
        var result = await workspace.GetResultAsync(uri, ct);

        if (result != null && !result.Snapshot.IsStale(result.FilePath))
        {
            CollectImportFixes(result, await workspace.ProjectFor(result.FilePath).GetSnapshotAsync(ct), request, actions);
            CollectMissingMembers(result, request, actions);
            CollectOrganizeImports(result, actions);
            CollectRefactorings(result, request, actions);

            foreach (var diagnostic in request.Context.Diagnostics ?? [])
            {
                var named = diagnostic with { Code = Diagnostics.DiagnosticCodes.Parse(diagnostic.Code?.String)?.ToString() };
                actions.AddRange(QuickFixes.For(result, workspace.LatestSnapshotFor(result.FilePath), named)
                    .Select(fix => new CommandOrCodeAction(fix with { Diagnostics = new Container<Diagnostic>(diagnostic) })));
            }
        }

        actions.Add(new CommandOrCodeAction(new CodeAction
        {
            Title = "Compile this file",
            Kind = CodeActionKind.Source,
            Command = new Command
            {
                Title = "Compile this file",
                Name = ExecuteCompileCommandHandler.CommandName,
                Arguments = new JArray(uri)
            }
        }));

        return new CommandOrCodeActionContainer(actions);
    }

    public override Task<CodeAction> Handle(CodeAction request, CancellationToken ct)
        => Task.FromResult(request);

    private static void CollectRefactorings(AnalysisResult result, CodeActionParams request, List<CommandOrCodeAction> actions)
    {
        var context = RefactoringContext.Of(result);

        CodeAction?[] refactorings =
        [
            ExtractVariable.Offer(context, request.Range),
            ExtractFunction.Offer(context, request.Range),
            InlineVariable.Offer(context, request.Range.Start)
        ];

        actions.AddRange(refactorings.OfType<CodeAction>().Select(action => new CommandOrCodeAction(action)));
    }

    private static void CollectMissingMembers(AnalysisResult result, CodeActionParams request, List<CommandOrCodeAction> actions)
    {
        if (MissingMembers.Offer(RefactoringContext.Of(result), request.Range.Start) is { } action) actions.Add(new CommandOrCodeAction(action));
    }

    private static void CollectOrganizeImports(AnalysisResult result, List<CommandOrCodeAction> actions)
    {
        var edit = OrganizeImports.Compute(result);
        if (edit.IsEmpty) return;

        actions.Add(new CommandOrCodeAction(new CodeAction
        {
            Title = "Organize imports",
            Kind = CodeActionKind.SourceOrganizeImports,
            Edit = edit.ToWorkspaceEdit()
        }));
    }

    /// <summary>
    /// For each <c>ErrUndeclaredSymbol</c> diagnostic in the requested range, search
    /// the workspace for files that export a matching symbol and propose an import
    /// edit that adds <c>import { Name } from "&lt;path&gt;"</c> at the top of the file.
    /// </summary>
    private static void CollectImportFixes(AnalysisResult result, WorkspaceSnapshot snapshot, CodeActionParams request, List<CommandOrCodeAction> actions)
    {
        if (request.Context.Diagnostics == null) return;

        foreach (var diag in request.Context.Diagnostics)
        {
            if (Diagnostics.DiagnosticCodes.Parse(diag.Code?.String) != Diagnostics.DiagnosticCode.ErrUndeclaredSymbol) continue;

            var symbolName = ExtractQuotedName(diag.Message);
            if (symbolName == null) continue;

            var fixes = ProjectImports(result, snapshot, symbolName).Concat(DependencyImports(result, symbolName)).ToList();
            foreach (var (module, importEdit) in fixes)
            {
                var edit = new WorkspaceEdit
                {
                    Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                    {
                        [DocumentUri.Parse(result.Uri)] = [importEdit]
                    }
                };

                actions.Add(new CommandOrCodeAction(new CodeAction
                {
                    Title = $"Import '{symbolName}' from '{module}'",
                    Kind = CodeActionKind.QuickFix,
                    Diagnostics = new Container<Diagnostic>(diag),
                    Edit = edit,
                    IsPreferred = fixes.Count == 1
                }));
            }
        }
    }

    private static IEnumerable<(string Module, TextEdit Edit)> ProjectImports(AnalysisResult result, WorkspaceSnapshot snapshot, string name)
    {
        var sourceRoot = ImportEdits.SourceRoot(result);
        foreach (var exporter in snapshot.SourceResults())
        {
            if (string.Equals(exporter.FilePath, result.FilePath, StringComparison.OrdinalIgnoreCase)) continue;
            if (!NebraWorkspace.CollectExports(exporter).ContainsKey(name)) continue;

            var edit = ImportEdits.AddImport(result, name, exporter.FilePath);
            if (edit != null) yield return (ImportEdits.ModuleSpecifier(result.FilePath, exporter.FilePath, sourceRoot), edit);
        }
    }

    private static IEnumerable<(string Module, TextEdit Edit)> DependencyImports(AnalysisResult result, string name)
    {
        foreach (var export in DependencyExports.Of(result.Snapshot.Config).Where(export => export.Name == name))
        {
            var edit = ImportEdits.AddImport(result, export);
            if (edit != null) yield return (export.Module, edit);
        }
    }

    private static string? ExtractQuotedName(string message)
    {
        if (string.IsNullOrEmpty(message)) return null;
        var start = message.IndexOf('\'');
        if (start < 0) return null;
        var end = message.IndexOf('\'', start + 1);
        if (end <= start) return null;
        return message.Substring(start + 1, end - start - 1);
    }

    protected override CodeActionRegistrationOptions CreateRegistrationOptions(CodeActionCapability capability,
        ClientCapabilities clientCapabilities)
    {
        return new CodeActionRegistrationOptions
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("nebra"),
            CodeActionKinds = new Container<CodeActionKind>(CodeActionKind.QuickFix, CodeActionKind.Source,
                CodeActionKind.SourceOrganizeImports, CodeActionKind.RefactorExtract, CodeActionKind.RefactorInline),
            ResolveProvider = false
        };
    }
}

/// <summary>
/// Server-side handler for <c>workspace/executeCommand</c> with command name
/// <c>nebra.compileFile</c>. Compiles the URI passed as the first argument, writes its
/// output and reports the outcome through the language server's window/showMessage channel.
/// </summary>
public sealed class ExecuteCompileCommandHandler(NebraWorkspace workspace) : ExecuteCommandHandlerBase
{
<<<<<<< cccf99610313a770d5389dcd96bb8d8e7c636f8e
    public const string CommandName = "nebra.compileFile";

    public override Task<Unit> Handle(ExecuteCommandParams request, CancellationToken ct)
=======
    public override async Task<Unit> Handle(ExecuteCommandParams request, CancellationToken ct)
>>>>>>> f85c6a617652288fc016773a44c2d6b60b009841
    {
        if (request.Arguments == null || request.Arguments.Count == 0)
            return Unit.Value;

        var uri = request.Arguments[0]?.ToString();
        if (string.IsNullOrEmpty(uri)) return Unit.Value;

        var filePath = DocumentUri.GetFileSystemPath(DocumentUri.Parse(uri));
        if (filePath == null) return Unit.Value;

        try
        {
            var (succeeded, message) = await workspace.CompileFileAsync(filePath);
            workspace.ShowMessage(succeeded ? MessageType.Info : MessageType.Error, message);
        }
        catch (Exception ex)
        {
            workspace.ShowMessage(MessageType.Error, $"Compile failed: {ex.Message}");
        }

        return Unit.Value;
    }

    protected override ExecuteCommandRegistrationOptions CreateRegistrationOptions(ExecuteCommandCapability capability,
        ClientCapabilities clientCapabilities)
    {
        return new ExecuteCommandRegistrationOptions
        {
            Commands = new Container<string>(CommandName)
        };
    }
}
