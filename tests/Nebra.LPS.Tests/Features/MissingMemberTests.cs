using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

/// <summary>"Implement missing members" leaves a class that compiles, wherever it is declared and however it is laid out.</summary>
public sealed class MissingMemberTests
{
    private const string Named = "interface Named\n    method name(): string\nend\n";

    [Theory]
    [InlineData(Named + "class {|cursor|}Person implements Named end\n",
        Named + "class Person implements Named\n    function name(): string\n        error(\"name is not implemented\")\n    end\nend\n")]
    [InlineData(Named + "class Person implements Named\n    age: number = 1{|cursor|}\nend\n",
        Named + "class Person implements Named\n    age: number = 1\n\n    function name(): string\n        error(\"name is not implemented\")\n    end\nend\n")]
    [InlineData("interface Many\n\tmethod many(first: string, ...: number): nil\n\tcount: number?\nend\nclass {|cursor|}All implements Many\nend\n",
        "interface Many\n\tmethod many(first: string, ...: number): nil\n\tcount: number?\nend\nclass All implements Many\n\tcount: number?\n\n\tfunction many(first: string, ...: number)\n\t\t-- TODO: implement\n\tend\nend\n")]
    [InlineData("interface Mapper\r\n  method map<A, B>(items: A[], by: (A) -> B): B[]\r\nend\r\nclass {|cursor|}Maps implements Mapper end\r\n",
        "interface Mapper\r\n  method map<A, B>(items: A[], by: (A) -> B): B[]\r\nend\r\nclass Maps implements Mapper\r\n  function map<A, B>(items: A[], by: (A) -> B): B[]\r\n    error(\"map is not implemented\")\r\n  end\r\nend\r\n")]
    [InlineData("interface Box<T>\n    value: T\n    method put(value: T): nil\nend\nclass {|cursor|}Numbers implements Box<number>\nend\n",
        "interface Box<T>\n    value: T\n    method put(value: T): nil\nend\nclass Numbers implements Box<number>\n    value: number\n\n    function put(value: number)\n        -- TODO: implement\n    end\nend\n")]
    [InlineData("interface Loader\n    async method load(path: string): string\nend\nclass {|cursor|}Files implements Loader\nend\n",
        "interface Loader\n    async method load(path: string): string\nend\nclass Files implements Loader\n    async function load(path: string): string\n        error(\"load is not implemented\")\n    end\nend\n")]
    [InlineData("interface Check\n    method isText(value: any): value is string\nend\nclass {|cursor|}Checks implements Check\nend\n",
        "interface Check\n    method isText(value: any): value is string\nend\nclass Checks implements Check\n    function isText(value: any): value is string\n        error(\"isText is not implemented\")\n    end\nend\n")]
    [InlineData("interface Factory\n    function create(name: string): any\n    async function load(): string\nend\nclass {|cursor|}Shop implements Factory\nend\n",
        "interface Factory\n    function create(name: string): any\n    async function load(): string\nend\nclass Shop implements Factory\n    static function create(name: string): any\n        error(\"create is not implemented\")\n    end\n\n    static async function load(): string\n        error(\"load is not implemented\")\n    end\nend\n")]
    [InlineData("interface Sink\n    method put(value: number): nil\n    method put(value: string): nil\nend\nclass {|cursor|}Log implements Sink\nend\n",
        "interface Sink\n    method put(value: number): nil\n    method put(value: string): nil\nend\nclass Log implements Sink\n    function put(value: number)\n        -- TODO: implement\n    end\n\n    function put(value: string)\n        -- TODO: implement\n    end\nend\n")]
    [InlineData("abstract class Shape\n    abstract function area(scale: number): number\n    abstract function name(): string\n    function kind(): string return \"shape\" end\nend\nclass {|cursor|}Square extends Shape\n    override function name(): string return \"square\" end\nend\n",
        "abstract class Shape\n    abstract function area(scale: number): number\n    abstract function name(): string\n    function kind(): string return \"shape\" end\nend\nclass Square extends Shape\n    override function name(): string return \"square\" end\n\n    override function area(scale: number): number\n        error(\"area is not implemented\")\n    end\nend\n")]
    [InlineData("interface Base\n    method first(): number\nend\ninterface More extends Base\n    method second(): number\nend\nclass {|cursor|}Both implements More\n    function second(): number return 2 end\nend\n",
        "interface Base\n    method first(): number\nend\ninterface More extends Base\n    method second(): number\nend\nclass Both implements More\n    function second(): number return 2 end\n\n    function first(): number\n        error(\"first is not implemented\")\n    end\nend\n")]
    [InlineData("interface Sized\n    method size(unit: string = \"m\"): number\nend\nclass {|cursor|}Sizes implements Sized\nend\nlocal sized: Sized = new Sizes()\nprint(sized ~= nil)\n", null)]
    [InlineData(Named + "do\n    class {|cursor|}Person implements Named\n    end\nend\n",
        Named + "do\n    class Person implements Named\n        function name(): string\n            error(\"name is not implemented\")\n        end\n    end\nend\n")]
    public async Task TheMembersAreWrittenIntoTheClass(string source, string? expected)
    {
        var changed = await Implemented(source);

        Assert.NotNull(changed);
        if (expected != null) Assert.Equal(expected, changed);
    }

    /// <summary>What such a field starts with is for the author to say, and the compiler asks for it.</summary>
    [Fact]
    public async Task AFieldThatMustNotBeNilIsWrittenWithoutAValue()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", "name = \"lps-test\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\n\n[rules]\nstrict_nil = true\n"),
            ("src/main.neb", "interface Labelled\n    label: string\nend\nclass {|cursor|}Shop implements Labelled\nend\n"));
        await session.OpenAsync("src/main.neb");

        var action = Assert.Single(await session.CodeActionsAtAsync("cursor"), action => action.Title == "Implement missing members on 'Shop'");

        Assert.Equal("interface Labelled\n    label: string\nend\nclass Shop implements Labelled\n    label: string\nend\n", session.Apply(action.Edit)["src/main.neb"]);
    }

    [Theory]
    [InlineData(Named + "class Person implements Named\n    function name(): string return \"ada\" end\nend\nclass {|cursor|}Child extends Person implements Named\nend\n")]
    [InlineData("interface Aged\n    age: number\nend\nclass Person\n    age: number = 1\nend\nclass {|cursor|}Child extends Person implements Aged\nend\n")]
    [InlineData("interface Greeter\n    method greet(): string return \"hi\" end\nend\nclass {|cursor|}Person implements Greeter\nend\n")]
    [InlineData("abstract class Shape\n    abstract function area(): number\nend\nabstract class {|cursor|}Round extends Shape\nend\n")]
    [InlineData("class {|cursor|}Person\nend\n")]
    public async Task NothingIsOfferedWhereNothingIsMissing(string source)
    {
        var changed = await Implemented(source);

        Assert.Null(changed);
    }

    [Theory]
    [InlineData("import { Keeper } from \"zoo/keeper\"\n\nclass {|cursor|}Person implements Keeper\nend\n",
        "import { Keeper } from \"zoo/keeper\"\nimport type { Animal, Food } from \"zoo/animal\"\n\nclass Person implements Keeper\n")]
    [InlineData("import { Animal } from \"zoo/animal\"\nimport { Keeper } from \"zoo/keeper\"\n\nprint(Animal ~= nil)\nclass {|cursor|}Person implements Keeper\nend\n",
        "import { Animal, Food } from \"zoo/animal\"\nimport { Keeper } from \"zoo/keeper\"\n\nprint(Animal ~= nil)\nclass Person implements Keeper\n")]
    [InlineData("import { Animal as Beast, Food } from \"zoo/animal\"\nimport { Keeper } from \"zoo/keeper\"\n\nprint(Beast ~= nil, Food ~= nil)\nclass {|cursor|}Person implements Keeper\nend\n",
        "import { Animal, Animal as Beast, Food } from \"zoo/animal\"\nimport { Keeper } from \"zoo/keeper\"\n\nprint(Beast ~= nil, Food ~= nil)\nclass Person implements Keeper\n")]
    public async Task TypesOfOtherModulesAreImported(string source, string expectedStart)
    {
        var changed = await Implemented(source,
            ("src/zoo/animal.neb", "export class Animal\n    name: string = \"\"\nend\nexport enum Food\n    Hay\nend\n"),
            ("src/zoo/keeper.neb", "import { Animal, Food } from \"zoo/animal\"\nexport interface Keeper\n    method feed(animal: Animal, food: Food?): Animal[]\nend\n"));

        Assert.Equal(expectedStart + "    function feed(animal: Animal, food: Food?): Animal[]\n        error(\"feed is not implemented\")\n    end\nend\n", changed);
    }

    /// <summary>The program with the members written, which has to compile, or null when nothing is offered.</summary>
    private static async Task<string?> Implemented(string source, params (string Path, string Text)[] files)
    {
        await using var session = await LspSession.StartAsync([.. files, ("src/main.neb", source)]);
        var before = await session.OpenAsync("src/main.neb");
        var actions = await session.CodeActionsAtAsync("cursor", null, before);

        var action = actions.SingleOrDefault(candidate => candidate.Title.StartsWith("Implement missing members", StringComparison.Ordinal));
        if (action == null)
        {
            Assert.DoesNotContain(before, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            return null;
        }

        var changed = session.Apply(action.Edit)["src/main.neb"];
        Assert.DoesNotContain(await session.ChangeAsync("src/main.neb", changed, 2), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return changed;
    }
}
