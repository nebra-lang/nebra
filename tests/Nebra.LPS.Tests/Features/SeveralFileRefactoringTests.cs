using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// The refactorings compare the program before and after an edit, which are two compilations: what
/// the other files of a project declare must not make them look different.
/// </summary>
public sealed class SeveralFileRefactoringTests
{
    private const string Variable = "Extract to a local variable";
    private const string Function = "Extract to a local function";
    private const string Zed = "export class Zed x: number = 1 end\n";
    private const string Store = "export interface Item name: string weight: number end\nexport enum Kind Small Large end\nexport class Box<T> value: T? = nil end\n";
    private const string Shelf = """
        class Shelf
            function put(item: Item): string return "item" end
            function put(kind: Kind): string return "kind" end
        end
        local shelf = new Shelf()

        """;

    [Theory]
    [InlineData("import { Item } from \"store\"\nlocal function show(item: Item): number\n    print(item.name)\n    return {|start|}item.weight + 1{|end|}\nend\nprint(show({ name = \"a\", weight = 1 }))\n")]
    [InlineData("interface Own weight: number end\nlocal function show(item: Own): number\n    return {|start|}item.weight + 1{|end|}\nend\nprint(show({ weight = 1 }))\n")]
    [InlineData("class Own weight: number = 1 end\nlocal function show(items: Own[]): number\n    return {|start|}items[1]!.weight + 1{|end|}\nend\nprint(show({ new Own() }))\n")]
    [InlineData("import { Kind } from \"store\"\nlocal function show(kind: Kind): string\n    return {|start|}\"kind \" .. tostring(kind == Kind.Small){|end|}\nend\nprint(show(Kind.Small))\n")]
    [InlineData("import { Box } from \"store\"\nlocal function show(box: Box<number> | string): string\n    return {|start|}\"box \" .. type(box){|end|}\nend\nlocal box: Box<number> = new Box()\nprint(show(box))\n")]
    [InlineData("import { Item } from \"store\"\nlocal function show<T extends Item>(item: T): number\n    return {|start|}item.weight + 1{|end|}\nend\nprint(show({ name = \"a\", weight = 1 }))\n")]
    [InlineData("local function run(): number\n    class Inner x: number = 1 end\n    local function show(inner: Inner): number\n        return {|start|}inner.x + 1{|end|}\n    end\n    return show(new Inner())\nend\nprint(run())\n")]
    [InlineData("import { Item } from \"store\"\nlocal function pick(item: Item): string return item.name end\nlocal function pick(name: string): string return name end\nlocal function show(item: Item): string\n    print(pick(item))\n    return {|start|}item.name .. \"!\"{|end|}\nend\nprint(show({ name = \"a\", weight = 1 }))\n")]
    public async Task AnExpressionCanBeExtracted(string source)
    {
        Assert.NotNull(await RefactoredProgram.ApplyAsync(Variable, source, ("src/a.neb", Zed), ("src/store.neb", Store)));
    }

    [Theory]
    [InlineData("import { Item } from \"store\"\nlocal function show(item: Item): nil\n    {|start|}print(item.name){|end|}\nend\nshow({ name = \"a\", weight = 1 })\n")]
    [InlineData("class Own weight: number = 1 end\nlocal function show(items: Own[]): nil\n    {|start|}for _, item in ipairs(items) do\n        print(item.weight)\n    end{|end|}\nend\nshow({ new Own() })\n")]
    public async Task StatementsCanBeExtracted(string source)
    {
        Assert.NotNull(await RefactoredProgram.ApplyAsync(Function, source, ("src/a.neb", Zed), ("src/store.neb", Store)));
    }

    [Theory]
    [InlineData("import { Item, Kind } from \"store\"\n" + Shelf + "print({|start|}shelf:put(Kind.Large) .. \"!\"{|end|})\n")]
    [InlineData("import { Item } from \"store\"\nextend Item function label(): string return self.name end end\nlocal item: Item = { name = \"a\", weight = 1 }\nprint({|start|}item:label() .. \"!\"{|end|})\n")]
    public async Task ACallThatPicksAnOverloadCanBeExtracted(string source)
    {
        Assert.NotNull(await RefactoredProgram.ApplyAsync(Variable, source, ("src/a.neb", Zed), ("src/store.neb", Store)));
    }

    [Fact]
    public async Task AVariableCanBeInlined()
    {
        const string source = "import { Item } from \"store\"\nlocal function show(item: Item): number\n    local {|cursor|}weight = item.weight\n    return weight + 1\nend\nprint(show({ name = \"a\", weight = 1 }))\n";
        Assert.NotNull(await RefactoredProgram.ApplyAsync("Inline", source, ("src/a.neb", Zed), ("src/store.neb", Store)));
    }

    [Fact]
    public async Task TypesOfOneNameInTwoModulesAreToldApart()
    {
        const string source = """
            import { Item } from "store"
            import { Item as Other } from "zed"
            local function pick(value: Item): string return "store" end
            local function pick(value: Other): string return "zed" end
            local {|cursor|}value: Item = new Other()
            print(pick(value))
            """;
        Assert.Null(await RefactoredProgram.ApplyAsync("Inline", source, ("src/store.neb", "export class Item end\n"), ("src/zed.neb", "import { Item as Base } from \"store\"\nexport class Item extends Base end\n")));
    }

    [Theory]
    [InlineData(Store + "export interface Broken name end\nlocal = \n")]
    [InlineData("export interface Item name: string weight: end\nexport enum")]
    public async Task AFileInTheMiddleOfAnEditDoesNotTakeTheRefactoringsAway(string broken)
    {
        const string source = "import { Item } from \"store\"\nlocal function show(item: Item): number\n    return {|start|}item.weight + 1{|end|}\nend\nprint(show({ name = \"a\", weight = 1 }))\n";
        await using var session = await LspSession.StartAsync(("src/main.neb", source), ("src/store.neb", Store));
        await session.OpenAsync("src/main.neb");
        await session.OpenAsync("src/store.neb");
        await session.ChangeAsync("src/store.neb", broken, 2);

        Assert.Contains(await session.CodeActionsAtAsync("start", "end"), action => action.Title.StartsWith(Variable, StringComparison.Ordinal));
    }
}
