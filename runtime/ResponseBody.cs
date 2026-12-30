using System.Globalization;

namespace Nebra.Runtime;

/// <summary>
/// Reads the body of a response while it arrives. There is no limit for the whole of it, as a large
/// file takes its time, but one for a server that stops sending and keeps the connection open.
/// </summary>
public static class ResponseBody
{
    public static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Reads the next part of <paramref name="body"/> into <paramref name="buffer"/> and returns its length, 0 at the end.
    /// </summary>
    /// <exception cref="TimeoutException">Nothing has arrived for <paramref name="longestPause"/>.</exception>
    public static async Task<int> ReadPartAsync(Stream body, Memory<byte> buffer, TimeSpan longestPause)
    {
        using var cancellation = new CancellationTokenSource(longestPause);
        try
        {
            return await body.ReadAsync(buffer, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"the server has sent nothing for {longestPause.TotalSeconds} seconds"));
        }
    }
}
