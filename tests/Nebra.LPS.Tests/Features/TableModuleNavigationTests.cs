using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// Modules written the way plain Lua writes them, as a table that is filled and returned: their
/// functions are found from every file that imports the module.
/// </summary>
public sealed class TableModuleNavigationTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{ count = 1 }")]
    public async Task FunctionsOfAReturnedTable(string table)
    {
        await using var session = await LspSession.StartAsync(
            ("src/game.neb",
                $$"""
                local M = {{table}}
                --- Starts the game.
                function M.{|start|}start(speed: number): number return speed end
                --- Ends the game.
                function M:{|finish|}finish(): nil print(M.{|own|}start(1)) end
                M.{|pause|}pause = function() end
                return M
                """),
            ("src/main.neb",
                """
                import game from "game"
                local function run()
                    print(game.{|call|}start(2))
                    game:{|method|}finish()
                    game.{|assigned|}pause()
                end
                run()
                """));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        Assert.Equal([session.Location("start")], await session.DefinitionAsync("call"));
        Assert.Equal([session.Location("finish")], await session.DefinitionAsync("method"));
        Assert.Equal([session.Location("pause")], await session.DefinitionAsync("assigned"));
        foreach (var marker in new[] { "call", "own", "start" })
        {
            var hover = await session.HoverAsync(marker);
            Assert.Contains("function M.start(speed: number): number", hover);
            Assert.Contains("Starts the game.", hover);
        }

        Assert.Contains("Ends the game.", await session.HoverAsync("method"));
        Assert.Equal(
            new[] { session.Location("start"), session.Location("own"), session.Location("call") }.ToHashSet(),
            (await session.ReferencesAsync("call", includeDeclaration: true)).ToHashSet());

        var item = await session.PrepareCallHierarchyAsync("call");
        Assert.Equal(["finish", "run"], (await session.IncomingCallsAsync(item!)).Select(call => call.Caller));
    }

    [Fact]
    public async Task ACallShowsTheParametersOfTheFunction()
    {
        await using var session = await LspSession.StartAsync(
            ("src/game.neb", "local M = {}\n--- Starts the game.\nfunction M.start(speed: number, name: string) print(speed, name) end\nfunction M:finish(reason: string) print(reason) end\nreturn M\n"),
            ("src/main.neb", "import game from \"game\"\ngame.start({|function|})\ngame:finish({|method|})\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Equal("start(speed: number, name: string) -> nil", Assert.Single((await session.SignatureHelpAsync("function"))!.Signatures).Label);
        Assert.Equal("finish(reason: string) -> nil", Assert.Single((await session.SignatureHelpAsync("method"))!.Signatures).Label);
    }
}
