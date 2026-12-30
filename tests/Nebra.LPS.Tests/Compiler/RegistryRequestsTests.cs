using System.Net;
using System.Text.Json;
using Nebra.PackageManager;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Requests to the package registry, against a GitHub that only exists in the test.</summary>
public sealed class RegistryRequestsTests
{
    private static readonly Dictionary<string, string> Request = new() { ["action"] = "publish", ["package"] = "@own/lib" };

    private readonly List<string> _opened = [];

    /// <summary>Answers the requests to GitHub in turn; <c>null</c> stands for a connection that fails.</summary>
    private sealed class FakeGitHub(params string?[] answers) : HttpMessageHandler
    {
        private readonly Queue<string?> _answers = new(answers);

        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath} {body}".TrimEnd());
            var answer = _answers.Dequeue() ?? throw new HttpRequestException("no network");
            return answer.StartsWith("401", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("bad credentials") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) };
        }
    }

    private RegistryRequests Requests(FakeGitHub? gitHub, Func<Task<GitHubClient?>>? logIn = null)
    {
        return new RegistryRequests(gitHub == null ? null : new GitHubClient("token", gitHub), _opened.Add)
        {
            Interval = TimeSpan.Zero, Patience = TimeSpan.FromSeconds(20), LogIn = logIn,
        };
    }

    private static string Comments(string body) => JsonSerializer.Serialize(new[] { new { body } });

    [Theory]
    [InlineData("✅ published", 0)]
    [InlineData("❌ the scope belongs to someone else", 1)]
    public async Task TheAnswerOfTheRegistryDecides(string answer, int exitCode)
    {
        var gitHub = new FakeGitHub("{\"number\": 7}", "{\"state\": \"open\"}", null, "{\"state\": \"closed\"}", Comments(answer));

        Assert.Equal(exitCode, await Requests(gitHub).SendAsync("publish @own/lib", Request));
        Assert.StartsWith("POST /repos/", gitHub.Requests[0]);
        Assert.Contains("@own/lib", gitHub.Requests[0]);
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task WithoutALoginNothingIsSentAndThatIsAFailure()
    {
        Assert.Equal(1, await Requests(null).SendAsync("publish @own/lib", Request));
        Assert.Contains("/issues/new?title=publish%20%40own%2Flib", Assert.Single(_opened));
    }

    [Fact]
    public async Task AConnectionThatFailsIsAnErrorAndNoCrash()
    {
        var failure = await Assert.ThrowsAsync<PackageManagerException>(() => Requests(new FakeGitHub((string?)null)).SendAsync("publish @own/lib", Request));
        Assert.Contains("GitHub cannot be reached: no network", failure.Message);

        failure = await Assert.ThrowsAsync<PackageManagerException>(() => Requests(new FakeGitHub("401")).PackageNameAsync("lib", null));
        Assert.Contains("GitHub refused the request (401): bad credentials", failure.Message);
    }

    [Theory]
    [InlineData("lib", null, "@someone/lib")]
    [InlineData("Lib", "my-org", "@my-org/lib")]
    [InlineData("lib", "@my-org", "@my-org/lib")]
    [InlineData("@my-org/lib", null, "@my-org/lib")]
    [InlineData("@my-org/lib", "My-Org", "@my-org/lib")]
    public async Task APackageIsPublishedUnderItsScopeOrTheAccount(string name, string? scope, string expected)
    {
        Assert.Equal(expected, await Requests(new FakeGitHub("{\"login\": \"Someone\"}")).PackageNameAsync(name, scope));
    }

    [Fact]
    public async Task ANameThatNeedsTheAccountStartsTheLogin()
    {
        var gitHub = new FakeGitHub("{\"login\": \"Someone\"}", "{\"number\": 7}", "{\"state\": \"closed\"}", Comments("✅ published"));
        var logins = 0;
        var requests = Requests(null, () =>
        {
            logins++;
            return Task.FromResult<GitHubClient?>(new GitHubClient("token", gitHub));
        });

        Assert.Equal("@someone/lib", await requests.PackageNameAsync("lib", null));
        Assert.Equal(0, await requests.SendAsync("publish @someone/lib", Request));
        Assert.Equal(1, logins);
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task ALoginThatFailsOrIsNotNeededSendsNothing()
    {
        await Assert.ThrowsAsync<PackageManagerException>(() => Requests(null, () => Task.FromResult<GitHubClient?>(null)).PackageNameAsync("lib", null));

        var unneeded = Requests(null, () => throw new InvalidOperationException("no login is needed"));
        Assert.Equal("@my-org/lib", await unneeded.PackageNameAsync("lib", "my-org"));
        Assert.Equal("@my-org/lib", await unneeded.PackageNameAsync("@my-org/lib", null));
    }

    [Theory]
    [InlineData("@other/lib", "my-org", "not in the scope '@my-org'")]
    [InlineData("lib", null, "`nebra login`")]
    [InlineData("../lib", "my-org", "not a valid package name")]
    public async Task ANameThatCannotBePublishedIsAnError(string name, string? scope, string message)
    {
        var failure = await Assert.ThrowsAsync<PackageManagerException>(() => Requests(null).PackageNameAsync(name, scope));

        Assert.Contains(message, failure.Message);
    }
}
