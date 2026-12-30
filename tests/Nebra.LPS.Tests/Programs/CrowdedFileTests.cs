namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// Files with more names than Lua allows local variables in a function, or with a function using
/// more variables of the code around it than it may.
/// </summary>
public sealed class CrowdedFileTests
{
    public static TheoryData<string> Targets => ["5.1", "5.2", "5.3", "5.4", "jit"];

    private static string Repeat(int count, Func<int, string> write) => string.Concat(Enumerable.Range(0, count).Select(write));

    private static string List(int count, Func<int, string> write) => string.Join(", ", Enumerable.Range(0, count).Select(write));

    [Theory]
    [MemberData(nameof(Targets))]
    public void AModuleMayDeclareAndImportHundredsOfNames(string target)
    {
        var library = Repeat(120, i => $"export function f{i}(): number\n    return {i}\nend\n")
            + Repeat(90, i => $"export local value{i}: number = f{i}()\n")
            + "export class Base\n    size: number = 1\n    static count: number = 0\n\n    function grow(): number\n        Base.count = Base.count + 1\n        return self.size + f1()\n    end\nend\n"
            + Repeat(40, i => $"export class C{i} extends {(i == 0 ? "Base" : $"C{i - 1}")}\n    n{i}: number = value{i}\nend\n")
            + "export enum Color\n    Red\n    Green\nend\n"
            + "export function early(): number\n    return late()\nend\nexport function late(): number\n    return f7()\nend\n"
            + "export function pick(value: number): string\n    return \"number\"\nend\nexport function pick(value: string): string\n    return \"string\"\nend\n";
        var names = $"{List(120, i => $"f{i}")}, {List(90, i => $"value{i}")}, {List(40, i => $"C{i}")}, Base, Color, early, pick";
        var main = $"import {{ {names} }} from \"lib\"\nimport * as lib from \"lib\"\n"
            + $"print({string.Join(" + ", Enumerable.Range(0, 120).Select(i => $"f{i}()"))})    --> 7140\n"
            + $"print({string.Join(" + ", Enumerable.Range(0, 90).Select(i => $"value{i}"))})    --> 4005\n"
            + "local last = new C39()\nprint(last:grow(), last.n39, last instanceof C3, Base.count)    --> 2	39	true	1\n"
            + $"print({string.Join(" + ", Enumerable.Range(0, 40).Select(i => $"new C{i}().n0"))})    --> 0\n"
            + "print(early(), pick(1), pick(\"a\"), Color.Green, lib.Color.Green)    --> 7	number	string	1	1\n";

        Assert.Empty(LuaProgram.Of(("lib.neb", library), ("main.neb", main)).Check(target));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void AFunctionMayUseMoreNamesOfItsFileThanLuaAllows(string target)
    {
        var main = Repeat(100, i => $"local function f{i}(): number\n    return {i}\nend\n")
            + $"local function sum(): number\n    local nested = function(): number\n        return {string.Join(" + ", Enumerable.Range(0, 80).Select(i => $"f{i}()"))}\n    end\n    return nested()\nend\n"
            + "print(sum(), f99())    --> 3160	99\n";

        Assert.Empty(LuaProgram.Of(("main.neb", main)).Check(target));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void AFileMayHaveHundredsOfVariables(string target)
    {
        var main = Repeat(230, i => $"local mut a{i}, b{i} = {i}, tostring({i})\n")
            + "a229 = a229 + 1\na228++\nlocal function read(): number\n    a0 = a0 + 5\n    return a0\nend\n"
            + "print(a229, a228, b229, read(), a0)    --> 230	229	229	5	5\n";

        Assert.Empty(LuaProgram.Of(("main.neb", main)).Check(target));
    }

    [Fact]
    public void AFunctionWithTooManyVariablesIsReported()
    {
        var main = "local function f(first: number, second: number)\n" + Repeat(197, i => $"    local a{i} = {i}\n")
            + "    do\n        local inner = 1\n    end\n    local fits = 1\n    local many = 2    --!! E4059\n    local more = 3\nend\nf(1, 2)\n";

        Assert.Empty(LuaProgram.Of(("main.neb", main)).Check("5.4"));
    }

    private static string FunctionWith(int variables, string body) =>
        "local function outer()\n" + Repeat(variables, i => $"    local v{i} = 1\n") + body + "end\nouter()\n";

    private static string Sum(int variables) => string.Join(" + ", Enumerable.Range(0, variables).Select(i => $"v{i}"));

    [Theory]
    [MemberData(nameof(Targets))]
    public void VariablesTheCompilerAddsCountToo(string target)
    {
        var print = $"    print({Sum(200)})";

        Assert.Empty(LuaProgram.Of(("main.neb", FunctionWith(200, $"{print}    --> 200\n"))).Check(target));
        Assert.Empty(LuaProgram.Of(("main.neb", FunctionWith(200, $"{print}\n    print(v1++)    --!! E4059\n"))).Check(target));
        Assert.Empty(LuaProgram.Of(("main.neb", FunctionWith(198, $"    for i = 1, 2 do print(i) end    --!! E4059\n    print({Sum(198)})\n"))).Check(target));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void AFunctionUsingTooManyVariablesAroundItIsReportedWhereLuaRejectsIt(string target)
    {
        var (most, marker) = target is "5.1" or "jit" ? (60, "    --!! E4068") : (62, "");

        Assert.Empty(LuaProgram.Of(("main.neb", FunctionWith(60, $"    local inner = function() return {Sum(60)} end\n    print(inner())    --> 60\n"))).Check(target));
        Assert.Empty(LuaProgram.Of(("main.neb", FunctionWith(most + 1, $"    local inner = function() return {Sum(most + 1)} end{marker}\n    print(inner()){(marker == "" ? "    --> 63" : "")}\n"))).Check(target));
        Assert.Empty(LuaProgram.Of(("main.neb", FunctionWith(60, $"    local inner = function()\n        try\n            print({Sum(60)}){(marker == "" ? "    --> 60" : marker)}\n        catch (e)\n        end\n    end\n    inner()\n"))).Check(target));
    }

    private const string PlainIndices = "--! [code]\n--! index_base = 1\n";

    [Theory]
    [MemberData(nameof(Targets))]
    public void AFileMayHaveHundredsOfOverloads(string target)
    {
        var main = PlainIndices
            + Repeat(40, i => $"local function f{i}(a: number): number return a + {i} end\nlocal function f{i}(a: string): number return #a + {i} end\n")
            + Repeat(40, i => $"function g{i}(a: number): number return a + {i} end\nfunction g{i}(a: string): number return #a + {i} end\n")
            + Repeat(40, i => $"export function h{i}(a: number): number return a + {i} end\nexport function h{i}(a: string): number return early(a) end\n")
            + "local f1__number = \"own\"\n"
            + "function early(a: string): number return h1(#a) end\n"
            + $"local function sum(): number\n    return {string.Join(" + ", Enumerable.Range(0, 40).Select(i => $"f{i}(1) + g{i}(\"a\") + h{i}(1)"))}\nend\n"
            + "local held: any = f7\nprint(sum(), held(\"abc\"), held(1), h3(\"ab\"), f1__number)    --> 2460	10	8	3	own\n";

        Assert.Empty(LuaProgram.Of(("main.neb", main)).Check(target));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void AFileMayDeclareAndUseHundredsOfExtensionMembers(string target)
    {
        var library = "function twice(value: number): number return value * 2 end\n"
            + "interface Hidden\n    method hidden(): number return twice(4) end\nend\n"
            + "export interface Shape extends Hidden\n    size: number\n    method area(): number return twice(self.size) end\nend\n"
            + "export extend number\n" + Repeat(210, i => $"    function plus{i}(): number return self + {i} end\n") + "end\n"
            + "extend string\n    function shout(): string return self .. \"!\" end\nend\nprint((\"library\"):shout())    --> library!\n";
        var main = PlainIndices + "import { Shape } from \"lib\"\n"
            + "class Square implements Shape\n    size: number = 3\nend\nlocal square = new Square()\nprint(square:area(), square:hidden())    --> 6	8\n"
            + $"local function sum(value: number): number\n    return {string.Join(" + ", Enumerable.Range(0, 210).Select(i => $"value:plus{i}()"))}\nend\nprint(sum(1))    --> 22155\n";

        Assert.Empty(LuaProgram.Of(("lib.neb", library), ("main.neb", main)).Check(target));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void AFileMayImportSeveralNamesOfHundredsOfModules(string target)
    {
        var modules = Enumerable.Range(0, 100).Select(i => ($"part{i}.neb", $"export local a: number = {i}\nexport local b: number = {i} * 2\n"));
        var main = Repeat(100, i => $"import {{ a as a{i}, b as b{i} }} from \"part{i}\"\n")
            + Repeat(100, i => $"local mut c{i} = a{i} + b{i}\n") + "c1++\n"
            + $"print({string.Join(" + ", Enumerable.Range(0, 100).Select(i => $"c{i}"))})    --> 14851\n";

        Assert.Empty(LuaProgram.Of([.. modules, ("main.neb", main)]).Check(target));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void StatementsOfAFileMayNeedHundredsOfTemporaryVariables(string target)
    {
        var main = PlainIndices + "local mut steps = 0\nlocal nothing: number? = nil\nlocal function none(): number? return nothing end\n"
            + Repeat(100, i => $"local a{i} = steps++\n")
            + Repeat(100, i => $"local b{i}, c{i} = nothing ?? none() ?? {i}, steps++\n")
            + Repeat(100, i => $"local d{i} = match steps case 1 then 1 case 2 when nothing == nil then 2 case _ then {i} end\n")
            + "print(steps, a99, b99, c99, d99)    --> 200	99	99	199	99\n";

        Assert.Empty(LuaProgram.Of(("main.neb", main)).Check(target));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void ReflectionFindsWhatACrowdedFileDeclares(string target)
    {
        var main = Repeat(80, i => $"export function f{i}(a: number): number return a + {i} end\nexport function f{i}(a: string): number return #a end\n")
            + "export class Point\n    x: number = 1\nend\nlocal point: any = new Point()\nlocal info = reflect.get(\"main::f3\")\nprint(reflect.typeOf(point).name, reflect.invoke(info, 1), reflect.invoke(info, \"abc\"), #reflect.functions() > 79)    --> Point	4	3	true\n";

        Assert.Empty(LuaProgram.Of(("main.neb", main)).Check(target));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void ATableMayHaveHundredsOfFieldsThatNeedStatements(string target)
    {
        var main = PlainIndices + $"local mut a = 0\nlocal steps = {{ {List(250, _ => "a++")} }}\nprint(#steps, steps[250], a)    --> 250	249	250\n"
            + $"local function named(): {{ [string]: number }}\n    local mut b = 1\n    return {{ {List(120, i => $"[\"k\" .. b] = b++, n{i} = b")} }}\nend\n"
            + "local fields = named()\nprint(fields.k1, fields.k120, fields.n0, fields.n119)    --> 1	120	2	121\n";

        Assert.Empty(LuaProgram.Of(("main.neb", main)).Check(target));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void ACallWithMoreValuesThanLuaCanHoldIsReported(string target)
    {
        var most = target is "5.3" or "5.4" ? 254 : 249;
        var count = "local function count(...: any): number return select(\"#\", ...) end\n";
        var steps = "local function f(): nil\n    local mut a = 1\n    print(count(" + List(130, _ => "a++") + "))    --!! E4090\nend\nf()\n";
        Assert.Empty(LuaProgram.Of(("main.neb", count + steps)).Check(target));

        Assert.Empty(LuaProgram.Of(("main.neb", count + Call(most - 192 - 4, $"    --> {most - 192 - 4}"))).Check(target));
        Assert.Empty(LuaProgram.Of(("main.neb", count + Call(most - 192 - 1, "    --!! E4090"))).Check(target));

        string Call(int arguments, string marker) =>
            FunctionWith(192, $"    print(count({List(arguments, i => $"v{i}")})){marker}\n    print({Sum(192)}){(marker.Contains("-->") ? "    --> 192" : "")}\n");
    }
}
