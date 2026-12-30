using System.Diagnostics;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Nebra.LPS.Tests.Harness;

/// <summary><c>nebra lps</c> as its own process, spoken to in plain messages of the protocol.</summary>
public sealed class ServerProcess : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly Process _process;
    private int _lastId;

    public ServerProcess()
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(typeof(NebraLanguageServer).Assembly.Location);
        start.ArgumentList.Add("lps");
        _process = Process.Start(start)!;
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
    }

    public int Id => _process.Id;

    /// <summary>Sends <c>initialize</c> for an editor with the process <paramref name="editor"/> and waits for the answer.</summary>
    public async Task InitializeAsync(int? editor = null)
    {
        await RequestAsync("initialize", new JObject { ["processId"] = editor, ["rootUri"] = null, ["capabilities"] = new JObject() });
        Notify("initialized", new JObject());
    }

    /// <summary>Sends a request and returns the whole response to it.</summary>
    public async Task<JObject> RequestAsync(string method, JObject? parameters = null)
    {
        var id = ++_lastId;
        Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters ?? new JObject() });
        while (true)
        {
            var message = await ReceiveAsync().WaitAsync(Timeout);
            if (message["method"] == null && message["id"]?.Value<int?>() == id) return message;
        }
    }

    public void Notify(string method, JObject? parameters = null)
    {
        Send(new JObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters ?? new JObject() });
    }

    public void CloseInput() => _process.StandardInput.Close();

    public void Kill() => _process.Kill();

    /// <summary>Waits for the end of the process and returns its exit code.</summary>
    public async Task<int> ExitCodeAsync()
    {
        await _process.WaitForExitAsync().WaitAsync(Timeout);
        return _process.ExitCode;
    }

    public void Dispose()
    {
        if (!_process.HasExited) _process.Kill();
        _process.Dispose();
    }

    private void Send(JObject message)
    {
        var body = Encoding.UTF8.GetBytes(message.ToString());
        var stream = _process.StandardInput.BaseStream;
        stream.Write(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
        stream.Write(body);
        stream.Flush();
    }

    private async Task<JObject> ReceiveAsync()
    {
        var stream = _process.StandardOutput.BaseStream;
        var header = new StringBuilder();
        var next = new byte[1];
        while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            await stream.ReadExactlyAsync(next);
            header.Append((char)next[0]);
        }

        var length = header.ToString().Split("\r\n").First(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Split(':')[1];
        var body = new byte[int.Parse(length, CultureInfo.InvariantCulture)];
        await stream.ReadExactlyAsync(body);
        return JObject.Parse(Encoding.UTF8.GetString(body));
    }
}
