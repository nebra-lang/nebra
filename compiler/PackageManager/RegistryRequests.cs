using System.Text.Json;

namespace Nebra.PackageManager;

/// <summary>
/// Sends requests to the package registry. A request is an issue in the registry repository,
/// opened with <paramref name="gitHub"/> and answered by its workflow. Without a login it can only
/// be prepared, for <paramref name="openInBrowser"/> to show.
/// </summary>
internal sealed class RegistryRequests(GitHubClient? gitHub, Action<string> openInBrowser)
{
    private const string Marker = "<!-- nebra-registry-request -->";
    private GitHubClient? _gitHub = gitHub;

    /// <summary>
    /// Logs in when a request cannot even be prepared without an account, and returns null when that
    /// fails. Not set where nobody can answer.
    /// </summary>
    public Func<Task<GitHubClient?>>? LogIn { get; init; }

    /// <summary>How long to wait between two looks for the answer.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long to wait for the answer altogether.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(3);

    private static string Repository =>
        Environment.GetEnvironmentVariable("NEBRA_REGISTRY_REPO") is { Length: > 0 } repository ? repository : "nebra-lang/pm-registry";

    /// <summary>
    /// Sends <paramref name="request"/> and waits for its answer. Returns 0 only once the registry
    /// has carried it out: a request that is merely shown in the browser is not sent yet.
    /// </summary>
    public async Task<int> SendAsync(string title, Dictionary<string, string> request)
    {
        var body = $"{Marker}\n```json\n{JsonSerializer.Serialize(request, new JsonSerializerOptions { WriteIndented = true })}\n```\n";
        if (_gitHub == null)
        {
            await Console.Error.WriteLineAsync("error: not logged in to GitHub, so nothing was sent. Run `nebra login` and try again, or submit the request in your browser:");
            openInBrowser($"https://github.com/{Repository}/issues/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}");
            return 1;
        }

        var created = await _gitHub.PostAsync($"/repos/{Repository}/issues", new { title, body });
        var number = created.GetProperty("number").GetInt32();
        Console.WriteLine($"Sent request #{number} to {Repository}, waiting for its answer...");
        return await AwaitAnswerAsync(_gitHub, number);
    }

    /// <summary>
    /// The registry name of a package: <paramref name="name"/> when it is scoped, else the name
    /// under <paramref name="scope"/> or, without one, under the publisher's GitHub account, which
    /// takes a login.
    /// </summary>
    public async Task<string> PackageNameAsync(string name, string? scope)
    {
        scope = scope?.TrimStart('@');
        if (name.StartsWith('@'))
        {
            if (scope != null && !name.StartsWith($"@{scope}/", StringComparison.OrdinalIgnoreCase))
                throw new PackageManagerException($"the package is named '{name}', which is not in the scope '@{scope}'");
        }
        else
        {
            if (scope == null && _gitHub == null && LogIn != null) _gitHub = await LogIn();
            if (scope == null && _gitHub == null)
                throw new PackageManagerException("name the scope with --scope <scope>, or log in with `nebra login` to use your account's");

            name = $"@{scope ?? await _gitHub!.LoginNameAsync()}/{name}";
        }

        PackageName.Require(name);
        return name.ToLowerInvariant();
    }

    /// <summary>
    /// Waits for the registry's workflow to close the request and prints the answer it left. A
    /// connection that fails meanwhile is tried again.
    /// </summary>
    private async Task<int> AwaitAnswerAsync(GitHubClient client, int number)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(Interval);
            if (await AnswerAsync(client, number) is not { } answer) continue;

            Console.WriteLine(answer);
            return answer.StartsWith("✅") ? 0 : 1;
        }

        await Console.Error.WriteLineAsync($"error: no answer yet; see https://github.com/{Repository}/issues/{number}");
        return 1;
    }

    private static async Task<string?> AnswerAsync(GitHubClient client, int number)
    {
        try
        {
            var issue = await client.GetAsync($"/repos/{Repository}/issues/{number}");
            if (issue.GetProperty("state").GetString() != "closed") return null;

            var comments = await client.GetAsync($"/repos/{Repository}/issues/{number}/comments");
            return comments.GetArrayLength() == 0 ? "" : comments[comments.GetArrayLength() - 1].GetProperty("body").GetString() ?? "";
        }
        catch (PackageManagerException)
        {
            return null;
        }
    }
}
