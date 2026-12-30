using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

public sealed class CreateTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public CreateTests() => Directory.CreateDirectory(_workspace.PathOf("work"));

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("../missing/setup.neb")]
    [InlineData("./nope")]
    [InlineData("setup.lua")]
    [InlineData("templates/setup.neb")]
    public void AMissingPathIsNotLookedUpInTheRegistry(string path)
    {
        var result = _workspace.Fail("work", "create", path, "game");

        Assert.Contains($"error: '{path}' does not exist.", result.Errors);
        Assert.DoesNotContain("registry", result.Errors);
        Assert.False(_workspace.Exists("work/game"));
    }

    [Fact]
    public void AFailureLeavesNoEmptyDirectory()
    {
        _workspace.Write("broken/setup.neb", "local x: number = \"text\"");
        Directory.CreateDirectory(_workspace.PathOf("work/existing"));

        _workspace.Fail("work", "create", "github:own/nope", "game");
        _workspace.Fail("work", "create", "../broken", "game");
        _workspace.Fail("work", "create", "../broken", "existing");

        Assert.False(_workspace.Exists("work/game"));
        Assert.True(_workspace.Exists("work/existing"));
    }

    [Fact]
    public void OnlyTheBuildOutputOfALocalTemplateIsLeftOut()
    {
        _workspace.Write("template/out/main.lua", "");
        _workspace.Write("template/nested/out/data.txt", "");
        _workspace.Commit("github.com/own/template", null, ("out/keep.txt", ""));

        _workspace.Succeed("work", "create", "../template", "local");
        _workspace.Succeed("work", "create", "github:own/template", "fetched");

        Assert.False(_workspace.Exists("work/local/out"));
        Assert.True(_workspace.Exists("work/local/nested/out/data.txt"));
        Assert.True(_workspace.Exists("work/fetched/out/keep.txt"));
    }

    [Fact]
    public void ASetupScriptCanImportItsNeighbours()
    {
        _workspace.Write("template/names.neb", "export local fileName = \"made.txt\"");
        _workspace.Write("template/setup.neb", """
            import { fileName } from "names"
            local file = io.open(fileName, "w")
            if file ~= nil then
                file:write("made")
                file:close()
            end
            """);

        _workspace.Succeed("work", "create", "../template", "game");

        Assert.Equal("made", _workspace.Read("work/game/made.txt"));
        Assert.False(_workspace.Exists("work/game/setup.neb"));
    }
}
