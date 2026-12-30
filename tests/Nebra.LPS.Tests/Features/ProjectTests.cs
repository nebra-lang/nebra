using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

public sealed class ProjectTests
{
    private const string Config = "name = \"{0}\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\noutput = \"out\"\n";
    private const string ConfigWithTypes = Config + "globals = [\"types\"]\n";

    [Fact]
    public async Task AFileThatCannotBeReadDoesNotStopTheOthers()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "local {|count|}count: number = 1\nprint({|use|}count)\n"));
        File.CreateSymbolicLink(session.FullPath("src/gone.neb"), session.FullPath("nowhere.neb"));

        Assert.Empty(await session.OpenAsync("src/main.neb"));

        Assert.Equal([session.Location("count")], await session.DefinitionAsync("use"));
        Assert.Equal(2, (await session.ReferencesAsync("use", includeDeclaration: true)).Count);
    }

    [Theory]
    [InlineData(".", ".")]
    [InlineData("src/", "./")]
    [InlineData("src", "src")]
    public async Task ProjectsWithTheirOutputNextToTheSourcesAreAnalyzed(string source, string output)
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", $"name = \"app\"\nsource = \"{source}\"\noutput = \"{output}\"\n"),
            ("src/main.neb", "import { size } from \"./other\"\nprint(size)\n"),
            ("src/other.neb", "export local size = 1\n"),
            ("src/wrong.neb", "local size: string = 1\nprint(size)\n"));

        Assert.Empty(await session.OpenAsync("src/main.neb"));

        Assert.NotEmpty(await session.PublishedDiagnostics("src/wrong.neb"));
    }

    [Fact]
    public async Task ANestedProjectIsCompiledWithItsOwnConfiguration()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "print(toolValue)\n"),
            ("src/plugin/nebra.toml", string.Format(ConfigWithTypes, "plugin")),
            ("src/plugin/types/ambient.d.neb", "declare toolValue: number\n"),
            ("src/plugin/src/tool.neb", "local value: number = toolValue\nprint(value)\n"));

        Assert.Empty(await session.OpenAsync("src/plugin/src/tool.neb"));
        Assert.NotEmpty(await session.OpenAsync("src/main.neb"));
    }

    [Fact]
    public async Task TheEnclosingProjectLeavesANestedProjectsFilesAlone()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "print(1)\n"),
            ("src/plugin/nebra.toml", string.Format(ConfigWithTypes, "plugin")),
            ("src/plugin/types/ambient.d.neb", "declare toolValue: number\n"),
            ("src/plugin/src/tool.neb", "local value: number = toolValue\nprint(value)\n"));

        await session.OpenAsync("src/main.neb");

        Assert.Empty(await session.PublishedDiagnostics("src/plugin/src/tool.neb"));
    }

    [Fact]
    public async Task EveryWorkspaceFolderIsAProjectOfItsOwn()
    {
        await using var session = await LspSession.StartAsync(
            ["game", "server"],
            ("game/nebra.toml", string.Format(ConfigWithTypes, "game")),
            ("game/types/ambient.d.neb", "declare toolValue: number\n"),
            ("game/src/main.neb", "local value: number = toolValue\nprint(value)\n"),
            ("server/nebra.toml", string.Format(Config, "server")),
            ("server/src/main.neb", "print(toolValue)\n"));

        Assert.Empty(await session.OpenAsync("game/src/main.neb"));
        Assert.NotEmpty(await session.OpenAsync("server/src/main.neb"));
    }

    [Fact]
    public async Task WorkspaceSymbolsSearchEveryProject()
    {
        await using var session = await LspSession.StartAsync(
            ["game", "server"],
            ("game/nebra.toml", string.Format(Config, "game")),
            ("game/src/main.neb", "local function spawnPlayer(): nil\nend\n\nspawnPlayer()\n"),
            ("server/nebra.toml", string.Format(Config, "server")),
            ("server/src/main.neb", "local function spawnServer(): nil\nend\n\nspawnServer()\n"));

        await session.OpenAsync("game/src/main.neb");
        var names = (await session.WorkspaceSymbolsAsync("spawn")).Select(symbol => symbol.Name).Order().ToList();

        Assert.Equal(["spawnPlayer", "spawnServer"], names);
    }

    [Fact]
    public async Task ANewProjectConfigurationTakesOverItsOpenFiles()
    {
        await using var session = await LspSession.StartAsync(
            ("plugin/types/ambient.d.neb", "declare toolValue: number\n"),
            ("plugin/src/tool.neb", "local value: number = toolValue\nprint(value)\n"));

        Assert.NotEmpty(await session.OpenAsync("plugin/src/tool.neb"));

        var next = session.NextDiagnostics("plugin/src/tool.neb");
        session.ChangeOnDisk(("plugin/nebra.toml", string.Format(ConfigWithTypes, "plugin")));

        Assert.Empty(await next);
    }

    [Fact]
    public void FindingProjectsDoesNotFollowLinksOutOfTheWorkspace()
    {
        var outside = Directory.CreateTempSubdirectory("nebra-outside").FullName;
        File.WriteAllText(Path.Combine(outside, "nebra.toml"), string.Format(Config, "outside"));
        var workspace = Directory.CreateTempSubdirectory("nebra-linked").FullName;
        Directory.CreateDirectory(Path.Combine(workspace, "game"));
        File.WriteAllText(Path.Combine(workspace, "game", "nebra.toml"), string.Format(Config, "game"));
        Directory.CreateSymbolicLink(Path.Combine(workspace, "game", "drive"), outside);
        Directory.CreateSymbolicLink(Path.Combine(workspace, "loop"), workspace);

        var projects = new NebraWorkspace();
        projects.Initialize(workspace, [workspace]);

        var roots = projects.AllProjects().Select(project => project.RootPath).ToList();
        Assert.Contains(Path.Combine(workspace, "game"), roots);
        Assert.DoesNotContain(roots, root => root != null && root.Contains("drive"));
        Assert.DoesNotContain(roots, root => root != null && root.Contains("loop"));
    }
}
