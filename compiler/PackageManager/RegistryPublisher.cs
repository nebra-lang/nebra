using System.Diagnostics;
using System.Text.RegularExpressions;
using Nebra.Configuration;

namespace Nebra.PackageManager;

/// <summary>
/// Publishes and unpublishes packages and manages the owners of a scope, with requests to the
/// package registry. GitHub tells the registry who a request comes from.
/// </summary>
public static class RegistryPublisher
{
    /// <summary><c>nebra publish</c>: publishes the project in the current directory.</summary>
    public static Task<int> PublishAsync(string? scope, string? description)
    {
        return RunAsync(async requests =>
        {
            var project = Environment.CurrentDirectory;
            var name = ProjectName(project) ?? throw new PackageManagerException("publishing needs a nebra.toml with a `name` in the current directory");
            var (repository, subdirectory) = await RepositoryOfAsync(project);
            var package = await requests.PackageNameAsync(name, scope);

            var request = new Dictionary<string, string> { ["action"] = "publish", ["package"] = package, ["repo"] = repository };
            if (subdirectory.Length > 0) request["subdir"] = subdirectory;
            if (!string.IsNullOrWhiteSpace(description)) request["description"] = description;
            return await requests.SendAsync($"publish {package}", request);
        });
    }

    /// <summary><c>nebra unpublish [package]</c>: removes a package, by default the current project's.</summary>
    public static Task<int> UnpublishAsync(string? package, string? scope)
    {
        return RunAsync(async requests =>
        {
            var name = package ?? ProjectName(Environment.CurrentDirectory)
                ?? throw new PackageManagerException("name the package to unpublish, such as `nebra unpublish @scope/name`");
            var published = await requests.PackageNameAsync(name, scope);
            return await requests.SendAsync($"unpublish {published}", new Dictionary<string, string> { ["action"] = "unpublish", ["package"] = published });
        });
    }

    /// <summary><c>nebra scope add-owner|remove-owner &lt;scope&gt; &lt;user&gt;</c>.</summary>
    public static Task<int> ChangeOwnerAsync(bool adding, string scope, string user)
    {
        var action = adding ? "add-owner" : "remove-owner";
        var request = new Dictionary<string, string> { ["action"] = action, ["scope"] = scope.TrimStart('@'), ["user"] = user };
        return RunAsync(requests => requests.SendAsync($"{action} @{scope.TrimStart('@')} {user}", request));
    }

    private static async Task<int> RunAsync(Func<RegistryRequests, Task<int>> command)
    {
        try
        {
            var token = await TokenAsync();
            return await command(new RegistryRequests(token == null ? null : new GitHubClient(token), OpenInBrowser)
            {
                LogIn = Console.IsInputRedirected || Console.IsOutputRedirected ? null : LogInAsync,
            });
        }
        catch (PackageManagerException exception)
        {
            await Console.Error.WriteLineAsync($"error: {exception.Message}");
            return 1;
        }
    }

    private static async Task<GitHubClient?> LogInAsync()
    {
        Console.WriteLine("Without --scope the package belongs to your GitHub account, so log in first.");
        if (await GitHubLogin.LoginAsync() != 0) return null;
        return await GitHubLogin.TokenAsync() is { } token ? new GitHubClient(token) : null;
    }

    /// <summary>The name in the <c>nebra.toml</c> of <paramref name="project"/>, or <c>null</c> when there is none.</summary>
    private static string? ProjectName(string project)
    {
        var name = PackageManifest.Load(project)?.Name;
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private static void OpenInBrowser(string url)
    {
        Console.WriteLine(url);
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            Console.WriteLine("(the browser could not be opened; copy the link above)");
        }
    }

    /// <summary>
    /// The GitHub repository a project is published from, the <c>origin</c> remote of its git
    /// repository, and the directory of the repository the project is in, empty at its root.
    /// </summary>
    private static async Task<(string Repository, string Subdir)> RepositoryOfAsync(string project)
    {
        var (rootCode, root, _) = await GitRunner.RunAsync(project, "rev-parse", "--show-toplevel");
        if (rootCode != 0) throw new PackageManagerException("a package is published from a git repository");

        var subdir = Path.GetRelativePath(Path.GetFullPath(root.Trim()), Path.GetFullPath(project)).Replace('\\', '/');
        if (subdir == ".") subdir = "";

        var (remoteCode, remote, _) = await GitRunner.RunAsync(project, "remote", "get-url", "origin");
        var match = Regex.Match(remote.Trim(), @"github\.com[:/](?<owner>[^/]+)/(?<repo>[^/]+?)(\.git)?/?$");
        if (remoteCode != 0 || !match.Success) throw new PackageManagerException("the repository's origin has to be a GitHub repository");

        return ($"https://github.com/{match.Groups["owner"].Value}/{match.Groups["repo"].Value}", subdir);
    }

    private static async Task<string?> TokenAsync()
    {
        foreach (var variable in new[] { "GITHUB_TOKEN", "GH_TOKEN" })
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } token) return token;
        }

        if (await GitHubLogin.TokenAsync() is { } stored) return stored;

        try
        {
            var start = new ProcessStartInfo("gh", "auth token") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var process = Process.Start(start);
            if (process == null) return null;
            var output = (await process.StandardOutput.ReadToEndAsync()).Trim();
            await process.WaitForExitAsync();
            return process.ExitCode == 0 && output.Length > 0 ? output : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
