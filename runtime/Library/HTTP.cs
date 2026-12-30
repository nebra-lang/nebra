using System.Collections;
using System.Globalization;
using System.Text;
using Nebra.Runtime.Bindings;

namespace Nebra.Runtime.Library;

[NebraExport("http")]
public sealed class HTTP
{
    private const double DefaultTimeout = 60;

    /// <summary>
    /// Waits without a limit of its own, as every request brings one, and keeps no cookies, as a
    /// request must not depend on those before it.
    /// </summary>
    private static readonly HttpClient Client = new(new SocketsHttpHandler { UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };

    [NebraExport("get")]
    public static NebraTable Get(string url, IDictionary<string, object?>? options = null)
        => Request("GET", url, options);

    [NebraExport("post")]
    public static NebraTable Post(string url, IDictionary<string, object?>? options = null)
        => Request("POST", url, options);

    [NebraExport("put")]
    public static NebraTable Put(string url, IDictionary<string, object?>? options = null)
        => Request("PUT", url, options);

    [NebraExport("patch")]
    public static NebraTable Patch(string url, IDictionary<string, object?>? options = null)
        => Request("PATCH", url, options);

    [NebraExport("delete")]
    public static NebraTable Delete(string url, IDictionary<string, object?>? options = null)
        => Request("DELETE", url, options);

    [NebraExport("postjson")]
    public static NebraTable PostJson(string url, object? payload)
        => Request("POST", url, new Dictionary<string, object?> { ["json"] = payload });

    /// <summary>
    /// Performs an HTTP request. Supported option keys:
    /// <c>headers</c> (table), <c>query</c> (table, with a list for a repeated name), <c>body</c> (string),
    /// <c>json</c> (any - serialized as JSON with Content-Type application/json),
    /// <c>timeout</c> (seconds, number).
    /// Returns a table with <c>status</c>, <c>body</c>, <c>ok</c> and <c>headers</c>.
    /// </summary>
    [NebraExport("request")]
    public static NebraTable Request(string method, string url, IDictionary<string, object?>? options = null)
    {
        options ??= new Dictionary<string, object?>();
        using var request = new HttpRequestMessage(new HttpMethod(method.ToUpperInvariant()), BuildUri(url, options));
        request.Content = BuildContent(options);
        AddHeaders(request, options);

        using var response = Send(request, HttpCompletionOption.ResponseContentRead, ReadTimeout(options));
        return ReadResponse(response);
    }

    /// <summary>
    /// Downloads a file to the given path. Creates intermediate directories. A file at the path is
    /// only replaced when the download is complete. Returns the number of bytes written.
    /// </summary>
    [NebraExport("download")]
    public static long Download(string url, string path) => Download(url, path, ResponseBody.LongestPause);

    /// <summary>Downloads a file and gives up when the server sends nothing for <paramref name="longestPause"/>.</summary>
    public static long Download(string url, string path, TimeSpan longestPause)
    {
        FilePath.RequireFile(path);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = Send(request, HttpCompletionOption.ResponseHeadersRead, longestPause.TotalSeconds);
        response.EnsureSuccessStatusCode();
        using var complete = CreateTemporaryFile();
        ReceiveBody(response, complete, longestPause);
        complete.Position = 0;

        FilePath.PrepareFile(path);
        using var output = File.Create(path);
        complete.CopyTo(output);
        return output.Length;
    }

    private static void ReceiveBody(HttpResponseMessage response, Stream target, TimeSpan longestPause)
    {
        using var input = response.Content.ReadAsStream();
        var buffer = new byte[81920];
        try
        {
            while (ResponseBody.ReadPartAsync(input, buffer, longestPause).GetAwaiter().GetResult() is > 0 and var count) target.Write(buffer, 0, count);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException($"the download of {response.RequestMessage?.RequestUri} timed out: {exception.Message}");
        }
    }

    /// <summary>
    /// A file that is gone when it is closed, and when a signal ends the process before that. Windows
    /// sees to this itself; elsewhere an open file can be used without a name.
    /// </summary>
    private static FileStream CreateTemporaryFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nebra-download-{Guid.NewGuid():N}");
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        if (!OperatingSystem.IsWindows()) File.Delete(path);
        return file;
    }

    /// <summary>
    /// Downloads the response body as a string.
    /// </summary>
    [NebraExport("getString")]
    public static byte[] GetString(string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = Send(request, HttpCompletionOption.ResponseContentRead, DefaultTimeout);
        response.EnsureSuccessStatusCode();
        return ReadBody(response.Content);
    }

    /// <summary>Sends a request and gives up after <paramref name="timeout"/> seconds.</summary>
    private static HttpResponseMessage Send(HttpRequestMessage request, HttpCompletionOption completion, double timeout)
    {
        using var cancellation = new CancellationTokenSource();
        if (timeout * 1000 < int.MaxValue) cancellation.CancelAfter(TimeSpan.FromSeconds(timeout));

        try
        {
            return Client.SendAsync(request, completion, cancellation.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw new TimeoutException($"the request to {request.RequestUri} timed out after {ValueText.Of(timeout)} seconds");
        }
    }

    private static double ReadTimeout(IDictionary<string, object?> options)
    {
        if (!options.TryGetValue("timeout", out var value) || value == null) return DefaultTimeout;

        var text = ValueText.KindOf(value);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? seconds
            : throw new ArgumentException($"the timeout has to be a number of seconds above 0, but it is {text}");
    }

    /// <summary>The names and values of the option <paramref name="name"/>, which may be missing.</summary>
    private static IDictionary<string, object?> ReadTable(IDictionary<string, object?> options, string name) => (options.TryGetValue(name, out var value) ? value : null) switch
    {
        null => new Dictionary<string, object?>(),
        IDictionary<string, object?> table => table,
        _ => throw new ArgumentException($"the option '{name}' has to be a table of names and their values"),
    };

    private static HttpContent? BuildContent(IDictionary<string, object?> options)
    {
        if (options.TryGetValue("json", out var json)) return new StringContent(JSON.Encode(json), Encoding.UTF8, "application/json");
        if (!options.TryGetValue("body", out var body)) return null;
        if (body is byte[] bytes) return new ByteArrayContent(bytes);
        if (body is IDictionary<string, object?> or IList) throw new ArgumentException("the option 'body' has to be a text; a table is sent with the option 'json'");
        return new StringContent(ValueText.Of(body, "the option 'body'"), Encoding.UTF8);
    }

    /// <summary>
    /// Adds the headers of the options, to the body for those that describe it, such as
    /// <c>Content-Type</c>. They are left out of a request that has none, and so is
    /// <c>Content-Length</c>, which follows from the body.
    /// </summary>
    private static void AddHeaders(HttpRequestMessage request, IDictionary<string, object?> options)
    {
        foreach (var (name, header) in ReadTable(options, "headers"))
        {
            var text = ValueText.Of(header, $"the header '{name}'");
            if (!IsHeaderName(name)) throw new ArgumentException($"'{name}' is no name of a header");
            if (text.Any(character => char.IsControl(character) && character != '\t')) throw new ArgumentException($"the header '{name}' holds a line break or another control character");
            if (request.Headers.TryAddWithoutValidation(name, text) || request.Content == null) continue;
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;

            request.Content.Headers.Remove(name);
            request.Content.Headers.TryAddWithoutValidation(name, text);
        }
    }

    private static bool IsHeaderName(string name)
    {
        return name.Length > 0 && name.All(character => char.IsAsciiLetterOrDigit(character) || "!#$%&'*+-.^_`|~".Contains(character));
    }

    private static Uri BuildUri(string url, IDictionary<string, object?> options)
    {
        var query = ReadTable(options, "query");
        if (query.Count == 0) return new Uri(url);

        var builder = new UriBuilder(url);
        var parameters = query.SelectMany(parameter => Values(parameter.Value).Select(value => $"{Uri.EscapeDataString(parameter.Key)}={Escaped(value, parameter.Key)}"));
        builder.Query = string.Join('&', parameters.Prepend(builder.Query.TrimStart('?')).Where(parameter => parameter.Length > 0));
        return builder.Uri;
    }

    /// <summary>The values a query parameter is sent with, once for each. An empty table does not tell that it is a list.</summary>
    private static IEnumerable<object?> Values(object? value) => value switch
    {
        IDictionary<string, object?> { Count: 0 } => [],
        IList items and not byte[] => items.Cast<object?>(),
        _ => [value],
    };

    /// <summary>A value as part of an address. Bytes that are no text are sent as they are.</summary>
    private static string Escaped(object? value, string parameter) => value is byte[] bytes
        ? string.Concat(bytes.Select(character => char.IsAsciiLetterOrDigit((char)character) || "-._~".Contains((char)character) ? $"{(char)character}" : $"%{character:X2}"))
        : Uri.EscapeDataString(ValueText.Of(value, $"the query parameter '{parameter}'"));

    private static NebraTable ReadResponse(HttpResponseMessage response)
    {
        var headers = new NebraTable();
        foreach (var header in response.Headers.Concat(response.Content.Headers))
            headers.Set(header.Key, string.Join(", ", header.Value));

        var result = new NebraTable();
        result.Set("status", (int)response.StatusCode);
        result.Set("ok", response.IsSuccessStatusCode);
        result.Set("body", ReadBody(response.Content));
        result.SetTable("headers", headers);
        return result;
    }

    /// <summary>
    /// The body as it was sent, apart from text in another encoding than UTF-8, which is converted.
    /// </summary>
    private static byte[] ReadBody(HttpContent content)
    {
        var bytes = content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        var charset = content.Headers.ContentType?.CharSet?.Trim('"');
        return EncodingOf(charset) is { } encoding ? Encoding.UTF8.GetBytes(encoding.GetString(bytes)) : bytes;
    }

    private static Encoding? EncodingOf(string? charset)
    {
        if (charset == null) return null;

        try
        {
            var encoding = CodePagesEncodingProvider.Instance.GetEncoding(charset) ?? Encoding.GetEncoding(charset);
            return encoding is UTF8Encoding or ASCIIEncoding ? null : encoding;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
