using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>A string with line breaks ends in the line its last quote is in, for everything that marks it in the editor.</summary>
public sealed class MultilineTokenTests
{
    [Theory]
    [InlineData("local text = {|start|}[[a\nbc]]{|end|}\nprint(text)\n", "\n")]
    [InlineData("local text = {|start|}[[a\r\nbc]]{|end|}\r\nprint(text)\r\n", "\r\n")]
    [InlineData("local text = {|start|}`a\nbc`{|end|}\nprint(text)\n", "\n")]
    [InlineData("local text = {|start|}\"a\\\nbc\"{|end|}\nprint(text)\n", "\n")]
    public async Task ASelectionEndsAtItsLastQuote(string code, string lineBreak)
    {
        Assert.Contains(lineBreak, code);
        await using var session = await LspSession.StartAsync(("src/main.neb", code));
        await session.OpenAsync("src/main.neb");

        var chain = await session.SelectionChainAsync("start");

        Assert.Contains(chain, range => (range.Start.Line, range.Start.Character, range.End.Line, range.End.Character)
            == (session.Location("start").Line, session.Location("start").Character, session.Location("end").Line, session.Location("end").Character));
    }

    [Fact]
    public async Task AnUnexpectedOneIsMarkedAsAWholeAndNamedInOneLine()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "print(1 {|start|}[[a\nbc]]{|end|})\n"));

        var diagnostic = Assert.Single(await session.OpenAsync("src/main.neb"));

        Assert.StartsWith("unexpected `[[a...`\n", diagnostic.Message);
        Assert.Equal((session.Location("end").Line, session.Location("end").Character), (diagnostic.Range.End.Line, diagnostic.Range.End.Character));
    }

    [Fact]
    public async Task AnUnclosedOneIsMarkedInItsFirstLine()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "print({|start|}\"a\\{|end|}\nbc)\n"));

        var diagnostic = Assert.Single(await session.OpenAsync("src/main.neb"), diagnostic => diagnostic.Code?.String == "E0007");

        Assert.Equal((session.Location("end").Line, session.Location("end").Character), (diagnostic.Range.End.Line, diagnostic.Range.End.Character));
    }
}
