using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class ControlFlowMessageTests
{
    private static Diagnostic Error(string main, Action<Config>? configure = null) =>
        Assert.Single(ProjectBuild.Run(configure ?? (_ => { }), ("src/main.neb", main)).Errors);

    [Theory]
    [InlineData("break\n", "'break' is not inside of a loop")]
    [InlineData("continue\n", "'continue' is not inside of a loop")]
    [InlineData("while true do break 2 end\n", "'break 2' leaves more loops than there are around it, which is one")]
    [InlineData("while true do while true do break 3 end end\n", "'break 3' leaves more loops than there are around it, which are 2")]
    public void AJumpWithoutALoopSaysWhatIsMissing(string main, string message)
    {
        var error = Error(main);

        Assert.Equal(DiagnosticCode.ErrInvalidControlFlowDepth, error.Code);
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData(LuaVersion.Lua51, "goto done\n::done::\n", "5.1")]
    [InlineData(LuaVersion.Lua51, "while true do while true do break 2 end end\n", "5.1")]
    [InlineData(LuaVersion.Lua52, "print(1 & 2)\n", "5.2")]
    public void TheTargetIsNamedAsInTheConfiguration(LuaVersion target, string main, string name)
    {
        Assert.Contains($"'{name}'", Error(main, config => config.Target = target).Message);
    }

    [Theory]
    [InlineData("class Dog end\nclass Cat end\nlocal function f(x: Dog | Cat | string): nil\n    match x\n    case d: Dog then print(\"dog\")\n    end\nend\nf(\"\")\n", "'Dog | Cat | string'", "Cat, string.")]
    [InlineData("enum Color Red Green end\nlocal function f(x: Color?): nil\n    match x\n    case Color.Red then print(\"r\")\n    end\nend\nf(nil)\n", "'Color | nil'", "Color.Green, nil.")]
    [InlineData("local function f(x: \"a\" | \"b\"): nil\n    match x\n    case \"a\" then print(\"r\")\n    end\nend\nf(\"a\")\n", "'\"a\" | \"b\"'", "\"b\".")]
    [InlineData("local function f(x: boolean): nil\n    match x\n    case true then print(\"r\")\n    end\nend\nf(true)\n", "'boolean'", "false.")]
    [InlineData("local function f(x: any): string?\n    return match x case 1 then \"one\" end\nend\nprint(f(1))\n", "'any'", "every other value.")]
    public void AnIncompleteMatchNamesTheCasesAsTheyAreWritten(string main, string type, string missing)
    {
        var error = Error(main, config => config.Rules.ExhaustiveMatch = ExhaustiveMatchLevel.Relaxed);

        Assert.Equal(DiagnosticCode.ErrNonExhaustiveMatch, error.Code);
        Assert.Contains($"on type {type}: missing case(s) for {missing}", error.Message);
    }

    [Fact]
    public void AValueNobodyReceivesIsExplained()
    {
        var inConstructor = Error("class A\n    constructor()\n        return 5\n    end\nend\nprint(new A())\n");
        var inDefer = Error("local function f(): nil\n    defer do return 5 end\nend\nf()\n");

        Assert.Equal("a constructor cannot return a value", inConstructor.Message);
        Assert.Contains("'new' always gives the new object", inConstructor.Help);
        Assert.Equal("a deferred block cannot return a value", inDefer.Message);
        Assert.Contains("after its function has returned", inDefer.Help);
    }
}
