using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// Which overload the name of a call shows and goes to: the one the call runs, however the function
/// reaches the file, and every overload where the name is not called.
/// </summary>
public sealed class ImportedOverloadTests
{
    private const string Library =
        """
        --- Takes a number.
        export function {|number|}over(a: number): number return a end
        --- Takes two texts.
        export function {|texts|}over(a: string, b: string): string return a .. b end
        """;

    private const string Tools =
        """
        export class {|class|}Tool<T>
            value: T
            --- Made from a value.
            {|one|}constructor(value: T) self.value = value end
            --- Made from two values.
            {|two|}constructor(value: T, times: number) self.value = value end
            --- Puts once.
            function {|put|}put(value: T): nil print(value) end
            --- Puts several times.
            function {|puts|}put(value: T, times: number): nil print(value, times) end
            --- Makes a number.
            static function {|make|}make(a: number): number return a end
            --- Makes a text.
            static function {|text|}make(a: string, b: string): string return a .. b end
        end
        export class Drill extends Tool<string>
            --- Puts three texts.
            function {|drill|}put(value: string, second: string, third: string): nil print(value, second, third) end
        end
        export interface Runner
            --- Runs a number.
            method {|go|}go(a: number): number
            --- Runs two texts.
            method {|goes|}go(a: string, b: string): string
        end
        """;

    [Theory]
    [InlineData("import { over } from \"lib\"", "over")]
    [InlineData("import { over as other } from \"lib\"", "other")]
    [InlineData("import * as lib from \"lib\"", "lib.over")]
    [InlineData("import { over } from \"passed\"", "over")]
    [InlineData("import * as passed from \"passed\"", "passed.over")]
    [InlineData("import over from \"returned\"", "over")]
    public async Task AnImportedFunction(string import, string name)
    {
        var called = name.Insert(name.LastIndexOf('.') + 1, "{|{0}|}");
        await using var session = await LspSession.StartAsync(
            ("src/lib.neb", Library),
            ("src/passed.neb", "export { over } from \"lib\"\n"),
            ("src/returned.neb", "import { over } from \"lib\"\nreturn over\n"),
            ("src/main.neb", $"{import}\nprint({called.Replace("{0}", "first")}(1))\nprint({called.Replace("{0}", "second")}(\"a\", \"b\"))\nlocal value = {called.Replace("{0}", "value")}\nprint(value)\n"));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        await ShowsAsync(session, "first", "number", "(a: number): number", "Takes a number.");
        await ShowsAsync(session, "second", "texts", "(a: string, b: string): string", "Takes two texts.");

        Assert.Equal([session.Location("number"), session.Location("texts")], await session.DefinitionAsync("value"));
        var hover = await session.HoverAsync("value");
        Assert.Contains("(a: number): number", hover);
        Assert.Contains("(a: string, b: string): string", hover);
    }

    [Fact]
    public async Task MethodsAndConstructors()
    {
        await using var session = await LspSession.StartAsync(
            ("src/tools.neb", Tools),
            ("src/main.neb",
                """
                import { Tool, Drill, Runner } from "tools"
                import * as tools from "tools"
                local tool = new {|new1|}Tool("a")
                print(new {|new2|}Tool("a", 2))
                print(tools.Tool.{|new3|}new("a", 2))
                tool:{|put1|}put("x")
                tool:{|put2|}put("x", 2)
                local drill = new {|drills|}Drill("a")
                drill:{|put3|}put("x")
                drill:{|put4|}put("x", 2)
                drill:{|put5|}put("x", "y", "z")
                print(Tool.{|make1|}make(1), Tool.{|make2|}make("a", "b"))
                print(tools.Tool.{|make3|}make(1), tools.Tool.{|make4|}make("a", "b"))
                local function run(runner: Runner)
                    print(runner:{|go1|}go(1), runner:{|go2|}go("a", "b"))
                end
                print(run)
                """));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        await ShowsAsync(session, "new1", "one", "constructor Tool<T>(value: T)\n\n", "Made from a value.");
        await ShowsAsync(session, "new2", "two", "constructor Tool<T>(value: T, times: number)\n\n", "Made from two values.");
        await ShowsAsync(session, "new3", "two", "constructor Tool<T>(value: T, times: number)\n\n", "Made from two values.");
        await ShowsAsync(session, "put1", "put", "Tool:put(value: string): nil\n```", "Puts once.");
        await ShowsAsync(session, "put2", "puts", "Tool:put(value: string, times: number): nil\n```", "Puts several times.");
        await ShowsAsync(session, "put3", "put", "Tool:put(value: string): nil\n```", "Puts once.");
        await ShowsAsync(session, "put4", "puts", "Tool:put(value: string, times: number): nil\n```", "Puts several times.");
        await ShowsAsync(session, "put5", "drill", "Drill:put(value: string, second: string, third: string): nil\n```", "Puts three texts.");
        await ShowsAsync(session, "make1", "make", "Tool.make(a: number): number\n```", "Makes a number.");
        await ShowsAsync(session, "make2", "text", "Tool.make(a: string, b: string): string\n```", "Makes a text.");
        await ShowsAsync(session, "make3", "make", "Tool.make(a: number): number\n```", "Makes a number.");
        await ShowsAsync(session, "make4", "text", "Tool.make(a: string, b: string): string\n```", "Makes a text.");
        await ShowsAsync(session, "go1", "go", "Runner:go(a: number): number\n```", "Runs a number.");
        await ShowsAsync(session, "go2", "goes", "Runner:go(a: string, b: string): string\n```", "Runs two texts.");
    }

    [Fact]
    public async Task AnInheritedConstructorLeadsToTheClassThatIsNamed()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "class Base\n    constructor(a: number) print(a) end\nend\nclass {|child|}Child extends Base\nend\nprint(new {|new|}Child(1))\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("child")], await session.DefinitionAsync("new"));
        Assert.Contains("constructor Child(a: number)", await session.HoverAsync("new"));
    }

    [Fact]
    public async Task FunctionsOfADeclarationFile()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", "name = \"overloads\"\nversion = \"0.1.0\"\nsource = \"src\"\nglobals = [\"types/engine.d.neb\"]\n"),
            ("types/engine.d.neb",
                """
                --- Spawns by number.
                declare function {|byNumber|}spawn(id: number): number
                --- Spawns by name.
                declare function {|byName|}spawn(name: string, count: number): string
                declare module "engine"
                    --- Loads by number.
                    function {|loadNumber|}load(id: number): number
                    --- Loads by name.
                    function {|loadName|}load(name: string, count: number): string
                end
                """),
            ("src/main.neb",
                """
                import { load } from "engine"
                import * as engine from "engine"
                print({|spawn1|}spawn(1), {|spawn2|}spawn("a", 2))
                print({|load1|}load(1), {|load2|}load("a", 2))
                print(engine.{|load3|}load(1), engine.{|load4|}load("a", 2))
                """));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        await ShowsAsync(session, "spawn1", "byNumber", "spawn(id: number): number", "Spawns by number.");
        await ShowsAsync(session, "spawn2", "byName", "spawn(name: string, count: number): string", "Spawns by name.");
        foreach (var marker in new[] { "load1", "load3" }) await ShowsAsync(session, marker, "loadNumber", "load(id: number): number", "Loads by number.");
        foreach (var marker in new[] { "load2", "load4" }) await ShowsAsync(session, marker, "loadName", "load(name: string, count: number): string", "Loads by name.");
    }

    [Fact]
    public async Task ADeclarationShowsItselfAlone()
    {
        await using var session = await LspSession.StartAsync(("src/tools.neb", Tools), ("src/lib.neb", Library));
        await session.OpenAsync("src/tools.neb");

        var second = await session.HoverAsync("puts");
        Assert.Contains("put(value: T, times: number): nil", second);
        Assert.DoesNotContain("put(value: T): nil", second);
        Assert.Contains("Puts several times.", second);
        Assert.Contains("Takes two texts.", await session.HoverAsync("texts"));
    }

    [Fact]
    public async Task AnExtensionMethodShowsItsDocumentation()
    {
        await using var session = await LspSession.StartAsync(
            ("src/text.neb", "export extend string\n    --- Fills the text up.\n    function {|pad|}pad(width: number = 8): string return self .. width end\nend\n"),
            ("src/main.neb", "import \"text\"\nprint((\"x\"):{|call|}pad(3))\n"));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        await ShowsAsync(session, "call", "pad", "string:pad(width: number = 8): string", "Fills the text up.");
    }

    [Fact]
    public async Task AWrongCallShowsEveryOverload()
    {
        await using var session = await LspSession.StartAsync(("src/lib.neb", Library), ("src/main.neb", "import { over } from \"lib\"\nprint({|call|}over(true, true, true))\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("number"), session.Location("texts")], await session.DefinitionAsync("call"));
        Assert.Contains("over(a: number): number", await session.HoverAsync("call"));
    }

    [Fact]
    public async Task ReferencesAndRenameReachEveryOverloadWhileCallersBelongToOne()
    {
        await using var session = await LspSession.StartAsync(
            ("src/lib.neb", Library),
            ("src/main.neb", "import { {|import|}over } from \"lib\"\nlocal function first() print({|call1|}over(1)) end\nlocal function second() print({|call2|}over(\"a\", \"b\")) end\nfirst()\nsecond()\n"));
        await session.OpenAsync("src/main.neb");

        string[] places = ["number", "texts", "import", "call1", "call2"];
        var expected = places.Select(session.Location).ToHashSet();
        foreach (var place in places)
        {
            Assert.Equal(expected, (await session.ReferencesAsync(place, includeDeclaration: true)).ToHashSet());
            Assert.Equal(expected, (await session.RenameAsync(place, "renamed")).ToHashSet());
        }

        foreach (var (place, caller) in new[] { ("number", "first"), ("call1", "first"), ("texts", "second"), ("call2", "second") })
        {
            var item = await session.PrepareCallHierarchyAsync(place);
            Assert.Equal([caller], (await session.IncomingCallsAsync(item!)).Select(call => call.Caller));
        }
    }

    [Fact]
    public async Task SignatureHelpShowsTheDocumentationOfEachOverload()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "class Box\n    --- For numbers.\n    function put(value: number): nil print(value) end\n    --- For texts.\n    function put(value: string): nil print(value) end\nend\nlocal box = new Box()\nbox:put({|cursor|})\n"));
        await session.OpenAsync("src/main.neb");

        var help = await session.SignatureHelpAsync("cursor");
        Assert.Equal(["For numbers.", "For texts."], help!.Signatures.Select(signature => signature.Documentation?.MarkupContent?.Value ?? signature.Documentation?.String));
    }

    private static async Task ShowsAsync(LspSession session, string marker, string declaration, string signature, string documentation)
    {
        Assert.Equal([session.Location(declaration)], await session.DefinitionAsync(marker));
        var hover = (await session.HoverAsync(marker))!.ReplaceLineEndings("\n");
        Assert.Contains(signature, hover);
        Assert.Contains(documentation, hover);
    }

    [Theory]
    [InlineData("import { pick } from \"tools\"\n", "pick")]
    [InlineData("import { pick as choose } from \"tools\"\n", "choose")]
    [InlineData("import * as tools from \"tools\"\n", "tools.pick")]
    [InlineData("function pick(value: number): string return \"\" end\nfunction pick(value: string): number return 1 end\n", "pick")]
    public async Task AnUntypedArgumentPicksTheFirstOverloadAsInTheModule(string declaration, string name)
    {
        await using var session = await LspSession.StartAsync(
            ("src/tools.neb", "export function pick(value: number): string return \"\" end\nexport function pick(value: string): number return 1 end\n"),
            ("src/main.neb", $"{declaration}local word = \"\"\nlocal amount = 1\nlocal untyped: any = 1\nlocal {{|result|}}result = {name}(untyped)\n{name}({{|argument|}})\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Contains("local result: string", await session.HoverAsync("result"));
        var items = await session.CompletionItemsAsync("argument");
        Assert.True(string.CompareOrdinal(items.Single(item => item.Label == "amount").SortText, items.Single(item => item.Label == "word").SortText) < 0);
    }
}
