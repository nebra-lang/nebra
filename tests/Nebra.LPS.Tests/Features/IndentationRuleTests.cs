using System.Text.RegularExpressions;
using Nebra.LPS.Tests.Harness;
using Newtonsoft.Json.Linq;

namespace Nebra.LPS.Tests.Features;

/// <summary>The indentation rules of the VS Code extension, which the editor tries on every single line.</summary>
public sealed class IndentationRuleTests
{
    private static readonly JObject Configuration = JObject.Parse(ExtensionFiles.Read("language-configuration.json"));

    [Theory]
    [InlineData("if a then")]
    [InlineData("if a then -- until the end")]
    [InlineData("if a and")]
    [InlineData("elseif b then")]
    [InlineData("else")]
    [InlineData("for i = 1, 3 do")]
    [InlineData("while x ~= \"end\" do")]
    [InlineData("repeat")]
    [InlineData("do")]
    [InlineData("function f(): nil")]
    [InlineData("function A.match(x: number)")]
    [InlineData("async function f()")]
    [InlineData("local f = function(): nil")]
    [InlineData("foo(function(): nil")]
    [InlineData("end, function(): nil")]
    [InlineData("export function f()")]
    [InlineData("local function f()")]
    [InlineData("if x then foo(function() end)")]
    [InlineData("class A")]
    [InlineData("export class A extends B")]
    [InlineData("abstract class A")]
    [InlineData("@Entity(\"a\") sealed class A")]
    [InlineData("interface I")]
    [InlineData("export contract C")]
    [InlineData("enum Color")]
    [InlineData("extend string")]
    [InlineData("declare module \"math\"")]
    [InlineData("declare class A")]
    [InlineData("constructor(x: number)")]
    [InlineData("local constructor()")]
    [InlineData("override function m()")]
    [InlineData("static function s()")]
    [InlineData("get name(): string")]
    [InlineData("override set name(value: string)")]
    [InlineData("operator +(other: A): A")]
    [InlineData("operator []=(key: string, value: number)")]
    [InlineData("operator ()(x: number)")]
    [InlineData("try")]
    [InlineData("catch (e)")]
    [InlineData("finally")]
    [InlineData("defer do")]
    [InlineData("match x")]
    [InlineData("return match x")]
    [InlineData("case 1 then")]
    [InlineData("case n: number when n > 1 then")]
    [InlineData("local t = {")]
    [InlineData("foo(")]
    [InlineData("foo({ -- options")]
    [InlineData(") then")]
    [InlineData("): number")]
    public void ALineThatLeavesABlockOpenIndentsTheNext(string line)
    {
        Assert.True(Matches("increaseIndentPattern", line));
        Assert.True(Matches("increaseIndentPattern", "    " + line));
    }

    [Theory]
    [InlineData("if a then return end")]
    [InlineData("if a then foo(function() end) end")]
    [InlineData("for i = 1, 3 do print(i) end")]
    [InlineData("repeat x++ until x > 3")]
    [InlineData("function f(): nil end")]
    [InlineData("function match(x: number) return x end")]
    [InlineData("foo(function() return ... end)")]
    [InlineData("local y = match x case 1 then 2 case _ then 3 end")]
    [InlineData("class A end")]
    [InlineData("enum Color Red Blue end")]
    [InlineData("else return 1 end")]
    [InlineData("try a() catch (e) b() end")]
    [InlineData("case 1 then print(1)")]
    [InlineData("declare function f(x: number): string")]
    [InlineData("@side(client) declare function show(message: string): nil")]
    [InlineData("abstract function area(): number")]
    [InlineData("protected abstract async function load(): nil")]
    [InlineData("error(\"nothing to do\")")]
    [InlineData("print(`if`, 'function')")]
    [InlineData("x = 1 -- do it")]
    [InlineData("-- function f()")]
    [InlineData("-- see foo(")]
    [InlineData("local a = string.match(s, \"a\")")]
    [InlineData("s:match(\"a\")")]
    [InlineData("match = 5,")]
    [InlineData("catch = 5,")]
    [InlineData("guard x")]
    [InlineData("guard x else nil")]
    [InlineData("local t = { 1, 2 }")]
    [InlineData("class: string")]
    [InlineData("local doing = iffy")]
    [InlineData("end")]
    [InlineData("end)")]
    [InlineData("})")]
    [InlineData("until x")]
    [InlineData("):foo()")]
    public void ALineThatLeavesNothingOpenDoesNot(string line)
    {
        Assert.False(Matches("increaseIndentPattern", line));
        Assert.False(Matches("increaseIndentPattern", "    " + line));
    }

    [Theory]
    [InlineData("end")]
    [InlineData("end)")]
    [InlineData("end,")]
    [InlineData("end, function()")]
    [InlineData("else")]
    [InlineData("elseif x then")]
    [InlineData("until x")]
    [InlineData("catch (e)")]
    [InlineData("catch")]
    [InlineData("finally")]
    [InlineData("}")]
    [InlineData("})")]
    [InlineData(")")]
    [InlineData("): number")]
    [InlineData("]")]
    public void ALineThatClosesABlockIsTakenBack(string line)
    {
        Assert.True(Matches("decreaseIndentPattern", "    " + line));
    }

    [Theory]
    [InlineData("ending = 5")]
    [InlineData("catch = 5,")]
    [InlineData("print(1) end")]
    [InlineData("{ 1, 2 }")]
    [InlineData("case 1 then")]
    public void AnyOtherLineStaysWhereItIs(string line)
    {
        Assert.False(Matches("decreaseIndentPattern", "    " + line));
    }

    [Theory]
    [InlineData("guard x else", true)]
    [InlineData("guard x else -- nothing there", true)]
    [InlineData("guard x else nil", false)]
    [InlineData("guard x", false)]
    [InlineData("if a then b() else", false)]
    public void OnlyTheValueOfAGuardIsIndentedOnItsOwn(string line, bool expected)
    {
        Assert.Equal(expected, Matches("indentNextLinePattern", line));
    }

    [Fact]
    public void EveryKindOfQuoteIsClosedAndSurrounds()
    {
        string[] quotes = ["\"", "'", "`"];
        Assert.Subset(Configuration["autoClosingPairs"]!.Select(pair => (string)pair["open"]!).ToHashSet(), quotes.ToHashSet());
        Assert.Subset(Configuration["surroundingPairs"]!.Select(pair => (string)pair[0]!).ToHashSet(), quotes.ToHashSet());
    }

    private static bool Matches(string rule, string line)
    {
        return Regex.IsMatch(line, (string)Configuration["indentationRules"]![rule]!, RegexOptions.None, TimeSpan.FromSeconds(1));
    }
}
