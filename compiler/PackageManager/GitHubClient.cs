using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Nebra.PackageManager;

/// <summary>Talks to the GitHub API with <paramref name="token"/>. Whatever goes wrong is a <see cref="PackageManagerException"/>.</summary>
internal sealed class GitHubClient(string token, HttpMessageHandler? handler = null)
{
    private readonly HttpClient _http = CreateClient(token, handler);

    public Task<JsonElement> GetAsync(string path) => SendAsync(new HttpRequestMessage(HttpMethod.Get, path));

    public Task<JsonElement> PostAsync(string path, object payload)
    {
        return SendAsync(new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        });
    }

    /// <summary>The name of the account the token belongs to.</summary>
    public async Task<string> LoginNameAsync() => (await GetAsync("/user")).GetProperty("login").GetString() ?? "";

    private async Task<JsonElement> SendAsync(HttpRequestMessage request)
    {
        try
        {
            using var response = await _http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new PackageManagerException($"GitHub refused the request ({(int)response.StatusCode}): {text}");

            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new PackageManagerException($"GitHub cannot be reached: {exception.Message}");
        }
        finally
        {
            request.Dispose();
        }
    }

    private static HttpClient CreateClient(string token, HttpMessageHandler? handler)
    {
        var client = new HttpClient(handler ?? new HttpClientHandler())
        {
            BaseAddress = new Uri("https://api.github.com"),
            Timeout = TimeSpan.FromSeconds(30),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("nebra-cli");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
