using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Builds only remove what an earlier build of the same project wrote.</summary>
public sealed class BuildRecordTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public BuildRecordTests()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\n");
        _workspace.Write("app/src/main.neb", "export local x = 1\n");
        _workspace.Write("app/src/area/extra.neb", "export local y = 1\n");
    }

    public void Dispose() => _workspace.Dispose();

    private string[] Output(string directory = "app/out")
    {
        var root = _workspace.PathOf(directory);
        return Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(root, file).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void TheFirstBuildKeepsWhatIsThereAndSaysSo()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\noutput = \"docs\"\n");
        _workspace.Write("app/docs/written.md", "by hand");
        _workspace.Write("app/docs/pkg/nebra.toml", "name = \"pkg\"\n");
        _workspace.Write("app/docs/pkg/src/part.neb", "print(1)\n");

        var first = _workspace.Succeed("app", "build");
        var second = _workspace.Succeed("app", "build");

        Assert.Equal("Warning: the output directory 'docs' holds files that no known build of this project wrote, so they stay: 'pkg/nebra.toml', 'pkg/src/part.neb', 'written.md'. Delete what an older version of Nebra left there.", first.Errors.Trim());
        Assert.Empty(second.Errors);
        Assert.Equal(["app.d.neb", "area/extra.lua", "main.lua", "pkg/nebra.toml", "pkg/src/part.neb", "written.md"], Output("app/docs"));
    }

    [Fact]
    public void ABuildRemovesWhatAnEarlierOneWrote()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\nsource_maps = true\n[assets]\n\"files\" = \"files\"\n\"note.txt\" = \"\"\n");
        _workspace.Write("app/files/data.txt", "data");
        _workspace.Write("app/note.txt", "note");
        Directory.CreateDirectory(_workspace.PathOf("app/files/empty"));
        Assert.Empty(_workspace.Succeed("app", "build").Errors);
        _workspace.Write("app/out/area/own.txt", "by hand");
        Assert.Equal(["app.d.neb", "area/extra.lua", "area/extra.lua.map", "area/own.txt", "files/data.txt", "main.lua", "main.lua.map", "note.txt"], Output());

        _workspace.Write("app/nebra.toml", "name = \"other\"\n");
        File.Delete(_workspace.PathOf("app/src/area/extra.neb"));
        Assert.Empty(_workspace.Succeed("app", "build").Errors);

        Assert.Equal(["area/own.txt", "main.lua", "other.d.neb"], Output());
        Assert.False(_workspace.Exists("app/out/files"));
        Assert.Equal("app/note.txt", _workspace.Exists("app/note.txt") ? "app/note.txt" : null);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("build --no-clean")]
    [InlineData("build src/area/extra.neb")]
    public void EveryCommandThatWritesTheOutputRecordsIt(string command)
    {
        _workspace.Succeed("app", command.Split(' '));
        Assert.Contains("area/extra.lua", Output());
        File.Delete(_workspace.PathOf("app/src/area/extra.neb"));

        _workspace.Succeed("app", "build", "--no-clean");
        Assert.Contains("area/extra.lua", Output());

        Assert.Empty(_workspace.Succeed("app", "build").Errors);
        Assert.Equal(["app.d.neb", "main.lua"], Output());
    }

    [Fact]
    public void WhatAScriptChangesAfterTheBuildIsStillItsOutput()
    {
        if (OperatingSystem.IsWindows()) return;

        _workspace.Write("app/nebra.toml", "name = \"app\"\n[scripts]\npost_build = [\"for file in $(find out -name '*.lua'); do echo '-- stamped' >> $file; done; echo made > out/made.txt\"]\n");
        _workspace.Succeed("app", "build");
        Assert.EndsWith("-- stamped\n", _workspace.Read("app/out/area/extra.lua"));
        File.Delete(_workspace.PathOf("app/src/area/extra.neb"));

        _workspace.Succeed("app", "build");

        Assert.Equal(["app.d.neb", "made.txt", "main.lua"], Output());
    }

    [Fact]
    public void AFailedBuildRemovesNothing()
    {
        _workspace.Succeed("app", "build");
        _workspace.Write("app/src/main.neb", "local x: number = \"text\"\n");
        File.Delete(_workspace.PathOf("app/src/area/extra.neb"));

        _workspace.Fail("app", "build");

        Assert.Equal(["app.d.neb", "area/extra.lua", "main.lua"], Output());
    }

    [Fact]
    public void TheRecordStaysOutOfTheOutputAndOfGit()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[assets]\n\".\" = \"all\"\n");
        _workspace.Git("app", "init", "-q");

        _workspace.Succeed("app", "build");
        _workspace.Succeed("app", "build");

        Assert.True(_workspace.Exists("app/.nebra/output.json"));
        Assert.DoesNotContain(Output(), file => file.Contains(".nebra/", StringComparison.Ordinal));
        Assert.DoesNotContain(".nebra", _workspace.Git("app", "status", "--porcelain", "--untracked-files=all").Output);
    }

    [Fact]
    public void TheRecordOfAPackageOrTemplateIsNotCopiedAlong()
    {
        _workspace.Succeed("app", "build");
        _workspace.Write("user/nebra.toml", "name = \"user\"\n[dependencies]\napp = \"file:../app\"\n[install]\nlinker = \"copy\"\n");

        _workspace.Succeed("user", "install");
        _workspace.Succeed("", "create", "app", "created");

        Assert.True(_workspace.Exists("user/nebra_modules/app/src/main.neb"));
        Assert.False(_workspace.Exists("user/nebra_modules/app/.nebra"));
        Assert.True(_workspace.Exists("created/src/main.neb"));
        Assert.False(_workspace.Exists("created/.nebra"));
    }

    [Fact]
    public void AnAssetThatLeadsToItselfIsKept()
    {
        if (OperatingSystem.IsWindows()) return;

        _workspace.Write("app/nebra.toml", "name = \"app\"\noutput = \"link\"\n[assets]\n\"files\" = \"files\"\n\"note.txt\" = \"note.txt\"\n");
        _workspace.Write("app/files/data.txt", "data");
        _workspace.Write("app/note.txt", "note");
        Directory.CreateSymbolicLink(_workspace.PathOf("app/link"), ".");

        _workspace.Succeed("app", "build");
        _workspace.Write("app/nebra.toml", "name = \"app\"\noutput = \".\"\n");
        _workspace.Succeed("app", "build");

        Assert.Equal("data", _workspace.Read("app/files/data.txt"));
        Assert.Equal("note", _workspace.Read("app/note.txt"));
    }

    [Fact]
    public void AProjectThatCannotBeWrittenToIsStillBuilt()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;

        _workspace.Write("app/out/kept.txt", "");
        File.SetUnixFileMode(_workspace.PathOf("app"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.Contains("warning: what this build wrote cannot be recorded, so later ones will leave it alone: ", _workspace.Succeed("app", "build").Errors);
        }
        finally
        {
            File.SetUnixFileMode(_workspace.PathOf("app"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.True(_workspace.Exists("app/out/main.lua"));
    }
}
