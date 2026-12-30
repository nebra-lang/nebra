using System.Globalization;
using System.Text;
using Nebra.Runtime.Bindings;

namespace Nebra.Runtime.Library;

[NebraExport("http")]
public sealed class HTTP
{
    private const double DefaultTimeout = 60;

    /// <summary>Waits without a limit of its own, as every request brings one.</summary>
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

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
    /// <c>headers</c> (table), <c>query</c> (table), <c>body</c> (string),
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
    /// Downloads a file to the given path. Creates intermediate directories.
    /// Returns the number of bytes written.
    /// </summary>
    [NebraExport("download")]
    public static long Download(string url, string path)
    {
        FS.CreateParent(path);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = Send(request, HttpCompletionOption.ResponseHeadersRead, DefaultTimeout);
        response.EnsureSuccessStatusCode();
        using var input = response.Content.ReadAsStream();
        using var output = File.Create(path);
        input.CopyTo(output);
        return output.Length;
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
        var text = ValueText.Of(options.TryGetValue("timeout", out var value) ? value : null);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0 ? seconds : DefaultTimeout;
    }

    private static HttpContent? BuildContent(IDictionary<string, object?> options)
    {
        if (options.TryGetValue("json", out var json)) return new StringContent(JSON.Encode(json), Encoding.UTF8, "application/json");
        if (!options.TryGetValue("body", out var body)) return null;
        if (body is not byte[] bytes) return new StringContent(ValueText.Of(body), Encoding.UTF8);

        return new ByteArrayContent(bytes);
    }

    /// <summary>
    /// Adds the headers of the options, to the body for those that describe it, such as
    /// <c>Content-Type</c>. They are left out of a request that has none, and so is
    /// <c>Content-Length</c>, which follows from the body.
    /// </summary>
    private static void AddHeaders(HttpRequestMessage request, IDictionary<string, object?> options)
    {
        if (!options.TryGetValue("headers", out var value) || value is not IDictionary<string, object?> headers) return;

        foreach (var (name, header) in headers)
        {
            var text = ValueText.Of(header);
            if (request.Headers.TryAddWithoutValidation(name, text) || request.Content == null) continue;
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;

            request.Content.Headers.Remove(name);
            request.Content.Headers.TryAddWithoutValidation(name, text);
        }
    }

    private static Uri BuildUri(string url, IDictionary<string, object?> options)
    {
        if (!options.TryGetValue("query", out var value) || value is not IDictionary<string, object?> query)
            return new Uri(url);

        var builder = new UriBuilder(url);
        var parameters = query.Select(parameter => $"{Uri.EscapeDataString(parameter.Key)}={Uri.EscapeDataString(ValueText.Of(parameter.Value))}");
        builder.Query = string.Join('&', parameters.Prepend(builder.Query.TrimStart('?')).Where(parameter => parameter.Length > 0));
        return builder.Uri;
    }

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
