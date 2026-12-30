using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>"Inline" keeps what a program does, or is not offered.</summary>
public sealed class InlineBehaviourTests
{
    private const string Counter = "local mut calls = 0\nlocal function nxt(): number\n    calls = calls + 1\n    return calls\nend\n";
    private const string Say = "local function say(text: string): string\n    print(\"say \" .. text)\n    return text\nend\n";

    [Theory]
    [InlineData("local t = { n = 1 }\nlocal {|cursor|}before = t.n\nt.n = 5\nprint(before)\n")]
    [InlineData("local l: number[] = { 1 }\nlocal {|cursor|}count = #l\ntable.insert(l, 2)\nprint(count)\n")]
    [InlineData("local {|cursor|}t: { [string]: number } = {}\nt.x = 1\nprint(t.x)\n")]
    [InlineData("local {|cursor|}t = { x = 1 }\nprint(t == t)\n")]
    [InlineData(Counter + "local {|cursor|}v = nxt()\nfor i = 1, 3 do print(v) end\n")]
    [InlineData(Counter + "local {|cursor|}v = nxt()\nlocal f = function(): number return v end\nprint(f(), f())\n")]
    [InlineData(Counter + "local {|cursor|}v = nxt()\nif false then print(v) end\nprint(calls)\n")]
    [InlineData(Counter + "local {|cursor|}v = nxt()\nprint(false and v, calls)\n")]
    [InlineData(Counter + "local {|cursor|}v = nxt()\nprint(calls, v)\n")]
    [InlineData(Counter + "local {|cursor|}v = nxt()\nwhile v < 5 do break end\nprint(calls)\n")]
    [InlineData(Say + "local {|cursor|}v = say(\"first\")\nsay(\"second\")\nprint(v)\n")]
    [InlineData(Say + "local {|cursor|}v = say(\"first\")\nprint(say(\"second\"), v)\n")]
    [InlineData("local a = 1\nlocal {|cursor|}b = a + 1\ndo\n    local a = 10\n    print(a, b)\nend\n")]
    [InlineData("local a = 1\nlocal {|cursor|}b = a + 1\nlocal function f(a: number): number return a + b end\nprint(f(10))\n")]
    [InlineData("local mut n = 1\nlocal {|cursor|}v = n + 1\nn++\nprint(v)\n")]
    [InlineData("local mut n = 1\nlocal {|cursor|}v = n + 1\nn~~\nprint(v)\n")]
    [InlineData("enum Color Red Blue end\nlocal {|cursor|}c: Color = Red\nprint(c)\n")]
    [InlineData("local mut n = 1\nlocal function grow(): nil n = n + 1 end\nlocal {|cursor|}v = n\ngrow()\nprint(v)\n")]
    [InlineData("class P\n    x: number = 1\n    function m(): number\n        local {|cursor|}this = self\n        local f = function(self: number): number return self + this.x end\n        return f(5)\n    end\nend\nprint(new P():m())\n")]
    [InlineData("local function pick(v: \"a\"): string return \"literal\" end\nlocal function pick(v: string): string return \"text\" end\nlocal {|cursor|}k = \"a\"\nprint(pick(k))\n")]
    [InlineData("local a = 2 local {|cursor|}b = a + 1 print(b)\n")]
    [InlineData("local {|cursor|}b = 1 + 1 -- two\nprint(b)\n")]
    [InlineData("local {|cursor|}t = { x = 1 }\nt.x = 5\n")]
    [InlineData("local {|cursor|}s = \"a}b\"\nprint(`<{s}>`)\n")]
    [InlineData("local t = { x = 1 }\nlocal {|cursor|}v = t.x\nif t.x == 1 then t.x = 2 end\nprint(v)\n")]
    [InlineData("local a = 7\nlocal zero = 0\nlocal {|cursor|}v = a // zero\nprint(\"before\")\nprint(v)\n")]
    [InlineData("local {|cursor|}count = 1\nprint(#reflect.variables(), count)\n")]
    [InlineData("local {|cursor|}a = 1\ndo\n    a = 5\n    local a = 2\n    print(a)\nend\nprint(a)\n")]
    public async Task IsNotOfferedWhereItWouldChangeTheProgram(string source)
    {
        Assert.Null(await RefactoredProgram.ApplyAsync("Inline", source));
    }

    [Theory]
    [InlineData("local a = 2\nlocal {|cursor|}b = a + 1\nfor i = 1, 2 do\n    print(b * i, -b)\nend\nlocal f = function(): number return b end\nprint(f())\n",
        "local a = 2\nfor i = 1, 2 do\n    print((a + 1) * i, -(a + 1))\nend\nlocal f = function(): number return (a + 1) end\nprint(f())\n")]
    [InlineData(Counter + "local {|cursor|}v = nxt()\nprint(v, calls)\n", Counter + "print(nxt(), calls)\n")]
    [InlineData(Counter + "local {|cursor|}v = nxt()\nreturn v\n", Counter + "return nxt()\n")]
    [InlineData("local function two(): (number, number) return 1, 2 end\nlocal {|cursor|}v = two()\nprint(v)\n",
        "local function two(): (number, number) return 1, 2 end\nprint((two()))\n")]
    [InlineData("local function first(...: number): nil\n    local {|cursor|}v = ...\n    print(v)\nend\nfirst(1, 2)\n",
        "local function first(...: number): nil\n    print((...))\nend\nfirst(1, 2)\n")]
    [InlineData("local t = { x = 1 }\nlocal {|cursor|}v = t.x\nlocal other = 5\nprint(other, v)\n",
        "local t = { x = 1 }\nlocal other = 5\nprint(other, t.x)\n")]
    [InlineData("local {|cursor|}t = { x = 1 }\nprint(t.x)\n", "print(({ x = 1 }).x)\n")]
    [InlineData("local name = \"ada\"\nlocal {|cursor|}n = name\nprint(`hello {n}`)\n", "local name = \"ada\"\nprint(`hello {name}`)\n")]
    [InlineData("enum Color Red Blue end\nlocal {|cursor|}c = Color.Blue\nprint(c, c == Color.Blue)\n",
        "enum Color Red Blue end\nprint(Color.Blue, Color.Blue == Color.Blue)\n")]
    [InlineData("async function f(): number return 1 end\nasync function g(): nil\n    local {|cursor|}x = await f()\n    print(x)\nend\ng()\n", "async function f(): number return 1 end\nasync function g(): nil\n    print((await f()))\nend\ng()\n")]
    [InlineData("local {|cursor|}five = 5\r\nprint(five, `{five}`)\r\n", "print(5, `{5}`)\r\n")]
    public async Task KeepsWhatTheProgramDoes(string source, string expected)
    {
        Assert.Equal(expected, await RefactoredProgram.ApplyAsync("Inline", source));
    }
}
