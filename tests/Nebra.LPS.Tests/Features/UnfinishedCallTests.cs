using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

public sealed class UnfinishedCallTests
{
    private static string Program(string code) => $$"""
        --- Joins two values.
        --- @param first The left one.
        --- @param second The right one.
        function join(first: number, second: string): number return first end
        function pick(value: number): number return value end
        function pick(value: string, times: number): string return value end
        function each(items: number[], callback: (item: number) -> nil, tag: string?): nil end
        class Base
            constructor(width: number)
            end
            constructor(name: string, width: number)
            end
        end
        class Shape extends Base
            constructor()
                super(1)
            end
            function move(x: number, y: number): nil end
            function put(value: number): nil end
            function put(value: string, times: number): nil end
            static function of(width: number, label: string): Shape return new Shape() end
        end
        class Plain extends Base
        end
        interface Drawn
            method draw(depth: number): nil
            method draw(depth: number, tint: string): nil
        end
        extend Shape
            function scale(factor: number, around: string): nil end
        end
        local shape = new Shape()
        local drawn: Drawn? = nil
        local loose = function(a: number, b: number): number return a + b end
        {{code}}
        """;

    private static async Task<(string Active, int Parameter, int Count)?> HelpAsync(string code)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Program(code)));
        await session.OpenAsync("src/main.neb");
        var help = await session.SignatureHelpAsync("cursor");
        if (help == null) return null;

        var signatures = help.Signatures.ToList();
        return (signatures[help.ActiveSignature ?? 0].Label, help.ActiveParameter ?? -1, signatures.Count);
    }

    private const string Join = "join(first: number, second: string) -> number";

    [Theory]
    [InlineData("join({|cursor|})", Join, 0)]
    [InlineData("join({|cursor|}", Join, 0)]
    [InlineData("join(1, {|cursor|})", Join, 1)]
    [InlineData("join(1, {|cursor|}", Join, 1)]
    [InlineData("join(1,{|cursor|}", Join, 1)]
    [InlineData("join(1, {|cursor|}\nprint(2)", Join, 1)]
    [InlineData("local z = join(1, {|cursor|})", Join, 1)]
    [InlineData("local z = 1 + join(1, {|cursor|}", Join, 1)]
    [InlineData("if join(1, {|cursor|}", Join, 1)]
    [InlineData("print(join(1, {|cursor|}", Join, 1)]
    [InlineData("join(\n    1,\n    {|cursor|}\n)", Join, 1)]
    [InlineData("join(pick(\"a, (b\", 2), {|cursor|})", Join, 1)]
    [InlineData("join(1, \"a, {|cursor|}b\")", Join, 1)]
    [InlineData("join(1, ({|cursor|}", Join, 1)]
    [InlineData("local text = `{join(1, {|cursor|})}`", Join, 1)]
    [InlineData("shape:move(1, {|cursor|})", "move(x: number, y: number) -> nil", 1)]
    [InlineData("shape:move(1, {|cursor|}", "move(x: number, y: number) -> nil", 1)]
    [InlineData("Shape.of(1, {|cursor|}", "of(width: number, label: string) -> Shape", 1)]
    [InlineData("Shape.of(1, \"a\"):move({|cursor|}", "move(x: number, y: number) -> nil", 0)]
    [InlineData("shape:scale(1, {|cursor|}", "scale(factor: number, around: string) -> nil", 1)]
    [InlineData("loose(1, {|cursor|}", "loose(a: number, b: number) -> number", 1)]
    [InlineData("each({ 1 }, {|cursor|}", "each(items: number[], callback: (item: number) -> nil, tag: string | nil) -> nil", 1)]
    [InlineData("each({ 1, {|cursor|} }", "each(items: number[], callback: (item: number) -> nil, tag: string | nil) -> nil", 0)]
    [InlineData("each({ 1 }, function(item: number) print(item) end, {|cursor|})", "each(items: number[], callback: (item: number) -> nil, tag: string | nil) -> nil", 2)]
    public async Task ACallShowsTheParameterAtTheCursor(string code, string expected, int parameter)
    {
        var help = await HelpAsync(code);

        Assert.NotNull(help);
        Assert.Equal((expected, parameter), (help.Value.Active, help.Value.Parameter));
    }

    [Theory]
    [InlineData("string.format(\"%d\", {|cursor|})")]
    [InlineData("string.format(\"%d\", {|cursor|}")]
    [InlineData("print(string.format(\"%d\", {|cursor|}")]
    public async Task AFunctionOfALibraryShowsItsVariadicParameter(string code)
    {
        var help = await HelpAsync(code);

        Assert.NotNull(help);
        Assert.StartsWith("format(", help.Value.Active);
        Assert.Equal(1, help.Value.Parameter);
    }

    [Theory]
    [InlineData("pick({|cursor|})", "pick(value: number) -> number", 0)]
    [InlineData("pick(1, {|cursor|})", "pick(value: string, times: number) -> string", 1)]
    [InlineData("pick(\"a\", {|cursor|}", "pick(value: string, times: number) -> string", 1)]
    [InlineData("shape:put({|cursor|}", "put(value: number) -> nil", 0)]
    [InlineData("shape:put(\"a\", {|cursor|}", "put(value: string, times: number) -> nil", 1)]
    [InlineData("new Base({|cursor|}", "Base(width: number) -> Base", 0)]
    [InlineData("new Plain(\"a\", {|cursor|})", "Plain(name: string, width: number) -> Plain", 1)]
    [InlineData("drawn?.draw({|cursor|})", "draw(depth: number) -> nil", 0)]
    [InlineData("drawn!:draw(1, {|cursor|}", "draw(depth: number, tint: string) -> nil", 1)]
    public async Task EveryOverloadIsShownAndTheFittingOneIsActive(string code, string expected, int parameter)
    {
        Assert.Equal((expected, parameter, 2), await HelpAsync(code));
    }

    [Theory]
    [InlineData("function made({|cursor|}")]
    [InlineData("function made(a: number, {|cursor|})\nend")]
    [InlineData("local made = function({|cursor|}")]
    [InlineData("each({ 1 }, function(item: number)\n    {|cursor|}\nend)")]
    [InlineData("local sum = (1 + {|cursor|})")]
    [InlineData("-- join(1, {|cursor|})")]
    [InlineData("join(1, \"a\") {|cursor|}")]
    [InlineData("class Made\n    function made({|cursor|}\nend")]
    [InlineData("class Made\n    constructor({|cursor|})\n    end\nend")]
    [InlineData("unknown({|cursor|}")]
    public async Task OutsideOfACallThereIsNoSignature(string code)
    {
        Assert.Null(await HelpAsync(code));
    }

    [Fact]
    public async Task TheDocumentationComesWithTheSignature()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Program("join(1, {|cursor|}")));
        await session.OpenAsync("src/main.neb");
        var signature = Assert.Single((await session.SignatureHelpAsync("cursor"))!.Signatures);

        Assert.Contains("Joins two values.", signature.Documentation?.MarkupContent?.Value);
        Assert.Contains("right one.", signature.Parameters!.Last().Documentation?.MarkupContent?.Value);
    }

    [Fact]
    public async Task AnImportedFunctionShowsItsOverloads()
    {
        await using var session = await LspSession.StartAsync(
            ("src/tools.neb", "export function cut(value: number): number return value end\nexport function cut(value: string, at: number): string return value end\n"),
            ("src/main.neb", "import { cut } from \"./tools\"\nimport * as tools from \"./tools\"\ncut({|named|}\nprint(1)\ntools.cut(\"a\", {|module|}\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Equal(2, (await session.SignatureHelpAsync("named"))!.Signatures.Count());
        var module = await session.SignatureHelpAsync("module");
        Assert.Equal(2, module!.Signatures.Count());
        Assert.Equal(1, module.ActiveSignature);
    }
}
