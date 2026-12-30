using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Install scripts work on files of their project; the store keeps every package as it was fetched.</summary>
public sealed class InstallScriptTests : IDisposable
{
    private const string Library = "github.com/own/lib";
    private const string Manifest = "[dependencies]\nlib = \"github:own/lib\"\n";

    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    private void Commit(string scripts, params (string Name, string Content)[] files)
    {
        _workspace.Commit(Library, null, [("nebra.toml", $"name = \"lib\"\n[scripts]\n{scripts}\n"), ("init.lua", "return {}\n"), .. files]);
    }

    private void CreateProjects(params string[] names)
    {
        foreach (var name in names) _workspace.Write($"{name}/nebra.toml", Manifest);
    }

    [Theory]
    [InlineData("pre_install")]
    [InlineData("post_install")]
    public void AChangedPackageIsReportedWhenItsScriptsDidNotRun(string phase)
    {
        Commit($"{phase} = [\"echo changed\"]");
        CreateProjects("app");
        _workspace.Succeed("app", "install");

        _workspace.Write("app/nebra_modules/lib/init.lua", "return { changed = true }\n");

        Assert.Contains("were changed after they were fetched", _workspace.Fail("app", "install", "--frozen").Errors);
        Assert.Contains("integrity mismatch", _workspace.Fail("app", "install", "--allow-scripts").Errors);
    }

    [Theory]
    [InlineData("pre_install")]
    [InlineData("post_install")]
    public void ScriptsChangeOnlyTheFilesOfTheirProject(string phase)
    {
        Commit($"{phase} = [\"echo built > built.txt\", \"echo 'return 1' > init.lua\"]");
        CreateProjects("app", "other");

        _workspace.Succeed("app", "install", "--allow-scripts");
        _workspace.Succeed("other", "install");

        Assert.Equal("built", _workspace.Read("app/nebra_modules/lib/built.txt").Trim());
        Assert.False(_workspace.Exists("other/nebra_modules/lib/built.txt"));
        Assert.Equal("return {}\n", _workspace.Read("other/nebra_modules/lib/init.lua"));
        Assert.Equal(_workspace.Read("other/nebra.lock"), _workspace.Read("app/nebra.lock"));
    }

    [Theory]
    [InlineData("pre_install")]
    [InlineData("post_install")]
    public void AFailedScriptLeavesNoChangedFiles(string phase)
    {
        Commit($"{phase} = [\"echo half > built.txt\", \"exit 3\"]");
        CreateProjects("app", "other");

        _workspace.Fail("app", "install", "--allow-scripts");
        _workspace.Succeed("other", "install");

        Assert.False(_workspace.Exists("app/nebra_modules"));
        Assert.False(_workspace.Exists("other/nebra_modules/lib/built.txt"));
    }

    [Fact]
    public void AFailedScriptBringsBackWhatEarlierScriptsMade()
    {
        Commit("post_install = [\"test ! -e ../../fails\", \"echo built > built.txt\"]");
        CreateProjects("app");
        _workspace.Succeed("app", "install", "--allow-scripts");
        _workspace.Write("app/fails", "");

        _workspace.Fail("app", "install", "--allow-scripts");

        Assert.Equal("built", _workspace.Read("app/nebra_modules/lib/built.txt").Trim());
        Assert.False(_workspace.Exists("app/nebra_modules/.replaced"));
        _workspace.Succeed("app", "install", "--frozen");
    }

    [Fact]
    public void ScriptsStartFromTheFetchedFilesEveryTime()
    {
        Commit("pre_install = [\"echo line >> lines.txt\"]");
        CreateProjects("app");

        _workspace.Succeed("app", "install", "--allow-scripts");
        _workspace.Succeed("app", "install", "--allow-scripts");

        Assert.Equal("line", _workspace.Read("app/nebra_modules/lib/lines.txt").Trim());
    }

    [Fact]
    public void WhatScriptsMadeStaysInAnInstallWithoutThem()
    {
        Commit("post_install = [\"echo built > built.txt\"]");
        CreateProjects("app");
        _workspace.Succeed("app", "install", "--allow-scripts=lib");

        var output = _workspace.Succeed("app", "install", "--frozen").Output;

        Assert.True(_workspace.Exists("app/nebra_modules/lib/built.txt"));
        Assert.DoesNotContain("skipped", output);
    }

    [Fact]
    public void WhatScriptsMadeIsCheckedAsWell()
    {
        Commit("post_install = [\"echo built > built.txt\"]");
        CreateProjects("app");
        _workspace.Succeed("app", "install", "--allow-scripts");

        _workspace.Write("app/nebra_modules/lib/built.txt", "changed");

        Assert.Contains("were changed after the scripts of 'lib' ran", _workspace.Fail("app", "install").Errors);
        Assert.Equal("changed", _workspace.Read("app/nebra_modules/lib/built.txt"));
        _workspace.Succeed("app", "install", "--allow-scripts=lib");
        Assert.Equal("built", _workspace.Read("app/nebra_modules/lib/built.txt").Trim());
    }

    [Fact]
    public void ANewCommitNeedsItsOwnPermission()
    {
        Commit("post_install = [\"echo built > built.txt\"]");
        CreateProjects("app");
        _workspace.Succeed("app", "install", "--allow-scripts");
        Commit("post_install = [\"echo built > built.txt\"]", ("version.txt", "2"));

        var output = _workspace.Succeed("app", "pm", "update").Output;

        Assert.Contains("lib: post_install (1 cmd)", output);
        Assert.Equal("2", _workspace.Read("app/nebra_modules/lib/version.txt"));
        Assert.False(_workspace.Exists("app/nebra_modules/lib/built.txt"));
        Assert.False(_workspace.Exists("app/nebra_modules/.scripts"));
    }

    [Fact]
    public void WhatAnEarlierVersionChangedInTheStoreIsFetchedAgain()
    {
        Commit("post_install = [\"echo built > built.txt\"]");
        CreateProjects("app");
        _workspace.Succeed("app", "install");
        var integrity = Directory.GetFiles(_workspace.PathOf("home/store"), "*.integrity", SearchOption.AllDirectories).Single();
        File.Delete(integrity);
        _workspace.Write("app/nebra_modules/lib/built.txt", "");

        _workspace.Succeed("app", "install", "--frozen", "--offline");

        Assert.False(_workspace.Exists("app/nebra_modules/lib/built.txt"));
        Assert.True(File.Exists(integrity));
    }

    [Fact]
    public void ScriptsOfALocalPackageRunInItsDirectory()
    {
        _workspace.Write("part/nebra.toml", "name = \"part\"\n[scripts]\npre_install = [\"echo built > built.txt\"]\n");
        _workspace.Write("app/nebra.toml", "[dependencies]\npart = \"file:../part\"\n");

        _workspace.Succeed("app", "install", "--allow-scripts");

        Assert.True(_workspace.Exists("part/built.txt"));
        Assert.True(_workspace.Exists("app/nebra_modules/part/built.txt"));
    }

    [Fact]
    public void ACopyHoldsLinkedDirectoriesAndLinksToNothing()
    {
        if (OperatingSystem.IsWindows()) return;

        _workspace.Commit(Library, null, ("nebra.toml", "name = \"lib\"\n"), ("source/init.lua", "return 1\n"));
        Directory.CreateSymbolicLink(_workspace.PathOf($"remotes/{Library}.git/alias"), "source");
        File.CreateSymbolicLink(_workspace.PathOf($"remotes/{Library}.git/nothing"), "missing");
        _workspace.Commit(Library, null);
        _workspace.Write("app/nebra.toml", Manifest + "[install]\nlinker = \"copy\"\n");

        _workspace.Succeed("app", "install");
        _workspace.Succeed("app", "install", "--frozen");

        Assert.Equal("return 1\n", _workspace.Read("app/nebra_modules/lib/alias/init.lua"));
        Assert.Equal("return 1\n", _workspace.Read("app/nebra_modules/lib/source/init.lua"));
        Assert.Equal("missing", new FileInfo(_workspace.PathOf("app/nebra_modules/lib/nothing")).LinkTarget);
    }

    [Fact]
    public void APackageIsCopiedIntoAProjectBelowIt()
    {
        _workspace.Write("lib/nebra.toml", "name = \"lib\"\n");
        _workspace.Write("lib/example/nebra.toml", "[dependencies]\nlib = \"file:..\"\n[install]\nlinker = \"copy\"\n");

        _workspace.Succeed("lib/example", "install");
        _workspace.Succeed("lib/example", "install");

        Assert.True(_workspace.Exists("lib/example/nebra_modules/lib/example/nebra.toml"));
        Assert.False(_workspace.Exists("lib/example/nebra_modules/lib/example/nebra_modules"));
    }
}
