using System.Runtime.InteropServices;

namespace Nebra.Runtime;

/// <summary>
/// Runs an action when a signal such as the one of Ctrl+C is about to end the process, which it does
/// after that. Disposing it takes the action back.
/// </summary>
public sealed class TerminationHandler : IDisposable
{
    private static readonly PosixSignal[] Signals = [PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP];

    private readonly PosixSignalRegistration[] _registrations;

    public TerminationHandler(Action action)
    {
        _registrations = [.. Signals.Select(signal => PosixSignalRegistration.Create(signal, _ => action()))];
    }

    public void Dispose()
    {
        foreach (var registration in _registrations) registration.Dispose();
    }
}
