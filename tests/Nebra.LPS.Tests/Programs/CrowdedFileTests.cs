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
}
