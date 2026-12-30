using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// Renames of names in tables whose type does not say who else uses them: tables typed <c>any</c>
/// or <c>table</c>, tables that become a value of unknown type on their way, maps, whose keys are
/// data, and objects that are indexed with an <c>operator []</c>.
/// </summary>
public sealed class RenameUntypedTableTests
{
    private const string Person = "interface Person\n    name: string\nend\n";

    [Theory]
    [InlineData("local person: any = { {|at|}name = \"Ann\" }\nlocal typed: Person = person\nprint(typed.name)\n")]
    [InlineData("local person: any = { {|at|}name = \"Ann\" }\nlocal typed = person as Person\nprint(typed.name)\n")]
    [InlineData("local person: any = { {|at|}name = \"Ann\" }\nif person is Person then print(person.name) end\n")]
    [InlineData("local person: any = { {|at|}name = \"Ann\" }\nmatch person\n    case typed: Person then print(typed.name)\n    case _ then print(\"other\")\nend\n")]
    [InlineData("local person: any = { {|at|}name = \"Ann\" }\nlocal function show(typed: Person): nil print(typed.name) end\nshow(person)\n")]
    [InlineData("local function isPerson(value: any): value is Person return type(value) == \"table\" end\nlocal person: any = { {|at|}name = \"Ann\" }\nif isPerson(person) then print(person.name) end\n")]
    [InlineData("local person: table = { {|at|}name = \"Ann\" }\nlocal typed: Person = person\nprint(typed.name)\n")]
    [InlineData("local people: any[] = { { {|at|}name = \"Ann\" } }\nfor _, person in ipairs(people) do\n    local typed: Person = person\n    print(typed.name)\nend\n")]
    [InlineData("local person = { {|at|}name = \"Ann\" }\nlocal unknown: any = person\nlocal typed: Person = unknown\nprint(typed.name)\n")]
    [InlineData("local person = { {|at|}name = \"Ann\" }\nlocal function erase<T>(value: T): any return value end\nlocal typed: Person = erase(person)\nprint(typed.name)\n")]
    [InlineData("local function find(): any return { {|at|}name = \"Ann\" } end\nlocal typed: Person = find()\nprint(typed.name)\n")]
    [InlineData("print(pcall(function(typed: Person): string return typed.name end, { {|at|}name = \"Ann\" }))\n")]
    public Task AKeyThatComesOutOfAValueOfUnknownTypeAsAFieldOfAnother(string program) =>
        RefusesAsync("puts a table with 'name' into a value of unknown type, and src/main.neb:", ("src/main.neb", Person + program));

    [Fact]
    public Task TheFieldTheKeyComesOutAs() =>
        RefusesAsync("src/main.neb:5 takes a value of unknown type for 'Person'",
            ("src/main.neb", "interface Person\n    {|at|}name: string\nend\nlocal person: any = { name = \"Ann\" }\nlocal typed: Person = person\nprint(typed.name)\n"));

    [Fact]
    public Task AKeyAnotherFileReadsAsAField() =>
        RefusesAsync("src/settings.neb:1 puts a table with 'name' into a value of unknown type, and src/main.neb:5 takes one for 'Person'",
            ("src/settings.neb", "export local person: any = { {|at|}name = \"Ann\" }\n"),
            ("src/main.neb", "import { person } from \"settings\"\n" + Person + "local typed: Person = person\nprint(typed.name)\n"));

    [Theory]
    [InlineData("local person: any = { {|at|}name = \"Ann\" }\nlocal function show(value: any): nil print(value.name) end\nshow(person)\n", "'name' is also used at src/main.neb:2 on a value of unknown type")]
    [InlineData("local person: any = { {|at|}name = \"Ann\" }\nfor key, value in pairs(person) do print(key, value) end\n", "src/main.neb:2 hands 'any' to code that may read its fields by name")]
    [InlineData("local person: any = { {|at|}name = \"Ann\" }\nlocal key = \"na\" .. \"me\"\nprint(person[key])\n", "src/main.neb:3 looks up a field of 'any' by a name known only at runtime")]
    [InlineData("local tools = {}\nfunction tools.{|at|}open(): number return 1 end\nfor key in pairs(tools) do print(key) end\n", "src/main.neb:3 hands 'table' to code that may read its fields by name")]
    [InlineData("local tools = {}\nfunction tools.{|at|}open(): number return 1 end\nlocal key = \"op\" .. \"en\"\nprint(tools[key]())\n", "src/main.neb:4 looks up a field of 'table' by a name known only at runtime")]
    public Task AKeyTheProgramReadsByItsText(string program, string reason) => RefusesAsync(reason, ("src/main.neb", program));

    [Theory]
    [InlineData("local person: any = { {|1|}name = \"Ann\" }\nprint(person.{|2|}name, type(person))\nperson.{|3|}name = \"Bob\"\n")]
    [InlineData("local person: any = { {|1|}name = \"Ann\" }\nlocal function show(): nil print(person.{|2|}name) end\nshow()\n")]
    [InlineData("local people: { [string]: { age: number } } = { ann = { {|1|}age = 3 } }\nfor name, person in pairs(people) do print(name, person.{|2|}age) end\n", true)]
    public async Task AKeyWhoseUsesAreAllKnown(string program, bool hasTypeOfItsOwn = false)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", program));
        await session.OpenAsync("src/main.neb");

        var renamed = await session.RenameAsync("1", "title");

        Assert.Contains(session.Location("1"), renamed);
        Assert.Contains(session.Location("2"), renamed);
        Assert.Equal(program.Contains("{|3|}", StringComparison.Ordinal) || hasTypeOfItsOwn ? 3 : 2, renamed.Count);
    }

    [Theory]
    [InlineData("local tokens: { [string]: string } = { {|at|}ann = \"a\" }\nfor key in pairs(tokens) do print(key) end\n")]
    [InlineData("local tokens: { [string]: string } = { ann = \"a\" }\nprint(tokens.{|at|}ann)\n")]
    [InlineData("local tokens: { [string]: string }? = { {|at|}ann = \"a\" }\nprint(tokens ~= nil)\n")]
    [InlineData("local function count(tokens: { [string]: string }): nil for key in pairs(tokens) do print(key) end end\ncount({ {|at|}ann = \"a\" })\n")]
    [InlineData("class Store\n    tokens: { [string]: string } = { {|at|}ann = \"a\" }\nend\nfor key in pairs(new Store().tokens) do print(key) end\n")]
    [InlineData("local groups: { [string]: { [string]: number } } = { staff = { {|at|}ann = 1 } }\nprint(groups.staff.ann)\n")]
    public Task AKeyOfAMap(string program) => RefusesAsync("'ann' is a key of a map", ("src/main.neb", program));

    [Theory]
    [InlineData("    operator [](index: number): number return index * 2 end\n", "grid[2]")]
    [InlineData("    operator [](slot: Slot): number return 1 end\n", "grid[Slot.Head]")]
    [InlineData("    operator [](key: string): string return key end\n", "grid[\"other\"]")]
    public async Task AFieldOfAClassThatIsIndexedWithSomethingElse(string indexer, string use)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb",
            $"enum Slot\n    Head = 1\nend\nclass Grid\n    {{|1|}}width: number = 3\n{indexer}end\nlocal grid = new Grid()\nprint({use}, grid.{{|2|}}width)\n"));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        Assert.Equal([session.Location("1"), session.Location("2")], await session.RenameAsync("1", "columns"));
    }

    [Fact]
    public Task AFieldOfAClassWhoseIndexMayBeItsName() =>
        RefusesAsync("src/main.neb:7 looks up a field of 'Grid' by a name known only at runtime",
            ("src/main.neb", "class Grid\n    {|at|}width: number = 3\n    operator [](key: string): string return key end\nend\nlocal grid = new Grid()\nlocal key = \"wid\" .. \"th\"\nprint(grid[key])\n"));

    [Theory]
    [InlineData("priority = { type = \"number\", {|at|}required = false }")]
    [InlineData("priority = { {|at|}type = \"number\" }")]
    public Task AKeyTheCompilerReadsInAnAnnotationFile(string parameter) =>
        RefusesAsync("in an annotation file",
            ("nebra.toml", "name = \"app\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\noutput = \"out\"\nannotations = [\"annotations\"]\n"),
            ("src/main.neb", "print(1)\n"),
            ("annotations/hook.neb", $"export local annotation = {{\n    target = \"Function\",\n    params = {{ {parameter} }}\n}}\n\nexport function apply(target, args)\n    return target\nend\n"));

    [Fact]
    public async Task AFieldOfAnObjectThatIsHandedOnWithObjectsOfOtherClasses()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", """
            class Player
                {|1|}name: string = "Ann"
            end
            class Item
                name: string = "Axe"
            end
            local handlers: any[] = {}
            table.insert(handlers, function(player: Player): nil print(player.{|2|}name) end)
            table.insert(handlers, function(item: Item): nil print(item.name) end)
            local values: any[] = { new Player(), new Item() }
            for index = 0, 1 do handlers[index](values[index]) end
            """));
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("1"), session.Location("2")], await session.RenameAsync("1", "title"));
    }

    [Fact]
    public async Task AFieldOfAnObjectInATypedList()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", """
            interface Person
                {|1|}name: string
            end
            interface Place
                name: string
            end
            local function show(value: any): nil
                if value is Place then print(value.name) end
            end
            local people: Person[] = {}
            table.insert(people, { {|2|}name = "Ann" })
            for _, person in ipairs(people) do print(person.{|3|}name) end
            show(1)
            """));
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("1"), session.Location("2"), session.Location("3")], await session.RenameAsync("1", "title"));
    }

    private static async Task RefusesAsync(string reason, params (string Path, string Text)[] files)
    {
        await using var session = await LspSession.StartAsync(files);
        await session.OpenAsync(files.Single(file => file.Text.Contains("{|at|}", StringComparison.Ordinal)).Path);

        Assert.Contains(reason, await session.RenameRefusalAsync("at", "renamed"));
    }
}
