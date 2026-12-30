using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>"Extract to a local variable" and "Extract to a local function" keep what a program does, or are not offered.</summary>
public sealed class ExtractBehaviourTests
{
    private const string Counter = "local mut calls = 0\nlocal function nxt(): number\n    calls = calls + 1\n    return calls\nend\n";

    [Theory]
    [InlineData("local t: { x: { y: number } }? = nil\nprint(t ~= nil and {|start|}t.x.y{|end|})\n")]
    [InlineData("local t: { x: number }? = nil\nif t ~= nil and {|start|}t.x > 1{|end|} then print(1) end\nprint(2)\n")]
    [InlineData(Counter + "print(nxt(), {|start|}nxt() * 10{|end|})\n")]
    [InlineData(Counter + "print(calls, {|start|}nxt() * 10{|end|})\n")]
    [InlineData(Counter + "print(calls == 5 or {|start|}nxt() * 10{|end|})\nprint(calls)\n")]
    [InlineData(Counter + "while {|start|}nxt() * 10{|end|} < 50 do end\nprint(calls)\n")]
    [InlineData(Counter + "if calls > 5 then print(1) elseif {|start|}nxt() * 10{|end|} > 50 then print(2) end\nprint(calls)\n")]
    [InlineData(Counter + "local f = function(a: number = {|start|}nxt() * 10{|end|}): number return a end\nprint(calls, f())\n")]
    [InlineData("enum Color Red Blue end\nlocal t: { c: Color } = {|start|}{ c = Red }{|end|}\nprint(t.c)\n")]
    [InlineData("{|start|}print(1){|end|}\n")]
    [InlineData("local function two(): (number, number) return 1, 2 end\nprint({|start|}two(){|end|})\n")]
    [InlineData("local t = { n = 1 }\nlocal function set(): number t.n = 5 return 1 end\nprint(set(), {|start|}t.n + 1{|end|})\n")]
    [InlineData("local mut n = 1\nprint(n++, {|start|}n + 1{|end|})\n")]
    [InlineData("for i = 1, 3 do local f = function(): number return i end print({|start|}f() + 1{|end|}) end\n")]
    [InlineData("local t: number[] = { 1, 2 }\nlocal r = match t[1] case v: number then {|start|}v * 2{|end|} end\nprint(r)\n")]
    [InlineData("local t = { x = 1 }\n{|start|}t.x{|end|} = 5\nprint(t.x)\n")]
    [InlineData("local function pick(v: \"a\"): string return \"literal\" end\nlocal function pick(v: string): string return \"text\" end\nprint(pick({|start|}\"a\"{|end|}))\n")]
    [InlineData("local a, zero = 7, 0\nlocal function say(): number print(\"said\") return 1 end\nprint(say(), {|start|}a // zero{|end|})\n")]
    [InlineData("local function f(s: string): string return s end\nprint(f{|start|}\"x\"{|end|})\n")]
    [InlineData("local a = 1\ngoto done\nprint({|start|}a + 1{|end|})\n::done::\nprint(a)\n")]
    [InlineData("local function f(...): any\n    return {|start|}match select(\"#\", ...) case 0 then \"zero\" case _ then select(2, ...) end{|end|}\nend\nprint(f(), f(1, 2, 3))\n")]
    [InlineData("async function f(): number return 1 end\nasync function g(): nil print(await {|start|}f(){|end|}) end\ng()\n")]
    [InlineData("class A\n    async function m(): number return 1 end\nend\nasync function g(): nil print(await {|start|}new A():m(){|end|}) end\ng()\n")]
    [InlineData("class C end\nprint({|start|}reflect.Of{|end|}(C).name)\n")]
    [InlineData("print({|start|}#reflect.all() + 1{|end|})\n")]
    [InlineData("local function f(x: number): string return \"n\" end\nlocal function f(x: string, y: number = {|start|}1 + 2{|end|}): string return \"s\" .. y end\nlocal g: any = f\nprint(g(1), g(\"a\"))\n")]
    public async Task AVariableIsNotOfferedWhereItWouldChangeTheProgram(string source)
    {
        Assert.Null(await RefactoredProgram.ApplyAsync("Extract to a local variable", source));
    }

    [Theory]
    [InlineData("local a = 1\nif a > 5 or {|start|}a + 1{|end|} > 1 then print(a) end\n", "local a = 1\nlocal value = a + 1\nif a > 5 or value > 1 then print(a) end\n")]
    [InlineData(Counter + "print({|start|}nxt() * 10{|end|}, nxt())\n", Counter + "local value = nxt() * 10\nprint(value, nxt())\n")]
    [InlineData(Counter + "local text = `{{|start|}nxt() + 1{|end|}} done`\nprint(text)\n", Counter + "local value = nxt() + 1\nlocal text = `{value} done`\nprint(text)\n")]
    [InlineData("class P\n    x: number = 1\n    function area(k: number): number return self.x * k end\nend\nlocal p = new P()\nprint(p:area({|start|}p:area(2) + 1{|end|}))\n",
        "class P\n    x: number = 1\n    function area(k: number): number return self.x * k end\nend\nlocal p = new P()\nlocal value = p:area(2) + 1\nprint(p:area(value))\n")]
    [InlineData("--- The sum.\nlocal sum = {|start|}(1 + 2){|end|} * 3\r\nprint(sum)\n", "local value = (1 + 2)\n--- The sum.\nlocal sum = value * 3\r\nprint(sum)\n")]
    [InlineData("local function f(a: number): number\n\treturn {|start|}a * 2{|end|} + 1\nend\nprint(f(2))\n", "local function f(a: number): number\n\tlocal value = a * 2\n\treturn value + 1\nend\nprint(f(2))\n")]
    [InlineData("local t = { f = function(n: number): nil print(n) end }\n{|start|}t.f{|end|}(1)\n", "local t = { f = function(n: number): nil print(n) end }\nlocal value = t.f\nvalue(1)\n")]
    [InlineData("-- the value\r\nprint({|start|}1 + 1{|end|})", "-- the value\r\nlocal value = 1 + 1\r\nprint(value)")]
    public async Task AVariableKeepsWhatTheProgramDoes(string source, string expected)
    {
        Assert.Equal(expected, await RefactoredProgram.ApplyAsync("Extract to a local variable", source));
    }

    [Theory]
    [InlineData("local a = 1 {|start|}print(a){|end|}\n")]
    [InlineData("local function f(): nil\n    local mut b = 1\n    {|start|}b++{|end|}\n    print(b)\nend\nf()\n")]
    [InlineData("local function f(): nil\n    {|start|}defer print(\"deferred\")\n    print(1){|end|}\n    print(2)\nend\nf()\n")]
    [InlineData("local function g<T>(v: T): T\n    {|start|}local w: T = v\n    print(w){|end|}\n    return v\nend\nprint(g(1))\n")]
    [InlineData("for i = 1, 3 do\n    {|start|}if i == 2 then break end{|end|}\n    print(i)\nend\n")]
    [InlineData("for i = 1, 3 do\n    {|start|}if i == 2 then continue end{|end|}\n    print(i)\nend\n")]
    [InlineData("local function f(...: number): nil\n    {|start|}print(...){|end|}\nend\nf(1)\n")]
    [InlineData("class P\n    x: number = 1\n    function m(): nil\n        {|start|}print(self.x){|end|}\n    end\nend\nnew P():m()\n")]
    [InlineData("local function f(x: number?): nil\n    {|start|}guard x ~= nil\n    print(x){|end|}\n    print(1)\nend\nf(nil)\nf(1)\n")]
    [InlineData("local function f(): nil\n    local mut n = 1\n    local grow = function(): nil n = n + 1 end\n    {|start|}grow()\n    print(n){|end|}\nend\nf()\n")]
    [InlineData("local function f(): () -> number\n    local mut n = 1\n    {|start|}local get = function(): number return n end\n    print(get()){|end|}\n    n = 2\n    return get\nend\nprint(f()())\n")]
    [InlineData("local function f(): nil\n    {|start|}local mut n = 1\n    local grow = function(): nil n = n + 1 end{|end|}\n    n = 5\n    print(n)\nend\nf()\n")]
    [InlineData("local function f(): nil\n    {|start|}error(\"here\", 2){|end|}\nend\nf()\n")]
    [InlineData("local function f(): nil\n    {|start|}local a, b = 1, 2{|end|}\n    print(a, b)\nend\nf()\n")]
    [InlineData("{|start|}print(#reflect.functions()){|end|}\n")]
    [InlineData("local function f(x: number): string return \"n\" end\n{|start|}local function f(x: string): string return \"s\" end{|end|}\nlocal g: any = f\nprint(g(1), g(\"a\"))\n")]
    [InlineData("local function f(x: number): string return \"n\" end\n{|start|}local function f(x: string): string return \"s\" end\nlocal g: any = f\nprint(g(1), g(\"a\")){|end|}\n")]
    public async Task AFunctionIsNotOfferedWhereItWouldChangeTheProgram(string source)
    {
        Assert.Null(await RefactoredProgram.ApplyAsync("Extract to a local function", source));
    }

    [Theory]
    [InlineData("local function f(): nil\n    try\n        error(\"x\")\n    catch (e)\n        {|start|}print(e ~= nil){|end|}\n    end\nend\nf()\n",
        "local function extracted(e: any)\n    print(e ~= nil)\nend\n\nlocal function f(): nil\n    try\n        error(\"x\")\n    catch (e)\n        extracted(e)\n    end\nend\nf()\n")]
    [InlineData("local function f(x: number?): nil\n    if x ~= nil then\n        {|start|}local y = x + 1\n        print(y){|end|}\n    end\nend\nf(1)\n",
        "local function extracted(x: number)\n    local y = x + 1\n    print(y)\nend\n\nlocal function f(x: number?): nil\n    if x ~= nil then\n        extracted(x)\n    end\nend\nf(1)\n")]
    [InlineData("for i = 1, 3 do\n\t{|start|}-- count\n\tlocal text = [[\n  as it is]]\n\tfor k = 1, 2 do if k == i then break end end\n\tprint(i, text) -- done{|end|}\nend\n",
        "local function extracted(i: number)\n\t-- count\n\tlocal text = [[\n  as it is]]\n\tfor k = 1, 2 do if k == i then break end end\n\tprint(i, text) -- done\nend\n\nfor i = 1, 3 do\n\textracted(i)\nend\n")]
    [InlineData("--- Runs.\nlocal function f(a: number[]): nil\r\n    {|start|}local n = #a{|end|}\r\n    print(n)\r\nend\r\nf({ 1 })\r\n", null)]
    [InlineData("local function f(): nil\n    {|start|}local n <const> = 1{|end|}\n    print(n)\nend\nf()\n",
        "local function extracted(): number\n    local n <const> = 1\n    return n\nend\n\nlocal function f(): nil\n    local n <const> = extracted()\n    print(n)\nend\nf()\n")]
    [InlineData("local greeting = \"hi\"\r\n{|start|}print(greeting){|end|}", "local greeting = \"hi\"\r\nlocal function extracted()\r\n    print(greeting)\r\nend\r\n\r\nextracted()")]
    [InlineData("{|start|}local function f(x: number): string return \"n\" end\nlocal function f(x: string): string return \"s\" end\nlocal g: any = f\nprint(g(1), g(\"a\")){|end|}\n", null)]
    [InlineData("local function f(x: number): string return \"n\" end\nlocal function f(x: string): string\n    {|start|}print(x){|end|}\n    return \"s\"\nend\nlocal g: any = f\nprint(g(1), g(\"a\"))\n", null)]
    [InlineData("local function f(x: number): string return \"n\" end\n{|start|}print(1){|end|}\nlocal function f(x: string): string return \"s\" end\nlocal g: any = f\nprint(g(1), g(\"a\"))\n", null)]
    [InlineData("{|start|}local f = function(): number return 1 end{|end|}\ndo\n    local f = function(): number return f() + 1 end\n    print(f())\nend\n", null)]
    public async Task AFunctionKeepsWhatTheProgramDoes(string source, string? expected)
    {
        var changed = await RefactoredProgram.ApplyAsync("Extract to a local function", source);

        Assert.NotNull(changed);
        if (expected != null) Assert.Equal(expected, changed);
    }
}
