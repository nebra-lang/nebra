using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Commands started below the directory of the project they are about.</summary>
public sealed class ProjectDirectoryTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public ProjectDirectoryTests()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[scripts]\npost_build = [\"echo done > built.txt\"]\n[assets]\n\"asset.txt\" = \"asset.txt\"\n");
        _workspace.Write("app/asset.txt", "");
        _workspace.Write("app/src/deep/part.neb", "export local part = 1");
        _workspace.Write("app/src/main.neb", "import { part } from \"deep/part\"\nprint(part)");
        _workspace.Write("app/tests/part_test.neb", "import { it, expect } from \"nebra:test\"\nit(\"works\", function()\n    expect(1):toBe(1)\nend)");
    }

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void BuildAndRunWorkBelowTheProject()
    {
        _workspace.Succeed("app/src/deep", "build");

        Assert.True(_workspace.Exists("app/out/deep/part.lua"));
        Assert.True(_workspace.Exists("app/out/asset.txt"));
        Assert.True(_workspace.Exists("app/built.txt"));
        Assert.Equal("1", _workspace.Succeed("app/src/deep", "run").Output.Trim());
        Assert.False(_workspace.Exists("app/src/deep/out"));
    }

    [Fact]
    public void OtherCommandsWorkBelowTheProject()
    {
        _workspace.Write("lib/nebra.toml", "name = \"lib\"");
        _workspace.Write("lib/init.neb", "export local x = 1");

        _workspace.Succeed("app/tests", "test", "part_test.neb");
        _workspace.Succeed("app/src", "docs", "--out", "deep/docs");
        _workspace.Succeed("app/src", "add", "file:../../lib");

        Assert.True(_workspace.Exists("app/src/deep/docs"));
        Assert.Contains("lib = \"file:../lib\"", _workspace.Read("app/nebra.toml"));
        Assert.True(_workspace.Exists("app/nebra_modules/lib/init.neb"));

        _workspace.Succeed("app/src", "remove", "lib");
        Assert.False(_workspace.Exists("app/nebra_modules/lib"));
    }

    [Fact]
    public void InitStartsAProjectOfItsOwn()
    {
        Directory.CreateDirectory(_workspace.PathOf("app/packages/new"));

        _workspace.Succeed("app/packages/new", "init");

        Assert.True(_workspace.Exists("app/packages/new/nebra.toml"));
        Assert.Contains("takes no arguments, but got 'other'", _workspace.Fail("app/packages/new", "init", "other").Errors);
    }

    [Fact]
    public void InitIgnoresItsDirectoriesNextToSimilarNames()
    {
        _workspace.Write("new/.gitignore", "layout/\nmy_nebra_modules/");

        _workspace.Succeed("new", "init");

        Assert.Equal(["layout/", "my_nebra_modules/", "out/", "nebra_modules/"], _workspace.Read("new/.gitignore").Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData("compile", "/p/src", "/p", "--out bin/app", "--out src/bin/app")]
    [InlineData("compile", "/p/src", "/p", "--name bin/app", "--name bin/app")]
    [InlineData("docs", "/p/src", "/p", "--out /site", "--out /site")]
    [InlineData("add", "/p/src", "/p", "file:../lib/ --dev", "file:lib/ --dev")]
    [InlineData("add", "/p/src", "/p", "github:own/lib", "github:own/lib")]
    [InlineData("test", "/p/src", "/p", "missing_test.neb", "missing_test.neb")]
    public void PathsAreMadeRelativeToTheProject(string command, string from, string to, string arguments, string expected)
    {
        Assert.Equal(expected.Split(' '), ProjectDirectory.Rebase(command, arguments.Split(' '), from, to));
    }
}
