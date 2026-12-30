namespace Nebra.LPS.Tests.Programs;

/// <summary>Code nested deeper than the parser of Lua goes, by its author or by what the compiler makes of a long chain.</summary>
public sealed class NestedProgramTests
{
    public static TheoryData<string> Targets => ["5.1", "5.2", "5.3", "5.4", "jit"];

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private static string Check(string target, string source) => LuaProgram.Of(("main.neb", source)).Check(target);

    [Theory]
    [MemberData(nameof(Targets))]
    public void AChainOfExtensionCallsMayBeOfAnyLength(string target)
    {
        var main = "extend number\n    function plus(other: number): number return self + other end\nend\n"
            + "local mut n = 0\nlocal function next(): number\n    n++\n    return n\nend\n"
            + $"print((1){Repeat(":plus(1)", 250)})    --> 251\n"
            + $"print(next() * 1000 + next(){Repeat(":plus(next())", 120)}, n)    --> 8502	122\n"
            + $"print(n < 0 and (1){Repeat(":plus(next())", 120)}, n)    --> false	122\n";

        Assert.Equal("", Check(target, main));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void AChainOfOperatorsMayBeOfAnyLength(string target)
    {
        var main = "class Total\n    value: number = 0\nend\nextend Total\n    operator +(other: number): Total\n        self.value = self.value + other\n        return self\n    end\nend\n"
            + $"local total = new Total(){Repeat(" + 2", 250)}\nprint(total.value)    --> 500\n"
            + $"local number = 1000.5\nprint(number{Repeat(" // 1", 250)} == 1000)    --> true\n";

        Assert.Equal("", Check(target, main));
        if (target is not ("5.1" or "5.2")) Assert.Equal("", Check(target, $"local bits = 1023\nprint(bits{Repeat(" & 511", 250)})    --> 511\n"));
    }

    /// <summary>The same code with a level less is fine, so nothing Lua would load is reported. Lua 5.4 also counts what the host has called.</summary>
    [Theory]
    [MemberData(nameof(Targets))]
    public void CodeNestedDeeperThanLuaReadsIsReported(string target)
    {
        var (fewer, ofHost) = target == "5.4" ? (1, 8) : (0, 0);
        var programs = new (int Most, Func<int, string, string> Write)[]
        {
            (197 - fewer, (count, marker) => $"local flag = true\nlocal same = {Repeat("not ", count)}flag{marker}\nprint(same ~= nil and \"end\")"),
            (197 - fewer, (count, marker) => $"local text = \"a\"\nlocal joined = text{Repeat(" .. text", count)}{marker}\nprint(#joined > 1 and \"end\")"),
            (197 - fewer, (count, marker) => $"local flag = true\n{Repeat("if flag then ", count)}flag = false{Repeat(" end", count)}{marker}\nprint(\"end\")"),
            (98, (count, marker) => $"local function same(value: any): any return value end\nsame({Repeat("function() return ", count)}1{Repeat(" end", count)}){marker}\nprint(\"end\")"),
            (49 - fewer, (count, marker) => $"local function one(): number {Repeat("try ", count)}return 1{Repeat(" catch (e) end", count)} return 0 end{marker}\none()\nprint(\"end\")"),
        };

        foreach (var (most, write) in programs)
        {
            Assert.Equal("", Check(target, write(most - ofHost, "") + "    --> end\n"));
            Assert.Equal("", Check(target, write(most + 1, "    --!! E40B0") + "\n"));
        }
    }

    /// <summary>A method waits together with its object, and a call takes one value more on LuaJIT.</summary>
    [Theory]
    [MemberData(nameof(Targets))]
    public void CallsInsideOfCallsThatNeedTooManyValuesAreReported(string target)
    {
        var (fine, tooMany) = target switch { "5.1" or "5.2" => (119, 126), "jit" => (79, 86), _ => (121, 129) };
        string Calls(int count, string marker) =>
            $"class Box\n    function put(value: any): any return value end\nend\nlocal box = new Box()\nbox{Repeat(":put(box", count)}{Repeat(")", count)}{marker}\nprint(\"end\")";

        Assert.Equal("", Check(target, Calls(fine, "") + "    --> end\n"));
        Assert.Equal("", Check(target, Calls(tooMany, "    --!! E4090") + "\n"));
    }
}
