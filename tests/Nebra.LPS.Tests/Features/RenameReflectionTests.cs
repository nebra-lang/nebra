using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// Renames of declarations a program looks up through <c>reflect</c>: the ids it writes change
/// together with the name, and what puts ids together or compares names at runtime refuses.
/// </summary>
public sealed class RenameReflectionTests
{
    [Theory]
    [InlineData("class {|1|}Person end\nprint(reflect.get(\"main::{|2|}Person\"))\n")]
    [InlineData("interface {|1|}Person\n    name: string\nend\nprint(reflect.implementorsOf(\"main::{|2|}Person\"))\n")]
    [InlineData("enum {|1|}Person\n    Ann = 1\nend\nprint(reflect.ref(\"main::{|2|}Person\"))\n")]
    [InlineData("function {|1|}person(): number return 1 end\nprint(reflect.get(\"main::{|2|}person\"))\n")]
    [InlineData("export local {|1|}person = 1\nprint(reflect.get(\"main::{|2|}person\").ref())\n")]
    [InlineData("class {|1|}Person end\nlocal id = \"main::{|2|}Person\"\nprint(reflect.get(id))\n")]
    [InlineData("class {|1|}Person end\nprint(reflect.typeOf(1).base == 'main::{|2|}Person')\n")]
    [InlineData("class {|1|}Person end\nprint(reflect.get([[main::{|2|}Person]]))\n")]
    public async Task TheIdChangesWithTheName(string program)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", program));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        Assert.Equal([session.Location("1"), session.Location("2")], await session.RenameAsync("1", "Renamed"));
        Assert.Equal([session.Location("1"), session.Location("2")], await session.RenameAsync("2", "Renamed"));
    }

    [Fact]
    public async Task TheIdOfADeclarationInAnotherModule()
    {
        await using var session = await LspSession.StartAsync(
            ("src/model/person.neb", "export class {|class|}Person end\n"),
            ("src/main.neb", "class Person end\nprint(new Person(), reflect.get(\"main::Person\"), reflect.get(\"model/person::{|id|}Person\"))\n"));
        await session.OpenAsync("src/main.neb");
        await session.OpenAsync("src/model/person.neb");

        Assert.Equal([session.Location("id"), session.Location("class")], await session.RenameAsync("class", "Human"));
    }

    [Fact]
    public async Task TheRenamedProgramDoesTheSame()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb",
            "class {|at|}Person end\nclass Child extends Person end\nprint(reflect.get(\"main::Child\").base == \"main::Person\", reflect.get(\"main::Person\") ~= nil)\n"));
        await session.OpenAsync("src/main.neb");

        var renamed = session.Apply(await session.RenameEditAsync("at", "Human"))["src/main.neb"];

        Assert.Equal("class Human end\nclass Child extends Human end\nprint(reflect.get(\"main::Child\").base == \"main::Human\", reflect.get(\"main::Human\") ~= nil)\n", renamed);
        Assert.Equal("true true\n", RefactoredProgram.Run(session.Text("src/main.neb")));
        Assert.Equal("true true\n", RefactoredProgram.Run(renamed));
    }

    [Theory]
    [InlineData("class {|at|}Person end\nlocal function find(name: string): any return reflect.get(\"main::\" .. name) end\nprint(find(\"x\"))\n")]
    [InlineData("class {|at|}Person end\nlocal prefix = \"main::\"\nlocal function find(name: string): any\n    local id = prefix .. name\n    return reflect.get(id)\nend\nprint(find(\"x\"))\n")]
    [InlineData("class {|at|}Person end\nlocal function find(name: string): any return reflect.get(`main::{name}`) end\nprint(find(\"x\"))\n")]
    [InlineData("class {|at|}Person end\nlocal function find(name: string): any return reflect.get(string.format(\"main::%s\", name)) end\nprint(find(\"x\"))\n")]
    [InlineData("class {|at|}Person end\nlocal function find(name: string): any return reflect.get((\"main::%s\"):format(name)) end\nprint(find(\"x\"))\n")]
    [InlineData("class {|at|}Person end\nlocal function find(name: string): any return reflect.get(table.concat({ \"main\", name }, \"::\")) end\nprint(find(\"x\"))\n")]
    public Task AnIdPutTogetherAtRuntime(string program) => RefusesAsync("puts an id for 'reflect' together at runtime, which may be the one of 'Person'", program);

    [Theory]
    [InlineData("class {|at|}Person end\nfor _, found in ipairs(reflect.classes()) do print(found.name == \"Person\") end\n", "Person")]
    [InlineData("class Person\n    {|at|}age: number = 1\nend\nfor _, field in ipairs(reflect.get(\"main::Person\").fields) do print(field.name == \"age\") end\n", "age")]
    [InlineData("class Person\n    function {|at|}greet(): number return 1 end\nend\nfor _, method in ipairs(reflect.get(\"main::Person\").methods) do print(method.name == \"greet\") end\n", "greet")]
    [InlineData("enum Color\n    {|at|}Red = 1\nend\nfor _, member in ipairs(reflect.get(\"main::Color\").members) do print(member.name == \"Red\") end\n", "Red")]
    [InlineData("function {|at|}greet(): number return 1 end\nfor _, found in ipairs(reflect.functions()) do print(found.name == \"greet\") end\n", "greet")]
    [InlineData("function greet({|at|}who: string): string return who end\nfor _, parameter in ipairs(reflect.get(\"main::greet\").params) do print(parameter.name == \"who\") end\n", "who")]
    public Task ANameComparedWithWhatReflectGives(string program, string name) =>
        RefusesAsync($"the text \"{name}\" at src/main.neb:", program);

    [Fact]
    public Task AnIdThatIsNotWrittenPlainly() =>
        RefusesAsync("stands for 'Person' but is not written that way", "class {|at|}Person end\nprint(reflect.get(\"main::\\80erson\"))\n");

    [Theory]
    [InlineData("class {|at|}Person end\nprint(\"main::Person\")\n")]
    [InlineData("class {|at|}Person end\nlocal reflect = { get = function(id: string): string return id end }\nprint(reflect.get(\"main::Person\"))\n")]
    [InlineData("class {|at|}Person end\nlocal function find(name: string): any return reflect.get(\"other::\" .. name) end\nprint(find(\"x\"))\n")]
    [InlineData("function {|at|}greet(): number return 1 end\nprint(reflect.get(\"main::other\"), \"greet\")\n")]
    public async Task OtherTextsStayAsTheyAre(string program)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", program));
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("at")], await session.RenameAsync("at", "Renamed"));
    }

    [Fact]
    public async Task TheReferencesOfAClassIncludeItsIds()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "class {|class|}Person end\nprint(reflect.get(\"main::{|id|}Person\"))\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("class"), session.Location("id")], await session.ReferencesAsync("class", includeDeclaration: true));
        Assert.Equal([session.Location("class"), session.Location("id")], await session.ReferencesAsync("id", includeDeclaration: true));
    }

    private static async Task RefusesAsync(string reason, string program)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", program));
        await session.OpenAsync("src/main.neb");

        Assert.Contains(reason, await session.RenameRefusalAsync("at", "Renamed"));
    }
}
