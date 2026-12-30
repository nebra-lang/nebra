using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// What a rename refuses, and the reason it gives: names that are not valid, names that would come
/// to mean something else, and names whose uses cannot all be found.
/// </summary>
public sealed class RenameRefusalTests
{
    [Theory]
    [InlineData("end", "'end' is a keyword")]
    [InlineData("class", "'class' is a keyword")]
    [InlineData("1x", "'1x' is not a valid name")]
    [InlineData("a b", "'a b' is not a valid name")]
    [InlineData("", "'' is not a valid name")]
    [InlineData("self", "'self' has a meaning of its own")]
    [InlineData("__index", "names starting with '__' are reserved")]
    public Task ANameThatIsNotValid(string newName, string reason) =>
        RefusesAsync(newName, reason, ("src/main.neb", "local {|at|}a = 1\nprint(a)\n"));

    [Fact]
    public Task AParameterThatWouldTakeOverAUse() =>
        RefusesAsync("b", "would mean something else", ("src/main.neb", "local {|at|}a = 1\nlocal function f(b: number): number return a + b end\nprint(f(2))\n"));

    [Fact]
    public Task ALocalThatWouldTakeOverAGlobal() =>
        RefusesAsync("print", "with the name 'print' the program has an error", ("src/main.neb", "local {|at|}a = 1\nprint(a)\n"));

    [Fact]
    public Task ATypeOfTheSameName() =>
        RefusesAsync("B", "the program has an error", ("src/main.neb", "interface {|at|}A\n    x: number\nend\ninterface B\n    y: number\nend\nlocal a: A = { x = 1 }\nlocal b: B = { y = 1 }\nprint(a, b)\n"));

    [Fact]
    public Task AMemberTheTypeHasAlready() =>
        RefusesAsync("y", "'Point' already has 'y'", ("src/main.neb", "class Point\n    {|at|}x: number = 0\n    y: number = 0\nend\nprint(new Point().x)\n"));

    [Fact]
    public Task AMemberASubclassHasAlready() =>
        RefusesAsync("depth", "'Box' already has 'depth'", ("src/main.neb", "class Shape\n    {|at|}size: number = 0\nend\nclass Box extends Shape\n    depth: number = 0\nend\nprint(new Box().size)\n"));

    [Fact]
    public Task AGlobalOfTheStandardLibrary() =>
        RefusesAsync("assert", "'assert' is a global of the standard library", ("src/main.neb", "function {|at|}check(): number return 1 end\nprint(check())\n"));

    [Fact]
    public Task WhatTheStandardLibraryDeclares() =>
        RefusesAsync("write", "'print' belongs to the standard library", ("src/main.neb", "{|at|}print(1)\n"));

    [Fact]
    public Task AMemberOfTheStandardLibrary() =>
        RefusesAsync("high", "'upper' belongs to the standard library", ("src/main.neb", "print(string.{|at|}upper(\"a\"))\n"));

    [Fact]
    public Task WhatAPackageExports() =>
        RefusesAsync("welcome", "'greet' is declared outside the project, at nebra_modules/deplib/init.neb:1",
            ("nebra_modules/deplib/nebra.toml", "name = \"deplib\"\nversion = \"0.1.0\"\ntype = \"library\"\nsource = \".\"\n"),
            ("nebra_modules/deplib/init.neb", "export function greet(): string return \"hi\" end\n"),
            ("src/main.neb", "import { greet } from \"deplib\"\nprint({|at|}greet())\n"));

    [Fact]
    public async Task WhatAPackageExportsWhileItsFileIsOpen()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/deplib/nebra.toml", "name = \"deplib\"\nversion = \"0.1.0\"\ntype = \"library\"\nsource = \".\"\n"),
            ("nebra_modules/deplib/init.neb", "export function {|declaration|}greet(): string return \"hi\" end\n"),
            ("src/main.neb", "import { greet } from \"deplib\"\nprint({|use|}greet())\n"));
        await session.OpenAsync("src/main.neb");
        await session.OpenAsync("nebra_modules/deplib/init.neb");

        Assert.Contains("'greet' is declared outside the project", await session.RenameRefusalAsync("use", "welcome"));
        Assert.Equal(3, (await session.ReferencesAsync("use", includeDeclaration: true)).Count);
    }

    [Fact]
    public Task WhatIsDeclaredForOtherCode() =>
        RefusesAsync("spawnActor", "'spawn' is declared with 'declare'", ("src/main.neb", "declare function spawn(name: string): nil\n{|at|}spawn(\"a\")\n"));

    [Fact]
    public Task TheReceiverOfAMethod() =>
        RefusesAsync("this", "'self' is the receiver", ("src/main.neb", "class Point\n    x: number = 0\n    function get(): number return {|at|}self.x end\nend\nprint(new Point():get())\n"));

    [Fact]
    public Task AFieldReadFromAValueOfUnknownType() =>
        RefusesAsync("title", "'name' is also used at src/main.neb:5 on a value of unknown type",
            ("src/main.neb", "class Player\n    {|at|}name: string = \"\"\nend\nlocal unknown: any = new Player()\nprint(unknown.name)\n"));

    [Fact]
    public Task AFieldOfATableThatComesFromOutside() =>
        RefusesAsync("socket", "src/main.neb:5 takes a value of unknown type for 'Config'",
            ("src/main.neb", "interface Config\n    {|at|}port: number\nend\nlocal text: any = require(\"config\")\nlocal config: Config = text\nprint(config.port)\n"));

    [Fact]
    public Task AFieldUsedAsAKey() =>
        RefusesAsync("left", "used as values with 'keyof'",
            ("src/main.neb", "interface Point\n    {|at|}x: number\n    y: number\nend\nlocal function read(point: Point, key: keyof Point): number return point[key] end\nprint(read({ x = 1, y = 2 }, \"x\"))\n"));

    [Fact]
    public Task AClassWhoseNameIsCompared() =>
        RefusesAsync("Cat", "the text \"Dog\" at src/main.neb:4 may be compared with what 'typeof' gives",
            ("src/main.neb", "class {|at|}Dog\nend\nlocal pet: any = new Dog()\nprint(typeof pet == \"Dog\")\n"));

    [Fact]
    public Task AnythingAFileWithSyntaxErrorsMentions() =>
        RefusesAsync("welcome", "'src/broken.neb' mentions 'greet' but has syntax errors",
            ("src/lib.neb", "export function {|at|}greet(): string return \"hi\" end\n"),
            ("src/broken.neb", "import { greet } from \"lib\"\nlocal = greet(\n"));

    private static async Task RefusesAsync(string newName, string reason, params (string Path, string Text)[] files)
    {
        await using var session = await LspSession.StartAsync(files);
        await session.OpenAsync(files.Single(file => file.Text.Contains("{|at|}", StringComparison.Ordinal)).Path);

        Assert.Contains(reason, await session.RenameRefusalAsync("at", newName));
    }
}
