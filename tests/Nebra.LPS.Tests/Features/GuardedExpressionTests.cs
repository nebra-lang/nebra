using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>An expression does not leave the check that protects it, whatever its type says behind the check.</summary>
public sealed class GuardedExpressionTests
{
    private const string Ranks = "local ranks: { [string]: number } = {}\nlocal power = ranks[\"x\"]\n";

    [Theory]
    [InlineData(Ranks + "if power == nil or {|start|}power < 3{|end|} then print(\"none\") end\n")]
    [InlineData(Ranks + "print(power and {|start|}power + 1{|end|})\n")]
    [InlineData(Ranks + "if power == nil then print(\"none\") elseif {|start|}power < 3{|end|} then print(\"low\") end\n")]
    [InlineData(Ranks + "print(match power case nil then 0 case _ then {|start|}power + 1{|end|} end)\n")]
    [InlineData(Ranks + "local missing = power == nil\nif missing or {|start|}power < 3{|end|} then print(\"none\") end\n")]
    [InlineData(Ranks + "local function say(): number print(\"said\") return 1 end\nprint(say(), {|start|}power + 1{|end|})\n")]
    [InlineData("local ranks: { [string]: number } = {}\nlocal power: number? = ranks[\"x\"]\nprint(power and {|start|}power + 1{|end|})\n")]
    [InlineData("local names: { [string]: string } = {}\nlocal name = names[\"x\"]\nprint(name and {|start|}name .. \"!\"{|end|})\n")]
    [InlineData("local n: any = \"x\"\nprint(n is number and {|start|}n + 1 > 2{|end|})\n")]
    [InlineData("local n: any = \"x\"\nprint(type(n) == \"number\" and {|start|}n + 1{|end|} > 2)\n")]
    [InlineData("local function low(power: number): boolean\n    return power == nil or {|start|}power < 3{|end|}\nend\nlocal ranks: { [string]: number } = {}\nprint(low(ranks[\"x\"]))\n")]
    [InlineData("local list: number[] = {}\nlocal last = list[1]\nlocal count = #list\nprint(count > 0 and {|start|}last * 2 > 3{|end|})\n")]
    [InlineData("local text = \"\"\nlocal code = text:byte(1)\nprint(text ~= \"\" and {|start|}code + 1 > 3{|end|})\n")]
    [InlineData("local list: number[] = {}\nlocal mut last = 1\nlast = list[1]\nlocal kept = last\nprint(#list > 0 and {|start|}kept * 2 > 3{|end|})\n")]
    [InlineData("class Box\n    size: number\nend\nlocal size = new Box().size\nlocal known = size ~= nil\nprint(known and {|start|}size * 2{|end|})\n")]
    [InlineData("local key: string? = nil\nlocal function say(): number print(\"said\") return 1 end\nprint(say(), {|start|}{ [key!] = 1 }{|end|})\n")]
    public async Task IsNotExtracted(string source)
    {
        Assert.Null(await RefactoredProgram.ApplyAsync("Extract to a local variable", source));
    }

    [Theory]
    [InlineData("local function f(a: number, ready: boolean): nil\n    if ready and {|start|}a * 2{|end|} > 3 then print(1) end\nend\nf(1, true)\nf(2, true)\n",
        "local function f(a: number, ready: boolean): nil\n    local value = a * 2\n    if ready and value > 3 then print(1) end\nend\nf(1, true)\nf(2, true)\n")]
    [InlineData("for i = 1, 3 do\n    if i > 2 and {|start|}i * 2{|end|} > 3 then print(i) end\nend\n",
        "for i = 1, 3 do\n    local value = i * 2\n    if i > 2 and value > 3 then print(i) end\nend\n")]
    [InlineData("local function f(a: number?): nil\n    guard a ~= nil\n    if a > 3 and {|start|}a * 2{|end|} > 9 then print(a) end\nend\nf(nil)\nf(5)\n",
        "local function f(a: number?): nil\n    guard a ~= nil\n    local value = a * 2\n    if a > 3 and value > 9 then print(a) end\nend\nf(nil)\nf(5)\n")]
    [InlineData("for _, size in ipairs({ 1, 5 }) do\n    if size > 1 and {|start|}size * 2{|end|} > 3 then print(size) end\nend\n",
        "for _, size in ipairs({ 1, 5 }) do\n    local value = size * 2\n    if size > 1 and value > 3 then print(size) end\nend\n")]
    [InlineData("local function area(width: number, height: number = 2): number\n    local padded = width + 1\n    return width > 1 and {|start|}padded * height{|end|} or 0\nend\nprint(area(1), area(2, 3))\n",
        "local function area(width: number, height: number = 2): number\n    local padded = width + 1\n    local value = padded * height\n    return width > 1 and value or 0\nend\nprint(area(1), area(2, 3))\n")]
    [InlineData(Ranks + "local rank = power ?? 0\nprint(rank > 1 and {|start|}rank * 2{|end|})\n", Ranks + "local rank = power ?? 0\nlocal value = rank * 2\nprint(rank > 1 and value)\n")]
    public async Task IsExtractedWhereNothingProtectsIt(string source, string expected)
    {
        Assert.Equal(expected, await RefactoredProgram.ApplyAsync("Extract to a local variable", source));
    }

    [Theory]
    [InlineData(Ranks + "local {|cursor|}next = power + 1\nprint(\"start\")\nprint(next)\n")]
    [InlineData(Ranks + "local {|cursor|}low = power < 3\nif ranks[\"x\"] ~= nil then print(low) end\n")]
    public async Task IsNotInlinedPastWhatItWouldHaveStopped(string source)
    {
        Assert.Null(await RefactoredProgram.ApplyAsync("Inline", source));
    }

    [Fact]
    public async Task IsInlinedTogetherWithItsCheck()
    {
        const string source = Ranks + "local {|cursor|}next = power and power + 1\nprint(next)\n";

        Assert.Equal(Ranks + "print((power and power + 1))\n", await RefactoredProgram.ApplyAsync("Inline", source));
    }
}
