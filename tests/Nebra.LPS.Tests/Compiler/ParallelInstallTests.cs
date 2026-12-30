using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Several <c>nebra</c> at once share one cache and one store, also after one of them was killed.</summary>
public sealed class ParallelInstallTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    private void CommitLibraries()
    {
        foreach (var name in new[] { "one", "two" })
            _workspace.Commit($"github.com/own/{name}", "v1.0.0", ("nebra.toml", $"name = \"{name}\"\n"), ("version.txt", "1"));
    }

    private void CreateProject(string directory, string dependencies = "one = \"github:own/one\"\ntwo = \"github:own/two@^1\"\n")
    {
        _workspace.Write($"{directory}/nebra.toml", $"name = \"app\"\n\n[dependencies]\n{dependencies}");
    }

    private void RunAtOnce(params (string Directory, string[] Arguments)[] commands)
    {
        var running = commands.Select(command => _workspace.Begin(command.Directory, command.Arguments)).ToList();
        try
        {
            foreach (var command in running) Assert.True(command.WaitForExit() == 0, command.Output + command.Errors);
        }
        finally
        {
            foreach (var command in running) command.Dispose();
        }
    }

    [Fact]
    public void ProjectsInstallTheSamePackagesAtOnce()
    {
        CommitLibraries();
        var projects = Enumerable.Range(0, 6).Select(number => $"app{number}").ToArray();
        foreach (var project in projects) CreateProject(project);

        RunAtOnce([.. projects.Select(project => (project, new[] { "install" }))]);

        foreach (var project in projects)
        {
            Assert.Equal("1", _workspace.Read($"{project}/nebra_modules/one/version.txt"));
            Assert.Equal("1", _workspace.Read($"{project}/nebra_modules/two/version.txt"));
            Assert.Equal(_workspace.Read("app0/nebra.lock"), _workspace.Read($"{project}/nebra.lock"));
        }
    }

    [Fact]
    public void TemplatesAreFetchedAtOnce()
    {
        CommitLibraries();

        RunAtOnce([.. Enumerable.Range(0, 4).Select(number => (".", new[] { "create", "github:own/one", $"created{number}" }))]);

        foreach (var number in Enumerable.Range(0, 4)) Assert.Equal("1", _workspace.Read($"created{number}/version.txt"));
    }

    [Fact]
    public void PackagesAddedToOneProjectAtOnceAreAllThere()
    {
        CommitLibraries();
        CreateProject("app", "");

        RunAtOnce(("app", ["add", "github:own/one"]), ("app", ["add", "github:own/two"]));

        _workspace.Succeed("app", "install", "--frozen");
        Assert.True(_workspace.Exists("app/nebra_modules/one/version.txt"));
        Assert.True(_workspace.Exists("app/nebra_modules/two/version.txt"));
    }

    [Fact]
    public void WhatAKilledInstallLeftBehindIsNoObstacle()
    {
        CommitLibraries();
        CreateProject("app");
        _workspace.Succeed("app", "install");
        var clone = Path.GetRelativePath(_workspace.Root, Directory.GetDirectories(_workspace.PathOf("home/cache/git"), "one.git", SearchOption.AllDirectories).Single());
        _workspace.Write($"{clone}/packed-refs.lock", "");
        _workspace.Write($"{clone}/refs/heads/main.lock", "");
        _workspace.Write($"{clone}.unfinished-1/HEAD", "");
        foreach (var file in Directory.GetFiles(_workspace.PathOf("home/lock"))) File.WriteAllText(file, "left behind");
        _workspace.Commit("github.com/own/one", null, ("version.txt", "2"));

        _workspace.Succeed("app", "pm", "update");

        Assert.Equal("2", _workspace.Read("app/nebra_modules/one/version.txt"));
        Assert.False(_workspace.Exists($"{clone}/packed-refs.lock"));
        Assert.False(_workspace.Exists($"{clone}.unfinished-1"));
    }

    [Fact]
    public void AnInstallWaitsForTheOneBeforeAndGoesOnWhenThatIsKilled()
    {
        if (OperatingSystem.IsWindows()) return;

        CommitLibraries();
        _workspace.Commit("github.com/own/slow", null,
            ("nebra.toml", $"name = \"slow\"\n[scripts]\npost_install = [\"cd {_workspace.PathOf("app")}; touch reached; test -e ready || sleep 30\"]\n"));
        CreateProject("app", "slow = \"github:own/slow\"\n");
        using var first = _workspace.Begin("app", "install", "--allow-scripts");
        first.WaitForFile("reached");
        using var second = _workspace.Begin("app", "install");
        second.WaitForText("Another nebra is changing the packages of this project");

        first.Signal("KILL");

        Assert.True(second.WaitForExit() == 0, second.Errors);
        _workspace.Write("app/ready", "");
        _workspace.Succeed("app", "install", "--allow-scripts");
    }

    [Fact]
    public void PruningWaitsForAnInstallThatUsesTheCache()
    {
        if (OperatingSystem.IsWindows()) return;

        CommitLibraries();
        _workspace.Commit("github.com/own/slow", null,
            ("nebra.toml", $"name = \"slow\"\n[scripts]\npost_install = [\"touch {_workspace.PathOf("app/reached")}; until test -e {_workspace.PathOf("app/ready")}; do sleep 0.1; done; test -e nebra.toml\"]\n"));
        CreateProject("app", "slow = \"github:own/slow\"\n");
        CreateProject("other");
        using var installing = _workspace.Begin("app", "install", "--allow-scripts");
        installing.WaitForFile("reached");
        using var pruning = _workspace.Begin(".", "pm", "prune");
        pruning.WaitForText("Another nebra is using the cache");
        _workspace.Succeed("other", "install");

        _workspace.Write("app/ready", "");

        Assert.True(installing.WaitForExit() == 0, installing.Errors);
        Assert.True(pruning.WaitForExit() == 0, pruning.Errors);
        Assert.False(_workspace.Exists("home/store"));
    }

    [Fact]
    public void AStoreThatCannotBeWrittenToIsStillInstalledFrom()
    {
        if (OperatingSystem.IsWindows()) return;

        CommitLibraries();
        CreateProject("app");
        _workspace.Succeed("app", "install");
        Directory.Delete(_workspace.PathOf("home/lock"), recursive: true);
        File.SetUnixFileMode(_workspace.Home, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            _workspace.Succeed("app", "install", "--frozen", "--offline");
        }
        finally
        {
            File.SetUnixFileMode(_workspace.Home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
