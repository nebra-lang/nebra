using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>The Language Server Protocol takes <c>\n</c>, <c>\r\n</c> and a lone <c>\r</c> as the end of a line.</summary>
public sealed class LineEndTests
{
    private const string Main = "src/main.neb";

    private const string Source = """
        --- Adds one.
        --- @param value the number
        local function {|declared|}raise(value: number): number
            local text = [[
        first
        second]]
            return value + #text
        end

        print({|used|}raise(1))
        local {|wrong|}wrong: number = "text"
        print(wrong)
        local repeated = ("x"):rep({|argument|}2)

        """;

    private static string With(string lineEnd) => Source.ReplaceLineEndings("\n").Replace("\n", lineEnd);

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public async Task PositionsFollowTheLinesOfTheEditor(string lineEnd)
    {
        await using var session = await LspSession.StartAsync((Main, With(lineEnd)));

        var diagnostics = await session.OpenAsync(Main);

        Assert.Equal(session.Marker("wrong").Position, Assert.Single(diagnostics).Range.Start);
        Assert.Equal(session.Location("declared"), Assert.Single(await session.DefinitionAsync("used")));
        Assert.Contains("Adds one.", await session.HoverAsync("used"));
        Assert.StartsWith("rep(", Assert.Single((await session.SignatureHelpAsync("argument"))!.Signatures).Label);
        Assert.Contains("raise", await session.CompletionLabelsAsync("used"));
        Assert.Contains(await session.FoldingRangesAsync(Main), range => range.StartLine == session.Marker("declared").Position.Line);

        var renamed = session.Apply(await session.RenameEditAsync("used", "increase"))[Main];
        Assert.Equal(session.Text(Main).Replace("raise", "increase"), renamed);
    }

    [Fact]
    public async Task AReversedPairIsTwoLines()
    {
        await using var session = await LspSession.StartAsync((Main, "local a = 1\n\rprint(a)\n\rlocal {|wrong|}b: number = \"text\"\n\rprint(b)\n\r"));

        var diagnostics = await session.OpenAsync(Main);

        Assert.Equal(4, session.Marker("wrong").Position.Line);
        Assert.Equal(session.Marker("wrong").Position, Assert.Single(diagnostics).Range.Start);
    }
}
