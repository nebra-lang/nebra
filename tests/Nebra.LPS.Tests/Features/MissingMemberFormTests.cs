using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

/// <summary>"Implement missing members" writes a member with everything its declaration has, so that the compiler takes it for that member.</summary>
public sealed class MissingMemberFormTests
{
    private const string StrictNil = "name = \"lps-test\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\n\n[rules]\nstrict_nil = true\n";

    [Theory]
    [InlineData("abstract function area(scale: number = 2): number", "override function area(scale: number = 2): number")]
    [InlineData("abstract function area(name: string, scale: number? = nil, unit: string = \"a\" .. \"b\"): number", "override function area(name: string, scale: number? = nil, unit: string = \"a\" .. \"b\"): number")]
    [InlineData("abstract function area(text: string = \"\\\"a\\\"\\n\", size: number = (1 + 2) * -3, list: number[] = {}): number", "override function area(text: string = \"\\\"a\\\"\\n\", size: number = (1 + 2) * -3, list: number[] = {}): number")]
    [InlineData("abstract function area(scale: number = Shape.unit, other: number = scale): number", "override function area(scale: number = Shape.unit, other: number = scale): number")]
    [InlineData("abstract function area(by: (number) -> number = function(value: number): number return value end): number", "override function area(by: (number) -> number = function(value: number): number return value end): number")]
    [InlineData("abstract function area(scale: number?): number?", "override function area(scale: number?): number?")]
    [InlineData("abstract function area(...): number", "override function area(...): number")]
    [InlineData("abstract function area(first: number = 1, ...sides: number): number", "override function area(first: number = 1, ...sides: number): number")]
    [InlineData("abstract async function area(scale: number = 2): number", "override async function area(scale: number = 2): number")]
    [InlineData("abstract function area<T>(scale: number = 2): number", "override function area<T>(scale: number = 2): number")]
    [InlineData("abstract function area<K, V extends Shape>(key: K, value: V, by: (V) -> K, scale: number = 2): V", "override function area<K, V extends Shape>(key: K, value: V, by: (V) -> K, scale: number = 2): V")]
    [InlineData("protected abstract function area(scale: number = 2): number", "protected override function area(scale: number = 2): number")]
    [InlineData("protected abstract async function area(scale: number): number", "protected override async function area(scale: number): number")]
    [InlineData("abstract function area(): (number, ...string)", "override function area(): (number, ...string)")]
    public async Task AnAbstractMethodIsWrittenAsItIsDeclared(string declared, string expected)
    {
        var shape = $"abstract class Shape\n    static unit: number = 1\n    {declared}\nend\n";

        var changed = await Implemented(shape + "class {|cursor|}Square extends Shape\nend\nprint(new Square() ~= nil)\n");

        Assert.Equal($"{shape}class Square extends Shape\n    {expected}\n        error(\"area is not implemented\")\n    end\nend\nprint(new Square() ~= nil)\n", changed);
    }

    /// <summary>A class takes over a default value of an interface, but only for a method and only one that names nothing.</summary>
    [Theory]
    [InlineData("method area(scale: number = 2): number", "function area(scale: number): number")]
    [InlineData("method area(unit: Unit = Unit.Meter, scale: number = 2): number", "function area(unit: Unit = Unit.Meter, scale: number): number")]
    [InlineData("function area(scale: number = 2): number", "static function area(scale: number = 2): number")]
    [InlineData("async function area<T>(value: T): T", "static async function area<T>(value: T): T")]
    public async Task AMethodOfAnInterfaceHasTheDefaultsTheClassDoesNotTakeOver(string declared, string expected)
    {
        var sized = $"enum Unit\n    Meter = \"m\"\nend\ninterface Sized\n    {declared}\nend\n";

        var changed = await Implemented(sized + "class {|cursor|}Square implements Sized\nend\n");

        Assert.Equal($"{sized}class Square implements Sized\n    {expected}\n        error(\"area is not implemented\")\n    end\nend\n", changed);
    }

    [Fact]
    public async Task TheTypesOfAGenericClassAreFilledIn()
    {
        const string shape = "abstract class Shape<T>\n    abstract function area<K extends T>(value: K, other: T? = nil, count: number = 3): T[]\nend\n";

        var ofNumber = await Implemented(shape + "class {|cursor|}Square extends Shape<number>\nend\n");
        var ofParameter = await Implemented(shape + "class {|cursor|}Square<A> extends Shape<A>\nend\n");

        Assert.Contains("override function area<K extends number>(value: K, other: number? = nil, count: number = 3): number[]\n", ofNumber);
        Assert.Contains("override function area<K extends A>(value: K, other: A? = nil, count: number = 3): A[]\n", ofParameter);
    }

    [Theory]
    [InlineData("abstract class Shape\n    abstract function area(scale: number): number\n    abstract function area(scale: string = \"x\"): number\nend\n", "extends Shape", "override ")]
    [InlineData("interface Shape\n    method area(scale: number): number\n    method area(scale: string): number\nend\n", "implements Shape", "")]
    public async Task EveryOverloadIsWrittenThatIsNotThere(string shape, string parent, string modifiers)
    {
        var none = await Implemented($"{shape}class {{|cursor|}}Square {parent}\nend\n");
        var one = await Implemented($"{shape}class {{|cursor|}}Square {parent}\n    {modifiers}function area(scale: number): number return scale end\nend\nprint(new Square():area(1))\n");

        Assert.Contains($"    {modifiers}function area(scale: number): number\n        error(", none);
        Assert.Contains($"    {modifiers}function area(scale: string", none);
        Assert.DoesNotContain($"    {modifiers}function area(scale: number): number\n        error(", one);
        Assert.Contains($"    {modifiers}function area(scale: string", one);
    }

    [Fact]
    public async Task AnOverloadWithABodyInTheInterfaceIsNotMissing()
    {
        var changed = await Implemented("interface Sized\n    method area(scale: number): number return 1 end\n    method area(scale: string): number\nend\nclass {|cursor|}Square implements Sized\nend\n");

        Assert.EndsWith("class Square implements Sized\n    function area(scale: string): number\n        error(\"area is not implemented\")\n    end\nend\n", changed);
    }

    /// <summary>A field of an interface is there to be read and to be written.</summary>
    [Theory]
    [InlineData("class {|cursor|}Shop implements Named\n    get name(): string return \"x\" end\nend\n",
        "class Shop implements Named\n    get name(): string return \"x\" end\n\n    set name(value: string)\n        -- TODO: implement\n    end\nend\n")]
    [InlineData("class {|cursor|}Shop implements Named\n    set name(value: string) end\nend\n",
        "class Shop implements Named\n    set name(value: string) end\n\n    get name(): string\n        error(\"name is not implemented\")\n    end\nend\n")]
    [InlineData("class Base\n    get name(): string return \"x\" end\nend\nclass {|cursor|}Shop extends Base implements Named\nend\n",
        "class Base\n    get name(): string return \"x\" end\nend\nclass Shop extends Base implements Named\n    set name(value: string)\n        -- TODO: implement\n    end\nend\n")]
    [InlineData("class {|cursor|}Shop implements Named\n    get name(): string return \"x\" end\n    set name(value: string) end\nend\n", null)]
    public async Task TheOtherAccessorOfAFieldIsWritten(string source, string? expected)
    {
        const string named = "interface Named\n    name: string\nend\n";

        Assert.Equal(expected == null ? null : named + expected, await Implemented(named + source));
    }

    [Fact]
    public async Task WhatADefaultOfAnotherModuleNamesIsImported()
    {
        var changed = await Implemented("import { Shape } from \"shape\"\nclass {|cursor|}Square extends Shape\nend\nprint(new Square() ~= nil)\n",
            ("src/shape.neb", "export enum Unit\n    Meter = \"m\"\nend\nexport local standard = 5\nexport abstract class Shape\n    static size: number = 3\n    abstract function area(unit: Unit = Unit.Meter, scale: number = standard, more: number = Shape.size): number\nend\n"));

        Assert.StartsWith("import { Shape, Unit, standard } from \"shape\"\nclass Square extends Shape\n    override function area(unit: Unit = Unit.Meter, scale: number = standard, more: number = Shape.size): number\n", changed);
    }

    /// <summary>The argument can still be left out, and what it stands for then is left to write.</summary>
    [Theory]
    [InlineData("", "local standard = 5\n")]
    [InlineData("local standard = \"text\"\n", "export local standard = 5\n")]
    public async Task ADefaultTheClassCannotNameIsNil(string own, string declared)
    {
        var changed = await Implemented($"import {{ Shape }} from \"shape\"\n{own}class {{|cursor|}}Square extends Shape\nend\n",
            ("src/shape.neb", declared + "export abstract class Shape\n    abstract function area(scale: number = standard, last: number = 1): number\nend\n"));

        Assert.Contains("override function area(scale: number = nil, last: number = 1): number\n", changed);
    }

    [Fact]
    public async Task WithStrictNilTheCompilerAsksForADefaultThatCannotBeNamed()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", StrictNil),
            ("src/shape.neb", "local standard = 5\nexport abstract class Shape\n    abstract function area(scale: number = standard): number\nend\n"),
            ("src/main.neb", "import { Shape } from \"shape\"\nclass {|cursor|}Square extends Shape\nend\n"));
        await session.OpenAsync("src/main.neb");

        var action = Assert.Single(await session.CodeActionsAtAsync("cursor"), action => action.Title == "Implement missing members on 'Square'");
        var changed = session.Apply(action.Edit)["src/main.neb"];
        var errors = (await session.ChangeAsync("src/main.neb", changed, 2)).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        Assert.Contains("override function area(scale: number = nil): number\n", changed);
        Assert.Contains("possibly nil", Assert.Single(errors).Message);
    }

    /// <summary>The program with the members written, which has to compile, or null when nothing is offered.</summary>
    private static async Task<string?> Implemented(string source, params (string Path, string Text)[] files)
    {
        await using var session = await LspSession.StartAsync([.. files, ("src/main.neb", source)]);
        var before = await session.OpenAsync("src/main.neb");
        var actions = await session.CodeActionsAtAsync("cursor", null, before);
        if (actions.SingleOrDefault(action => action.Title.StartsWith("Implement missing members", StringComparison.Ordinal)) is not { } offered) return null;

        var changed = session.Apply(offered.Edit)["src/main.neb"];
        Assert.DoesNotContain(await session.ChangeAsync("src/main.neb", changed, 2), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return changed;
    }
}
