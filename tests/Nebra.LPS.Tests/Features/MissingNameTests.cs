using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

/// <summary>While a name is not written yet, the rest of the file keeps the mistakes it had, its outline and its completion.</summary>
public sealed class MissingNameTests
{
    private const string Declarations = "class Circle\n    radius: number = 1\nend\nlocal circle = new Circle()\n";

    [Theory]
    [InlineData("function :foo() end")]
    [InlineData("function end:foo() end")]
    [InlineData("function :\nend")]
    [InlineData("function circle:() end")]
    [InlineData("function circle.() end")]
    [InlineData("function () end\nfunction () end")]
    [InlineData("local function () end\nlocal function () end")]
    [InlineData("print(circle.)")]
    [InlineData("local x = circle.")]
    [InlineData("local x = table.")]
    [InlineData("x = circle.radius.")]
    [InlineData("circle:")]
    [InlineData("goto ")]
    [InlineData("local other <> = 1")]
    [InlineData(":: ::\n:: ::")]
    [InlineData("class Other implements \nend")]
    [InlineData("class Other\n    override function () end\n    override function () end\nend")]
    [InlineData("abstract class Shape\n    abstract function (): number\nend\nclass Other extends Shape\nend")]
    [InlineData("class Shape\n    function () end\n    get (): number return 1 end\nend\nclass Other extends Shape\n    function () end\n    get (): number return 1 end\nend")]
    [InlineData("class\n    constructor()\n        self.size = 1\n        self:grow()\n    end\nend")]
    [InlineData("if circle instanceof and typeof(circle) == \"table\" then print(1) end")]
    [InlineData("extend Circle\n    function () end\n    function () end\nend")]
    [InlineData("import { Circle }  \"shapes\"\nprint(1)")]
    [InlineData("local point = { x = 1 }\nprint(point.)")]
    [InlineData("interface List<T>\nend\nclass Other implements <?>\nend")]
    [InlineData("class Other\n    get size(: number\n        if 1 then return 1 end\n    end\nend")]
    [InlineData("declare function :foo(): nil")]
    [InlineData("declare module \"m\"\n    function :foo(): nil\nend")]
    public async Task OnlyTheSyntaxErrorSaysThatANameIsMissing(string code)
    {
        const string Before = "local first: number = \"text\"\n" + Declarations;
        await using var session = await LspSession.StartAsync(("src/main.neb", Before));
        await session.OpenAsync("src/main.neb");

        var diagnostics = await session.ChangeAsync("src/main.neb", Before + code + "\n", 2);

        Assert.All(diagnostics.Skip(1), diagnostic => Assert.StartsWith("E0", diagnostic.Code?.String));
        Assert.Equal("E2001", diagnostics.OrderBy(diagnostic => diagnostic.Range.Start.Line).First().Code?.String);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code?.String is "E0001" or "E0002");
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code?.String == "EFFFB" || diagnostic.Message.Contains("''") || diagnostic.Message.Contains("<missing"));
    }

    [Theory]
    [InlineData("function () end")]
    [InlineData("local function () end")]
    [InlineData("local a, = 1")]
    [InlineData("class Other\n    function () end\n    get (): number return 1 end\nend")]
    [InlineData("interface Other\n    function (): nil\nend")]
    [InlineData("extend Circle\n    function () end\nend")]
    [InlineData("extend")]
    [InlineData("function :")]
    public async Task TheOutlineHasNoEmptyNames(string code)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Declarations + code + "\n"));
        await session.OpenAsync("src/main.neb");

        var symbols = await session.DocumentSymbolsAsync("src/main.neb");

        Assert.Equal(["Circle", "circle"], symbols.Take(2).Select(symbol => symbol.Name));
        Assert.All(symbols.SelectMany(symbol => symbol.Children ?? []).Concat(symbols), symbol =>
        {
            Assert.NotEmpty(symbol.Name.Replace("<missing NAME>", "").Trim(':'));
            Assert.True(symbol.SelectionRange.Start >= symbol.Range.Start && symbol.SelectionRange.End <= symbol.Range.End);
        });
    }

    /// <summary>An import without a path is not one of the <c>init</c> module next to the file.</summary>
    [Theory]
    [InlineData("import { missing } from\nprint(missing)\n")]
    [InlineData("import { missing }  \"shapes\"\nprint(missing)\n")]
    [InlineData("export { missing } from\n")]
    public async Task AnImportWhosePathIsMissingHasOnlyTheSyntaxError(string code)
    {
        await using var session = await LspSession.StartAsync(("src/init.neb", "export local size = 1\n"), ("src/main.neb", code));

        Assert.All(await session.OpenAsync("src/main.neb"), diagnostic => Assert.StartsWith("E000", diagnostic.Code?.String));
    }

    [Fact]
    public async Task TheMembersOfAClassWithoutANameStayInTheOutline()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "function ()\n    class Inner\n    end\nend\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Equal("Inner", Assert.Single(await session.DocumentSymbolsAsync("src/main.neb")).Name);
    }

    [Theory]
    [InlineData("local {|cursor|}")]
    [InlineData("local na{|cursor|} = 1")]
    [InlineData("local function na{|cursor|}() end")]
    [InlineData("class Na{|cursor|}\nend")]
    [InlineData("enum Na{|cursor|}\n    A\nend")]
    [InlineData("for na{|cursor|} = 1, 2 do end")]
    [InlineData("circle.na{|cursor|} = 1")]
    [InlineData("class Other\n    function grow(na{|cursor|}: number) end\n    function shrink() end\nend")]
    [InlineData("class Other\n    function grow({|cursor|}) end\nend")]
    public async Task CompletionDoesNotShowTheNameTheServerPutsAtTheCursor(string code)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Declarations + code + "\n"));
        await session.OpenAsync("src/main.neb");

        var items = await session.CompletionItemsAsync("cursor");

        Assert.All(items, item => Assert.DoesNotContain("nebraCursor", $"{item.Label} {item.InsertText} {item.Detail} {item.Documentation}"));
        Assert.All(items, item => Assert.NotEmpty(item.Label));
    }

    [Fact]
    public async Task CompletionShowsTheParameterBeingNamed()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "class Other\n    function grow(amo{|cursor|}: number) end\nend\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Contains(await session.CompletionItemsAsync("cursor"), item => item.Label == "self:grow" && item.Detail!.Contains("amo: number"));
    }

    [Fact]
    public async Task AFunctionWithoutANameIsNotPartOfTheCallHierarchy()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "function (){|cursor|} end\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Null(await session.PrepareCallHierarchyAsync("cursor"));
    }

    [Theory]
    [InlineData("print{|cursor|}(1)")]
    [InlineData("print({|cursor|}circle.radius)")]
    [InlineData("print(circle{|cursor|}.radius)")]
    [InlineData("print`{ci{|cursor|}rcle.radius}`")]
    [InlineData("(print){|cursor|}(circle)")]
    public async Task EverySelectionContainsTheOneBefore(string code)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Declarations + code + "\n"));
        await session.OpenAsync("src/main.neb");

        var chain = await session.SelectionChainAsync("cursor");

        Assert.True(chain.Count > 1);
        Assert.All(chain.Zip(chain.Skip(1)), pair => Assert.True(pair.Second.Start <= pair.First.Start && pair.Second.End >= pair.First.End));
    }
}
