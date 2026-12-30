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
        await using var session = await LspSession.StartAsync(("src/main.neb", "local first: number = \"text\"\n\nlocal third: string = 5\n"));
        await session.OpenAsync("src/main.neb");

        var diagnostics = await session.ChangeAsync("src/main.neb", "local first: number = \"text\"\nlocal second = = missing\nlocal third: string = 5\nprint(missing)\n", 2);

        Assert.Equal(["0: E2001", "1: E0002", "2: E2001"], diagnostics.OrderBy(diagnostic => diagnostic.Range.Start.Line).Select(diagnostic => $"{diagnostic.Range.Start.Line}: {diagnostic.Code?.String}"));
        Assert.Equal(["E2001", "E2001", "E1002"], (await session.ChangeAsync("src/main.neb", "local first: number = \"text\"\n\nlocal third: string = 5\nprint(missing)\n", 3)).Select(diagnostic => diagnostic.Code?.String));
    }

    [Theory]
    [InlineData("        return self.amount %\n")]
    [InlineData("        if self.amount\n")]
    [InlineData("        if self.amount > 1 then\n")]
    [InlineData("        return 1\n    end\n    function\n")]
    [InlineData("        return 1\n    end\n    amount: = 1\n    function other(first:\n")]
    public async Task AnUnfinishedLineCausesNoErrorInTheFilesThatImportIt(string line)
    {
        static string Money(string rest) => $"export class Money\n    amount: number\n    constructor(amount: number)\n        self.amount = amount\n    end\n    function rest(): number\n{rest}    end\n    function half(): number\n        return self.amount / 2\n    end\nend\n";
        const string Main = "import { half } from \"./between\"\nlocal first: number = \"text\"\nprint(half(), first)\n";
        await using var session = await LspSession.StartAsync(("src/money.neb", Money("        return 1\n")),
            ("src/between.neb", "import { Money } from \"./money\"\nexport function half(): number\n    return new Money(5):half()\nend\n"), ("src/main.neb", Main));
        await session.OpenAsync("src/main.neb");
        await session.OpenAsync("src/between.neb");
        await session.OpenAsync("src/money.neb");

        Assert.All(await session.ChangeAsync("src/money.neb", Money(line), 2), diagnostic => Assert.StartsWith("E0", diagnostic.Code?.String));
        Assert.Equal(["E2001"], (await session.ChangeAsync("src/main.neb", Main, 2)).Select(diagnostic => diagnostic.Code?.String));
        Assert.Empty(await session.ChangeAsync("src/between.neb", "import { Money } from \"./money\"\nexport function half(): number\n    return new Money(5):half()\nend\n", 2));
    }
}
