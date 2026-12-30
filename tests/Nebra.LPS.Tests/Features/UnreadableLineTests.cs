using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>What the parser makes of a line it cannot read is no reason for further errors in the editor.</summary>
public sealed class UnreadableLineTests
{
    [Theory]
    [InlineData("export function show(function: number): string return \"x\" end")]
    [InlineData("local function pad(function: string, width: number) end")]
    [InlineData("function :foo() end")]
    [InlineData("export function () return 1 end")]
    [InlineData("export  size = 1")]
    [InlineData("for x in do print(x) end")]
    [InlineData("export local : string = \"x\"")]
    [InlineData("print(new Point().x)\nlocal function covered(x: ): string\n    print(first)\nend")]
    [InlineData("local function text(): string\n     \"own\"\nend")]
    [InlineData("class Shape\n    abstract function (): number\nend")]
    [InlineData("local list = { 1 }\nlist.1 = 2\nprint(list)")]
    public async Task OnlyTheSyntaxErrorIsShown(string code)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "export local first: number = 1\nclass Point\n    x: number = 1\nend\n" + code + "\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");

        Assert.Equal(["E0002"], diagnostics.Select(diagnostic => diagnostic.Code?.String));
    }

    [Fact]
    public async Task TheMistakesInOtherLinesStay()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "local first: number = \"text\"\nlocal second = = missing\nlocal third: string = 5\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");

        Assert.Equal(["0: E2001", "1: E0002", "2: E2001"], diagnostics.OrderBy(diagnostic => diagnostic.Range.Start.Line).Select(diagnostic => $"{diagnostic.Range.Start.Line}: {diagnostic.Code?.String}"));
    }
}
