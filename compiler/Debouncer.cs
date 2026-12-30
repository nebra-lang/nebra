namespace Nebra;

/// <summary>
/// Collapses a burst of events into a single action that runs once they stay away for
/// <paramref name="delay"/>. Events that arrive while the action is running make it run exactly
/// once more afterwards.
/// </summary>
internal sealed class Debouncer(TimeSpan delay, Func<Task> action) : IDisposable
{
    private readonly Lock _gate = new();
    private Timer? _timer;
    private bool _isRunning;
    private bool _isPending;
    private bool _isDisposed;

    public void Trigger()
    {
        lock (_gate)
        {
            if (_isDisposed) return;

            _timer?.Dispose();
            _timer = new Timer(_ => Fire(), null, delay, Timeout.InfiniteTimeSpan);
        }
    }

    private async void Fire()
    {
        lock (_gate)
        {
            _isPending = _isRunning;
            if (_isRunning) return;
            _isRunning = true;
        }

        try
        {
            await action();
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync($"watch error: {exception.Message}");
        }
        finally
        {
            bool again;
            lock (_gate)
            {
                _isRunning = false;
                again = _isPending;
                _isPending = false;
            }
            if (again) Trigger();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _isDisposed = true;
            _timer?.Dispose();
        }
    }
}
