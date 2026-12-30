using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// Which places a rename reaches. Every place a test expects is marked with <c>{|name|}</c>; the
/// rename starts at each of them in turn and has to edit all of them and nothing else.
/// </summary>
public sealed class RenameReachTests
{
    [Fact]
    public Task CallsAfterAwait() => EditsEveryMarkAsync(
        ("src/main.neb", "async function {|1|}load(v: number): number return v end\nasync function run(): nil\n    local r = await {|2|}load(1)\n    print(r)\nend\nrun()\n"));

    [Fact]
    public Task TheNameOfACatchBlock() => EditsEveryMarkAsync(
        ("src/main.neb", "try\n    error(\"x\")\ncatch ({|1|}problem)\n    print({|2|}problem)\nend\n"));

    [Fact]
    public Task DefaultValuesOfParameters() => EditsEveryMarkAsync(
        ("src/main.neb", "local v = 3\nlocal function f({|1|}v: number, o: number = {|2|}v): number\n    return {|3|}v + o\nend\nprint(f(1), v)\n"));

    [Fact]
    public Task AnEnumInADefaultValue() => EditsEveryMarkAsync(
        ("src/main.neb", "enum {|1|}Color\n    Red\n    Blue\nend\nlocal function paint(color: {|2|}Color = {|3|}Color.Blue): boolean\n    return color == {|4|}Color.Blue\nend\nprint(paint())\n"));

    [Fact]
    public Task TypesWhereverTheyAreWritten() => EditsEveryMarkAsync(
        ("src/main.neb",
            """
            interface {|1|}Part
                size: number
            end
            local function isPart(v: any): v is {|2|}Part return v is {|3|}Part end
            extend {|4|}Part
                function twice(): {|5|}Part
                    local other: {|6|}Part = self
                    return other
                end
            end
            local change = function(value: {|7|}Part): {|8|}Part return value end
            local part: {|9|}Part = { size = 1 }
            local same = part as {|10|}Part
            local text = match part case p: {|11|}Part then "part" case _ then "none" end
            print(isPart(part), change(same).size, text)
            local parts: { [string]: {|12|}Part[] } = {}
            print(parts)
            """));

    [Fact]
    public Task BothEndsOfAnImportWithAnAlias() => EditsEveryMarkAsync(
        ("src/lib.neb", "export local {|1|}origin = 1\n"),
        ("src/main.neb", "import { {|2|}origin as start } from \"lib\"\nprint(start)\n"));

    [Fact]
    public Task TheAliasOfAnImportOnly() => EditsEveryMarkAsync(
        ("src/lib.neb", "export local origin = 1\n"),
        ("src/main.neb", "import { origin as {|1|}start } from \"lib\"\nprint({|2|}start)\n"));

    [Fact]
    public Task ANameHandedOnByAnotherModule() => EditsEveryMarkAsync(
        ("src/lib.neb", "export local {|1|}origin = 1\n"),
        ("src/middle.neb", "export { {|2|}origin } from \"lib\"\n"),
        ("src/main.neb", "import { {|3|}origin } from \"middle\"\nprint({|4|}origin)\n"));

    [Fact]
    public Task WhatIsReadFromAWholeModule() => EditsEveryMarkAsync(
        ("src/lib.neb", "export function {|1|}helper(): number return 1 end\n"),
        ("src/main.neb", "import * as lib from \"lib\"\nimport whole from \"lib\"\nprint(lib.{|2|}helper(), whole.{|3|}helper())\n"));

    [Fact]
    public Task EveryOverload() => EditsEveryMarkAsync(
        ("src/main.neb", "local function {|1|}show(a: number): string return \"n\" end\nlocal function {|2|}show(a: string): string return \"s\" end\nprint({|3|}show(1), {|4|}show(\"a\"))\n"));

    [Fact]
    public Task FieldsOfAClass() => EditsEveryMarkAsync(
        ("src/point.neb", "export class Point\n    {|1|}x: number\n    constructor(x: number)\n        self.{|2|}x = x\n    end\nend\n"),
        ("src/main.neb", "import { Point } from \"point\"\nlocal p = new Point(1)\np.{|3|}x = 2\nprint(p.{|4|}x, p[\"{|5|}x\"])\n"));

    [Fact]
    public Task MethodsThroughBaseClassesAndInterfaces() => EditsEveryMarkAsync(
        ("src/main.neb",
            """
            interface Sized
                method {|1|}length(): number
            end
            abstract class Base
                abstract function {|2|}length(): number
            end
            class Line extends Base implements Sized
                override function {|3|}length(): number return 1 end
            end
            class Double extends Line
                override function {|4|}length(): number return super:{|5|}length() * 2 end
            end
            local sized: Sized = new Double()
            print(sized:{|6|}length(), new Line():{|7|}length())
            """));

    [Fact]
    public Task StaticMembersByTheirBareName() => EditsEveryMarkAsync(
        ("src/main.neb", "class Counter\n    static {|1|}made: number = 0\n    static function next(): number\n        return {|2|}made + 1\n    end\nend\nprint(Counter.{|3|}made, Counter.next())\n"));

    [Fact]
    public Task Accessors() => EditsEveryMarkAsync(
        ("src/main.neb",
            """
            class Temperature
                degrees: number = 0
                get {|1|}value(): number return self.degrees end
                set {|2|}value(v: number) self.degrees = v end
            end
            local t = new Temperature()
            t.{|3|}value = 3
            print(t.{|4|}value)
            """));

    [Fact]
    public Task MembersOfAnEnum() => EditsEveryMarkAsync(
        ("src/main.neb", "enum Color\n    {|1|}Red\n    Blue\nend\nlocal c: Color = {|2|}Red\nprint(c == Color.{|3|}Red, c == {|4|}Red)\n"));

    [Fact]
    public Task ExtensionMethods() => EditsEveryMarkAsync(
        ("src/main.neb", "extend string\n    function {|1|}shout(): string return self .. \"!\" end\nend\nprint((\"a\"):{|2|}shout())\n"));

    [Fact]
    public Task TypeParameters() => EditsEveryMarkAsync(
        ("src/main.neb", "local function same<{|1|}T>(a: {|2|}T, b: {|3|}T[]): {|4|}T\n    local c: {|5|}T = a\n    return c\nend\nprint(same(1, { 2 }))\n"));

    [Fact]
    public Task FieldsOfAnInterfaceInTheTablesUsedForIt() => EditsEveryMarkAsync(
        ("src/main.neb",
            """
            interface Point
                {|1|}x: number
                y: number
            end
            local function take(point: Point): number return point.{|2|}x end
            local plain = { {|3|}x = 1, y = 2 }
            print(take(plain), take({ {|4|}x = 3, y = 4 }), plain.{|5|}x)
            local part: Partial<Point> = { {|6|}x = 5 }
            local key: Point["{|7|}x"] = 1
            print(part.{|8|}x, key)
            """));

    [Fact]
    public Task FunctionsOfAPlainTable() => EditsEveryMarkAsync(
        ("src/main.neb", "local M = {}\nfunction M.{|1|}start(): number return 1 end\nfunction M:run(): number return self.{|2|}start() end\nprint(M.{|3|}start(), M:run())\n"));

    [Fact]
    public Task OnlyTheLabelAGotoJumpsTo() => EditsEveryMarkAsync(
        ("src/main.neb",
            """
            for i = 1, 2 do
                if i == 1 then goto {|1|}skip end
                print(i)
                ::{|2|}skip::
            end
            for i = 1, 2 do
                if i == 1 then goto skip end
                print(i)
                ::skip::
            end
            """));

    [Fact]
    public Task OnlyTheVariableMeantAndNotAnotherOfTheSameName() => EditsEveryMarkAsync(
        ("src/main.neb", "local {|1|}total = 1\ndo\n    local total = 2\n    print(total)\nend\nprint({|2|}total)\n"));

    private static async Task EditsEveryMarkAsync(params (string Path, string Text)[] files)
    {
        await using var session = await LspSession.StartAsync(files);
        foreach (var (path, _) in files) await session.OpenAsync(path);

        var marks = files.SelectMany(file => MarkedSource.Parse(file.Text).Markers.Keys).ToList();
        var expected = marks.Select(session.Location)
            .OrderBy(location => location.Path, StringComparer.Ordinal).ThenBy(location => location.Line).ThenBy(location => location.Character).ToList();

        foreach (var mark in marks)
        {
            Assert.Equal(expected, await session.RenameAsync(mark, "renamed"));
        }
    }

    [Theory]
    [InlineData("origin")]
    [InlineData("import")]
    [InlineData("export")]
    [InlineData("use")]
    [InlineData("far")]
    public async Task ANameImportedAndPassedOnInOneFileIsRenamedInBothPlaces(string marker)
    {
        await using var session = await LspSession.StartAsync(
            ("src/base.neb", "export local {|origin|}size = 1\n"),
            ("src/both.neb", "import { {|import|}size } from \"base\"\nexport { {|export|}size } from \"base\"\nprint({|use|}size)\n"),
            ("src/main.neb", "import { size } from \"both\"\nprint({|far|}size)\n"));
        foreach (var file in (string[])["src/base.neb", "src/both.neb", "src/main.neb"]) Assert.Empty(await session.OpenAsync(file));

        var renamed = await session.RenameAsync(marker, "extent");

        Assert.Equal([("src/base.neb", 0), ("src/both.neb", 0), ("src/both.neb", 1), ("src/both.neb", 2), ("src/main.neb", 0), ("src/main.neb", 1)],
            renamed.Select(place => (place.Path, place.Line)));
    }
}
