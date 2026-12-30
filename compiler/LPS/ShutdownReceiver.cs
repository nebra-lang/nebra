using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.JsonRpc.Server;
using OmniSharp.Extensions.JsonRpc.Server.Messages;
using OmniSharp.Extensions.LanguageServer.Server;

namespace Nebra.LPS;

/// <summary>
/// Refuses every request after <c>shutdown</c>, as the protocol asks for. The library goes on
/// answering them.
/// </summary>
public sealed class ShutdownReceiver(ILogger<LspServerReceiver> logger) : LspServerReceiver(logger)
{
    private bool _isShutDown;

    public override (IEnumerable<Renor> results, bool hasResponse) GetRequests(JToken container)
    {
        var (messages, hasResponse) = base.GetRequests(container);
        return (messages.Select(Admit).ToList(), hasResponse);
    }

    private Renor Admit(Renor message)
    {
        if (!message.IsRequest || message.Request is not { } request) return message;
        if (_isShutDown) return new InvalidRequest(request.Id, request.Method, "the server was shut down");

        _isShutDown = request.Method == "shutdown";
        return message;
    }
}
