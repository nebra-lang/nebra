using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Reactive.Threading.Tasks;
using Nebra.LPS.Handlers;
using Microsoft.Extensions.DependencyInjection;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Server;

namespace Nebra.LPS;

public static class NebraLanguageServer
{
    /// <summary>How long the server may take to finish what it does when the editor ends the conversation.</summary>
    private static readonly TimeSpan TimeToFinish = TimeSpan.FromSeconds(2);

    /// <summary>How long the refusals of requests before <c>initialize</c> may take to be written.</summary>
    private static readonly TimeSpan TimeToRefuse = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Serves an editor over the standard streams until it sends <c>exit</c>, closes the input or its
    /// process ends. Returns the exit code of the server: 0 only after a <c>shutdown</c> and an <c>exit</c>.
    /// </summary>
    public static async Task<int> RunAsync()
    {
        var input = new Pipe();
        var lifecycle = new ServerLifecycle();
        var editor = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var exit = ServeAsync(input.Reader, lifecycle, editor);
        var gone = Task.WhenAny(Task.Run(() => ForwardAsync(Console.OpenStandardInput(), input.Writer)), EndOfAsync(editor.Task));
        if (await Task.WhenAny(exit, lifecycle.ExitRequested, gone).ConfigureAwait(false) != exit)
        {
            var isExitBeforeInitialize = lifecycle.ExitRequested.IsCompleted && !editor.Task.IsCompleted;
            await Task.WhenAny(exit, Task.Delay(isExitBeforeInitialize ? TimeToRefuse : TimeToFinish)).ConfigureAwait(false);
        }

        if (exit.IsCompleted) return await exit.ConfigureAwait(false);
        return lifecycle is { IsShutDown: true, ExitRequested.IsCompleted: true } ? 0 : 1;
    }

    private static async Task<int> ServeAsync(PipeReader input, ServerLifecycle lifecycle, TaskCompletionSource<long?> editor)
    {
        var server = await LanguageServer.From(options => Configure(options, new NebraWorkspace(), lifecycle)
            .OnInitialize((_, request, _) =>
            {
                editor.TrySetResult(request.ProcessId);
                return Task.CompletedTask;
            })
            .WithInput(input)
            .WithOutput(Console.OpenStandardOutput())).ConfigureAwait(false);

        return await server.Exit.ToTask().ConfigureAwait(false);
    }

    /// <summary>Hands <paramref name="source"/> on until it ends.</summary>
    private static async Task ForwardAsync(Stream source, PipeWriter target)
    {
        try
        {
            await source.CopyToAsync(target).ConfigureAwait(false);
        }
        finally
        {
            await target.CompleteAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Waits for the end of the process the editor names. Never completes for one that cannot be
    /// seen from here, as that of an editor outside of the container the server runs in.
    /// </summary>
    private static async Task EndOfAsync(Task<long?> editor)
    {
        if (await editor.ConfigureAwait(false) is { } id)
        {
            try
            {
                using var process = Process.GetProcessById((int)id);
                await process.WaitForExitAsync().ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
            {
            }
        }

        await Task.Delay(Timeout.Infinite).ConfigureAwait(false);
    }

    /// <summary>
    /// Registers every handler and the workspace on <paramref name="options"/>, leaving the
    /// transport to the caller so the same server can run over stdio or over in-memory pipes.
    /// </summary>
    public static LanguageServerOptions Configure(LanguageServerOptions options, NebraWorkspace workspace, ServerLifecycle? lifecycle = null)
    {
        return options
            .WithServices(services =>
            {
                services.AddSingleton(workspace);
                services.AddSingleton(lifecycle ?? new ServerLifecycle());
                services.AddSingleton<LifecycleReceiver>();
                services.AddSingleton<IReceiver>(provider => provider.GetRequiredService<LifecycleReceiver>());
                services.AddSingleton<IOutputFilter>(provider => provider.GetRequiredService<LifecycleReceiver>());
            })
            .WithHandler<TextDocumentSyncHandler>()
            .WithHandler<HoverHandler>()
            .WithHandler<DefinitionHandler>()
            .WithHandler<CompletionHandler>()
            .WithHandler<DocumentSymbolHandler>()
            .WithHandler<SemanticTokensHandler>()
            .WithHandler<ReferencesHandler>()
            .WithHandler<RenameHandler>()
            .WithHandler<PrepareRenameHandler>()
            .WithHandler<SignatureHelpHandler>()
            .WithHandler<CodeActionHandler>()
            .WithHandler<ExecuteCompileCommandHandler>()
            .WithHandler<WatchedFilesHandler>()
            .WithHandler<ConfigurationHandler>()
            .WithHandler<CodeLensHandler>()
            .OnRequest<SideMarkersParams, List<SideMarker>>(SideMarkers.Method, (request, ct) => SideMarkers.HandleAsync(workspace, request, ct))
            .WithHandler<WorkspaceSymbolHandler>()
            .WithHandler<DocumentHighlightHandler>()
            .WithHandler<TypeDefinitionHandler>()
            .WithHandler<ImplementationHandler>()
            .WithHandler<InlayHintHandler>()
            .WithHandler<FoldingRangeHandler>()
            .WithHandler<SelectionRangeHandler>()
            .WithHandler<CallHierarchyPrepareHandler>()
            .WithHandler<CallHierarchyIncomingHandler>()
            .WithHandler<CallHierarchyOutgoingHandler>()
            .WithHandler<TypeHierarchyPrepareHandler>()
            .WithHandler<TypeHierarchySupertypesHandler>()
            .WithHandler<TypeHierarchySubtypesHandler>()
            .OnInitialize((server, request, ct) =>
            {
                var folders = request.WorkspaceFolders?.Select(folder => folder.Uri.GetFileSystemPath()).OfType<string>();
                workspace.Initialize(request.RootUri?.GetFileSystemPath(), folders);
                workspace.UpdateSettings(ServerSettings.From(request.InitializationOptions as Newtonsoft.Json.Linq.JToken));
                workspace.SetServer(server);
                return Task.CompletedTask;
            })
            .OnStarted((server, ct) =>
            {
                server.WorkspaceFolderManager.Changed.Subscribe(change => OnFolderChanged(workspace, change));
                workspace.Start();
                return Task.CompletedTask;
            });
    }

    private static void OnFolderChanged(NebraWorkspace workspace, WorkspaceFolderChange change)
    {
        var path = change.Folder.Uri.GetFileSystemPath();
        if (path == null) return;

        if (change.Event == WorkspaceFolderEvent.Add)
            workspace.AddFolder(path);
        else
            workspace.RemoveFolder(path);
    }
}
