using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Installing is all or nothing: what a command could not finish leaves the project as it was.</summary>
public sealed class FailedInstallTests : IDisposable
{
    private const string Manifest = "name = \"app\"\n\n[install]\nallow_scripts = true\n\n[dependencies]\nold = \"github:own/old\"\nother = \"github:own/other\"\n";

    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    /// <summary>A project whose installed packages all have the version 1.</summary>
    private void InstallProject()
    {
        foreach (var name in new[] { "old", "other" }) Commit(name, 1);
        _workspace.Write("app/nebra.toml", Manifest);
        _workspace.Succeed("app", "install");
    }

    private void Commit(string name, int version, string scripts = "")
    {
        _workspace.Commit($"github.com/own/{name}", null, ("nebra.toml", $"name = \"{name}\"\n{scripts}"), ("version.txt", $"{version}"));
    }

    private const string FailingAfterwards = "[scripts]\npost_install = [\"exit 3\"]\n";

    private Dictionary<string, string> State()
    {
        var files = new[] { "nebra.toml", "nebra.lock" }.Where(name => _workspace.Exists($"app/{name}")).ToDictionary(name => name, name => _workspace.Read($"app/{name}"));
        foreach (var entry in Directory.GetFileSystemEntries(_workspace.PathOf("app/nebra_modules")))
            files.Add(entry, File.ReadAllText(Directory.Exists(entry) ? Path.Combine(entry, "version.txt") : entry));
        return files;
    }

    [Theory]
    [InlineData("pre_install")]
    [InlineData("post_install")]
    public void AFailingScriptLeavesTheProjectAsItWasBeforeAdding(string phase)
    {
        InstallProject();
        Commit("new", 1, $"[scripts]\n{phase} = [\"exit 3\"]\n");
        var before = State();

        var result = _workspace.Fail("app", "add", "github:own/new");

        Assert.Equal(before, State());
        Assert.Contains("'new' could not be installed", result.Errors);
        Assert.DoesNotContain("Added", result.Output);
    }

    [Fact]
    public void AFailingScriptLeavesTheProjectAsItWasBeforeUpdating()
    {
        InstallProject();
        Commit("old", 2);
        Commit("other", 2, FailingAfterwards);
        var before = State();

        _workspace.Fail("app", "pm", "update");

        Assert.Equal(before, State());
    }

    [Fact]
    public void AFailingScriptLeavesTheProjectAsItWasBeforeRemoving()
    {
        Commit("old", 1);
        Commit("other", 1, "[scripts]\npost_install = [\"test ! -e ../../fails\"]\n");
        _workspace.Write("app/nebra.toml", Manifest.Replace("allow_scripts = true", "allow_scripts = true\nlinker = \"copy\""));
        _workspace.Succeed("app", "install");
        _workspace.Write("app/fails", "");
        var before = State();

        _workspace.Fail("app", "remove", "old");

        Assert.Equal(before, State());
    }

    [Fact]
    public void AFailingScriptOfAFirstInstallLeavesNothing()
    {
        Commit("old", 1);
        Commit("other", 1, FailingAfterwards);
        _workspace.Write("app/nebra.toml", Manifest);

        _workspace.Fail("app", "install");

        Assert.Equal([_workspace.PathOf("app/nebra.toml")], Directory.GetFileSystemEntries(_workspace.PathOf("app")));
        Assert.Equal(Manifest, _workspace.Read("app/nebra.toml"));
    }

    [Fact]
    public void AFailingScriptBringsBackPackagesOfAScope()
    {
        InstallProject();
        _workspace.Write("app/nebra.toml", Manifest + "\"@own/lib\" = \"github:own/old\"\n");
        _workspace.Succeed("app", "install");
        Commit("new", 1, FailingAfterwards);
        _workspace.Write("app/nebra.toml", Manifest + "\"@new/new\" = \"github:own/new\"\n");

        _workspace.Fail("app", "install");

        Assert.Equal("1", _workspace.Read("app/nebra_modules/@own/lib/version.txt"));
        Assert.False(_workspace.Exists("app/nebra_modules/@new"));
        Assert.False(_workspace.Exists("app/nebra_modules/.replaced"));
    }

    [Fact]
    public void AnInstallThatWasEndedInAScriptIsFinishedByTheNextOne()
    {
        InstallProject();
        _workspace.Write("app/nebra_modules/.replaced/0/version.txt", "1");
        Directory.Delete(_workspace.PathOf("app/nebra_modules/old"));

        _workspace.Succeed("app", "install");

        Assert.Equal("1", _workspace.Read("app/nebra_modules/old/version.txt"));
        Assert.False(_workspace.Exists("app/nebra_modules/.replaced"));
    }

    [Fact]
    public void ASignalInAScriptLeavesTheProjectAsItWas()
    {
        if (OperatingSystem.IsWindows()) return;

        InstallProject();
        Commit("new", 1, $"[scripts]\npost_install = [\"touch {_workspace.PathOf("app/reached")}; sleep 30\"]\n");
        var before = State();
        using var adding = _workspace.Begin("app", "add", "github:own/new");
        adding.WaitForFile("reached");

        adding.Signal("TERM");

        Assert.NotEqual(0, adding.WaitForExit());
        File.Delete(_workspace.PathOf("app/reached"));
        Assert.Equal(before, State());
    }

    [Fact]
    public void ALockfileThatCannotBeWrittenLeavesTheManifestAsItWas()
    {
        Commit("lib", 1);
        _workspace.Write("app/nebra.toml", "name = \"app\"\n");
        Directory.CreateDirectory(_workspace.PathOf("app/nebra.lock"));

        _workspace.Fail("app", "add", "github:own/lib");

        Assert.Equal("name = \"app\"\n", _workspace.Read("app/nebra.toml"));
        Assert.False(_workspace.Exists("app/nebra_modules"));
    }
}
