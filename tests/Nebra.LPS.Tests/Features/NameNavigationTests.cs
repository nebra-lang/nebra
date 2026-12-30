using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// Hover, go to definition and references of names that are not plain variables: names in extend
/// blocks, behind <c>super</c> and <c>await</c>, of a catch block, in an import, and members.
/// </summary>
public sealed class NameNavigationTests
{
    private const string Extension =
        """
        class {|class|}Point
            {|field|}x: number = 1
        end
        extend Point
            function {|method|}moved({|parameter|}by: number): number
                local {|local|}sum = self.{|fieldUse|}x + {|parameterUse|}by
                return {|localUse|}sum
            end
        end
        print(new Point():{|call|}moved(1))
        """;

    [Theory]
    [InlineData("fieldUse", "field", "(field) Point.x: number")]
    [InlineData("parameterUse", "parameter", "(parameter) by: number")]
    [InlineData("localUse", "local", "local sum: number")]
    [InlineData("call", "method", "function Point:moved(by: number): number")]
    public async Task NamesInAnExtendBlockAreKnown(string use, string declaration, string hover)
    {
        await using var session = await OpenAsync(Extension);

        Assert.Equal([session.Location(declaration)], await session.DefinitionAsync(use));
        Assert.Contains(hover, await session.HoverAsync(use));
        Assert.Contains(hover, await session.HoverAsync(declaration));
    }

    [Fact]
    public async Task SuperGoesToTheMethodOfTheParent()
    {
        await using var session = await OpenAsync(
            """
            class Line
                function {|parent|}len(): number return 1 end
            end
            class Double extends Line
                override function len(): number return super:{|use|}len() * 2 end
            end
            print(new Double():len())
            """);

        Assert.Equal([session.Location("parent")], await session.DefinitionAsync("use"));
        Assert.Contains("function Line:len(): number", await session.HoverAsync("use"));
    }

    [Fact]
    public async Task SelfGoesToTheClassInEveryMethod()
    {
        await using var session = await OpenAsync(
            """
            class {|class|}Point
                x: number = 0
                function first(): number return {|first|}self.x end
                function second(): number return {|second|}self.x end
            end
            local {|module|}M = { count = 1 }
            function M:read(): number return {|table|}self.count end
            print(new Point():first(), new Point():second(), M:read())
            """);

        Assert.Equal([session.Location("class")], await session.DefinitionAsync("first"));
        Assert.Equal([session.Location("class")], await session.DefinitionAsync("second"));
        Assert.Equal([session.Location("module")], await session.DefinitionAsync("table"));
    }

    [Fact]
    public async Task ACaughtErrorGoesToItsNameBehindCatch()
    {
        await using var session = await OpenAsync(
            "try\n    error(\"x\")\ncatch ({|declaration|}problem)\n    print({|use|}problem)\n    print({|second|}problem)\nend\n");

        Assert.Equal([session.Location("declaration")], await session.DefinitionAsync("use"));
        Assert.Equal([session.Location("declaration")], await session.DefinitionAsync("second"));
        Assert.Contains("problem", await session.HoverAsync("declaration"));
    }

    [Fact]
    public async Task NamesBehindAwaitAreKnown()
    {
        await using var session = await OpenAsync(
            """
            async function {|function|}later(value: number): number return value end
            async function run({|parameter|}first: number): nil
                local result = await {|call|}later({|argument|}first)
                print(result)
            end
            run(1)
            """);

        Assert.Equal([session.Location("function")], await session.DefinitionAsync("call"));
        Assert.Equal([session.Location("parameter")], await session.DefinitionAsync("argument"));
        Assert.Contains("later(value: number)", await session.HoverAsync("call"));
    }

    [Fact]
    public async Task BothNamesOfAnImportWithAnAliasAreKnown()
    {
        await using var session = await LspSession.StartAsync(
            ("src/lib.neb", "export function {|declaration|}add(a: number, b: number): number return a + b end\n"),
            ("src/main.neb", "import { {|name|}add as {|alias|}plus } from \"lib\"\nprint({|use|}plus(1, 2))\n"));
        await session.OpenAsync("src/main.neb");

        foreach (var marker in new[] { "name", "alias", "use" })
        {
            Assert.Equal([session.Location("declaration")], await session.DefinitionAsync(marker));
            Assert.Contains("(a: number, b: number): number", await session.HoverAsync(marker));
        }

        Assert.Equal(
            [session.Location("declaration"), session.Location("name"), session.Location("alias"), session.Location("use")],
            await session.ReferencesAsync("declaration", includeDeclaration: true));
    }

    [Theory]
    [InlineData("declaration")]
    [InlineData("override")]
    [InlineData("call")]
    [InlineData("other")]
    public async Task ReferencesOfAMethodAreFoundFromEveryPlace(string from)
    {
        await using var session = await LspSession.StartAsync(
            ("src/animal.neb", "export class Animal\n    function {|declaration|}speak(): string return \"\" end\nend\n"),
            ("src/cat.neb", "import { Animal } from \"animal\"\nexport class Cat extends Animal\n    override function {|override|}speak(): string return \"meow\" end\nend\n"),
            ("src/main.neb", "import { Animal } from \"animal\"\nprint(new Animal():{|call|}speak())\n"),
            ("src/other.neb", "import { Cat } from \"cat\"\nprint(new Cat():{|other|}speak())\nlocal speak = 1\nprint(speak)\n"));
        foreach (var path in new[] { "src/animal.neb", "src/cat.neb", "src/main.neb", "src/other.neb" }) await session.OpenAsync(path);

        Assert.Equal(
            [session.Location("declaration"), session.Location("override"), session.Location("call"), session.Location("other")],
            await session.ReferencesAsync(from, includeDeclaration: true));
        Assert.Equal(
            [session.Location("call"), session.Location("other")],
            await session.ReferencesAsync(from, includeDeclaration: false));
    }

    [Fact]
    public async Task ReferencesOfFieldsAndEnumMembersAreFound()
    {
        await using var session = await OpenAsync(
            """
            interface Named
                {|field|}name: string
            end
            enum Color
                {|member|}Red
                Blue
            end
            local ada: Named = { {|key|}name = "ada" }
            local color: Color = {|short|}Red
            print(ada.{|read|}name, ada["{|index|}name"], color == Color.{|full|}Red)
            """);

        Assert.Equal(
            [session.Location("field"), session.Location("key"), session.Location("read"), session.Location("index")],
            await session.ReferencesAsync("read", includeDeclaration: true));
        Assert.Equal(
            [session.Location("member"), session.Location("short"), session.Location("full")],
            await session.ReferencesAsync("full", includeDeclaration: true));
    }

    [Fact]
    public async Task ReferencesOfAPackageFunctionStartAtItsDeclaration()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/deplib/nebra.toml", "name = \"deplib\"\nversion = \"0.1.0\"\ntype = \"library\"\nsource = \".\"\n"),
            ("nebra_modules/deplib/init.neb", "export function {|declaration|}greet(): string return \"hi\" end\n"),
            ("src/main.neb", "import { {|import|}greet } from \"deplib\"\nprint({|use|}greet())\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Equal(
            [session.Location("declaration"), session.Location("import"), session.Location("use")],
            await session.ReferencesAsync("use", includeDeclaration: true));
        Assert.Equal([session.Location("declaration")], await session.DefinitionAsync("use"));
    }

    private static async Task<LspSession> OpenAsync(string text)
    {
        var session = await LspSession.StartAsync(("src/main.neb", text));
        await session.OpenAsync("src/main.neb");
        return session;
    }
}
