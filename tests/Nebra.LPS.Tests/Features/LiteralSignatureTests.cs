using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>Signature help for a method called on a literal, while the call is typed.</summary>
public sealed class LiteralSignatureTests
{
    [Theory]
    [InlineData("local a = (\"x\"):rep({|here|}", "rep", "n: number")]
    [InlineData("local a = (\"x\"):rep({|here|})", "rep", "n: number")]
    [InlineData("local a = (\"x\"):rep(2, {|here|})", "rep", "sep")]
    [InlineData("(\"x\"):rep({|here|}", "rep", "n: number")]
    [InlineData("(\"x\"):rep({|here|})", "rep", "n: number")]
    [InlineData("print((\"x\"):rep({|here|}", "rep", "n: number")]
    [InlineData("print((\"x\"):rep({|here|}))", "rep", "n: number")]
    [InlineData("local n = 1\nlocal a = (`x{n}`):rep({|here|}", "rep", "n: number")]
    [InlineData("local a = ([[x]]):rep({|here|}", "rep", "n: number")]
    [InlineData("local a = (\"x\" .. \"y\"):rep({|here|}", "rep", "n: number")]
    [InlineData("local a = (\"x\"):upper():rep({|here|}", "rep", "n: number")]
    [InlineData("local function go(): string\n    (\"x\"):rep({|here|}\nend\ngo()\n", "rep", "n: number")]
    [InlineData("local function go(a: number[]): (number | string)[]?\n    (\"x\"):rep({|here|}\nend\n", "rep", "n: number")]
    [InlineData("local go = function(a: number)\n    (\"x\"):rep({|here|}\nend\n", "rep", "n: number")]
    [InlineData("class Box\n    function go<Item>(item: Item)\n        (\"x\"):rep({|here|}\n    end\nend\n", "rep", "n: number")]
    [InlineData("class Box\n    constructor()\n        (\"x\"):rep({|here|}\n    end\nend\n", "rep", "n: number")]
    [InlineData("local box = {}\nfunction box.inner:go()\n    (\"x\"):rep({|here|}\nend\n", "rep", "n: number")]
    [InlineData("local n = 1\n(\"x\"):rep({|here|}", "rep", "n: number")]
    [InlineData("local n = 1\nlocal function go()\n    (\"x\"):rep({|here|}\nend\ngo()\n", "rep", "n: number")]
    [InlineData("local a = ('x'):rep({|here|})\nprint(a)\n", "rep", "n: number")]
    [InlineData("local a = (\"x\"):rep({|here|}\nprint(a)\n", "rep", "n: number")]
    [InlineData("(\"x\"):rep({|here|}\nprint(1)\n", "rep", "n: number")]
    [InlineData("local n = 1\n(\"x\"):rep({|here|}\nlocal b = 2\nprint(b)\n", "rep", "n: number")]
    [InlineData("print(1);\n(\"x\"):rep({|here|}", "rep", "n: number")]
    [InlineData("print(1)\n;(\"x\"):rep({|here|})\n", "rep", "n: number")]
    [InlineData("local a = (\"%d\"):format({|here|}", "format", "...")]
    [InlineData("local a = (\"x\"):gsub(\"a\", {|here|}", "gsub", "repl")]
    [InlineData("local a = (\"x\"):byte({|here|}", "byte", "i")]
    [InlineData("local a = #(\"x\"):rep({|here|}", "rep", "n: number")]
    [InlineData("local a = { (\"x\"):rep({|here|} }", "rep", "n: number")]
    [InlineData("return (\"x\"):rep({|here|}", "rep", "n: number")]
    [InlineData("print(1)\n(\"x\"):rep({|here|}", "rep", "n: number")]
    [InlineData("print(1)\n(\"x\"):rep({|here|})\nprint(2)\n", "rep", "n: number")]
    [InlineData("local text = \"a\" .. \"b\"\ntext:upper()\n(\"x\"):upper():rep(2, {|here|}", "rep", "sep")]
    [InlineData("function Go(run: (text: string) -> string): (text: string) -> string return run end\nlocal back = Go\n(\"x\"):rep({|here|}", "rep", "n: number")]
    [InlineData("if (\"x\"):find({|here|}", "find", "pattern: string")]
    [InlineData("extend number function half(by: number): number return self / by end end\nlocal a = (4):half({|here|}", "half", "by: number")]
    [InlineData("extend number function half(by: number): number return self / by end end\n(4):half({|here|}", "half", "by: number")]
    [InlineData("extend boolean function pick(yes: string): string return yes end end\nlocal a = (true):pick({|here|}", "pick", "yes: string")]
    [InlineData("extend number[] function total(from: number): number return from end end\nlocal a = ({ 1, 2 }):total({|here|}", "total", "from: number")]
    [InlineData("local a = ({ go = function(speed: number): number return speed end }).go({|here|}", "go", "speed: number")]
    [InlineData("local a = (function(speed: number): number return speed end)({|here|}", "function", "speed: number")]
    public async Task ACallOnALiteralShowsItsParameters(string source, string name, string parameter)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", source));
        await session.OpenAsync("src/main.neb");

        var help = await session.SignatureHelpAsync("here");

        Assert.NotNull(help);
        var signature = Assert.Single(help.Signatures);
        Assert.StartsWith(name + "(", signature.Label);
        Assert.Contains(parameter, signature.Parameters!.ElementAt(help.ActiveParameter ?? 0).Label.Label);
    }

    [Fact]
    public async Task ALineThatCallsTheOneAboveShowsWhatIsCalled()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb",
            "class Text\n    function rep(times: string): string return times end\nend\nfunction pick(name: string): Text return new Text() end\nlocal chosen = pick\n(\"x\"):rep({|here|}"));
        await session.OpenAsync("src/main.neb");

        var help = await session.SignatureHelpAsync("here");

        Assert.Equal("rep(times: string) -> string", Assert.Single(help!.Signatures).Label);
    }
}
