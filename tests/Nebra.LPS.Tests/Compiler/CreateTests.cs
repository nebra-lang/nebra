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

    [Theory]
    [InlineData("./notes.txt", "./notes.txt")]
    [InlineData("notes.txt", "notes.txt")]
    [InlineData("templates/nebra.toml", "templates/nebra.toml")]
    [InlineData("file:notes.txt", "notes.txt")]
    public void AFileThatIsNoSetupScriptIsNoTemplate(string specifier, string path)
    {
        _workspace.Write("work/notes.txt", "notes");
        _workspace.Write("work/templates/nebra.toml", "name = \"template\"\n");

        var result = _workspace.Fail("work", "create", specifier, "game");

        Assert.Equal($"error: '{path}' is a file, but a template is a directory or a setup script (.neb or .lua).", result.Errors.Trim());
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
    public void ACreatedProjectIsReported()
    {
        _workspace.Write("template/src/main.neb", "print(1)\n");

        var result = _workspace.Succeed("work", "create", "../template", "game");

        Assert.Contains($"Project created at {_workspace.PathOf("work/game")}", result.Output);
    }

    [Theory]
    [InlineData("a\nb")]
    [InlineData("tab\there")]
    [InlineData("quote\"and\\slash")]
    [InlineData("bell\u0007")]
    public void AProjectCanBeInitializedInADirectoryWithAnyName(string name)
    {
        if (OperatingSystem.IsWindows()) return;

        Directory.CreateDirectory(_workspace.PathOf(name));

        _workspace.Succeed(name, "init");

        Assert.Equal(name, Nebra.Configuration.ConfigLoader.LoadProject(_workspace.PathOf(name + "/nebra.toml"), out _).Name);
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

    [Theory]
    [InlineData("os.exit(3)", 3)]
    [InlineData("os.exit(false)", 1)]
    [InlineData("error(\"no\")", 1)]
    public void AScriptThatFailsLeavesNothingOfItsProject(string ending, int exitCode)
    {
        _workspace.Write("template/setup.neb", $"fs.writeFile(\"some/half.txt\", \"x\")\nfs.mkdir(\"empty\")\n{ending}\n");
        Directory.CreateDirectory(_workspace.PathOf("work/existing"));

        Assert.Equal(exitCode, _workspace.Run("work", "create", "../template", "game").ExitCode);
        Assert.Equal(exitCode, _workspace.Run("work", "create", "../template", "existing").ExitCode);

        Assert.False(_workspace.Exists("work/game"));
        Assert.Empty(Directory.GetFileSystemEntries(_workspace.PathOf("work/existing")));
    }

    [Theory]
    [InlineData("os.exit(0)")]
    [InlineData("os.exit()")]
    [InlineData("os.exit(true)")]
    public void AScriptMayEndEarly(string ending)
    {
        _workspace.Write("finished/setup.neb", $"fs.writeFile(\"main.neb\", \"x\")\n{ending}\n");
        _workspace.Write("cancelled/setup.neb", $"{ending}\n");

        _workspace.Succeed("work", "create", "../finished", "game");
        _workspace.Succeed("work", "create", "../cancelled", "nothing");

        Assert.Equal("x", _workspace.Read("work/game/main.neb"));
        Assert.False(_workspace.Exists("work/nothing"));
    }

    [Fact]
    public void ASignalLeavesNothingOfAnUnfinishedProject()
    {
        if (OperatingSystem.IsWindows()) return;

        _workspace.Write("template/setup.lua", $"fs.writeFile('half.txt', 'x') fs.writeFile('{_workspace.PathOf("work/reached")}', '') while true do end");
        using var creating = _workspace.Begin("work", "create", "../template", "game");
        creating.WaitForFile("reached");

        creating.Signal("TERM");

        Assert.NotEqual(0, creating.WaitForExit());
        Assert.False(_workspace.Exists("work/game"));
    }

    [Fact]
    public void LinksOfATemplateStayLinksWhenTheyCannotBeFollowed()
    {
        if (OperatingSystem.IsWindows()) return;

        _workspace.Write("template/docs/text.txt", "text");
        File.CreateSymbolicLink(_workspace.PathOf("template/docs/up"), "..");
        File.CreateSymbolicLink(_workspace.PathOf("template/docs/self"), ".");
        File.CreateSymbolicLink(_workspace.PathOf("template/missing"), "nowhere");
        File.CreateSymbolicLink(_workspace.PathOf("template/copy.txt"), "docs/text.txt");
        _workspace.Commit("github.com/own/template", null, ("docs/text.txt", "text"));
        File.CreateSymbolicLink(_workspace.PathOf("remotes/github.com/own/template.git/docs/up"), "..");
        _workspace.Commit("github.com/own/template", null);

        _workspace.Succeed("work", "create", "../template", "local");
        _workspace.Succeed("work", "create", "github:own/template", "fetched");

        Assert.Equal("..", new FileInfo(_workspace.PathOf("work/local/docs/up")).LinkTarget);
        Assert.Equal(".", new FileInfo(_workspace.PathOf("work/local/docs/self")).LinkTarget);
        Assert.Equal("nowhere", new FileInfo(_workspace.PathOf("work/local/missing")).LinkTarget);
        Assert.Null(new FileInfo(_workspace.PathOf("work/local/copy.txt")).LinkTarget);
        Assert.Equal("text", _workspace.Read("work/local/copy.txt"));
        Assert.Equal("..", new FileInfo(_workspace.PathOf("work/fetched/docs/up")).LinkTarget);
    }
}
