using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>A documentation comment belongs to the declaration directly below it and to no other one in that line.</summary>
public sealed class DocCommentLineTests
{
    private const string Source = """
        --- About the point.
        export interface {|point|}Point {|x|}x: number {|y|}y: number method {|move|}move(by: number) end

        --- About the level.
        enum {|level|}Level {|low|}Low {|high|}High end

        --- About the counter.
        class {|counter|}Counter {|count|}count: number = 0 function {|bump|}bump() end end

        --- About the text.
        extend string function {|shout|}shout(): string return self end end

        --- About go.
        function {|go|}go() end function {|stop|}stop() end

        interface Box
            --- The size.
            {|size|}size: number {|weight|}weight: number
        end

        class Shelf
            --- How wide.
            protected static {|wide|}wide: number = 0
            --- How deep.
            @side(server) {|deep|}deep: number = 0
            --- How high.
            @overload(
                "(a)"
            )
            {|tall|}tall: number = 0
        end

        go()
        stop()
        """;

    private static async Task<string> HoverAsync(string marker)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Source));
        await session.OpenAsync("src/main.neb");
        return await session.HoverAsync(marker) ?? "";
    }

    [Theory]
    [InlineData("point", "About the point.")]
    [InlineData("level", "About the level.")]
    [InlineData("counter", "About the counter.")]
    [InlineData("go", "About go.")]
    [InlineData("size", "The size.")]
    [InlineData("wide", "How wide.")]
    [InlineData("deep", "How deep.")]
    [InlineData("tall", "How high.")]
    public async Task TheFirstDeclarationOfALineHasTheComment(string marker, string comment)
    {
        Assert.Contains(comment, await HoverAsync(marker));
    }

    [Theory]
    [InlineData("x")]
    [InlineData("y")]
    [InlineData("move")]
    [InlineData("low")]
    [InlineData("high")]
    [InlineData("count")]
    [InlineData("bump")]
    [InlineData("shout")]
    [InlineData("stop")]
    [InlineData("weight")]
    public async Task ADeclarationBehindAnotherOneHasNone(string marker)
    {
        var hover = await HoverAsync(marker);

        Assert.NotEmpty(hover);
        Assert.DoesNotContain("About", hover);
        Assert.DoesNotContain("The size.", hover);
    }

    [Fact]
    public async Task ACommentIsNotRenamedWithAParameterBehindItsDeclaration()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", """
            --- @param {|documented|}value The value
            function go({|first|}value: number) print({|firstUse|}value) end function stop({|second|}value: number) print({|secondUse|}value) end
            go(1)
            stop(1)
            """));
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("documented"), session.Location("first"), session.Location("firstUse")], await session.RenameAsync("first", "amount"));
        Assert.Equal([session.Location("second"), session.Location("secondUse")], await session.RenameAsync("second", "amount"));
    }
}
