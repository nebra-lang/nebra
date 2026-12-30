using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.JsonRpc.Server;
using OmniSharp.Extensions.JsonRpc.Server.Messages;

namespace Nebra.LPS;

/// <summary>How the editor ends the conversation, as the messages it sent tell.</summary>
public sealed class ServerLifecycle
{
    private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether the editor sent <c>shutdown</c>.</summary>
    public bool IsShutDown { get; set; }

    /// <summary>Completes when the editor sends <c>exit</c>, which it may do at any time.</summary>
    public Task ExitRequested => _exit.Task;

    public void RequestExit() => _exit.TrySetResult();
}

/// <summary>
/// Holds the editor to the order of messages the protocol asks for: a request before the answer to
/// <c>initialize</c>, a second <c>initialize</c> and every request after <c>shutdown</c> are refused,
/// and a notification before the answer to <c>initialize</c> is ignored, except for <c>exit</c>. The
/// receiver of the library refuses the first without the id of the request, goes on answering the
/// others and misses the <c>exit</c>.
/// </summary>
public sealed class LifecycleReceiver(ServerLifecycle lifecycle) : Receiver, IOutputFilter
{
    private bool _isInitializing;

    public override (IEnumerable<Renor> results, bool hasResponse) GetRequests(JToken container)
    {
        var (messages, hasResponse) = base.GetRequests(container);
        return (messages.Where(IsHeard).Select(Admit).ToList(), hasResponse);
    }

    /// <summary>Whether <paramref name="value"/> can be sent already: what is not an error waits until the server is initialized.</summary>
    bool IOutputFilter.ShouldOutput(object value) => _initialized || value is RpcError;

    private bool IsHeard(Renor message)
    {
        if (!message.IsNotification || message.Notification is not { } notification) return true;
        if (notification.Method == "exit") lifecycle.RequestExit();
        return _initialized || notification.Method == "initialized";
    }

    private Renor Admit(Renor message)
    {
        if (!message.IsRequest || message.Request is not { } request) return message;
        if (lifecycle.IsShutDown) return new InvalidRequest(request.Id, request.Method, "the server was shut down");

        if (request.Method == "initialize")
        {
            if (_isInitializing) return new InvalidRequest(request.Id, request.Method, "the server is initialized already");
            _isInitializing = true;
            return message;
        }

        if (!_initialized) return new RpcError(request.Id, request.Method, new ErrorMessage(ErrorCodes.ServerNotInitialized, "the server is not initialized yet"));

        lifecycle.IsShutDown = request.Method == "shutdown";
        return message;
    }
}
