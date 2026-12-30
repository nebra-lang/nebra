using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.LPS.Tests.Programs;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>A variable called <c>_ENV</c> is the table Lua looks globals up in, except in Lua 5.1 and LuaJIT.</summary>
public sealed class EnvironmentVariableTests
{
    [Theory]
    [InlineData("5.1")]
    [InlineData("5.2")]
    [InlineData("5.3")]
    [InlineData("5.4")]
    [InlineData("jit")]
    public void ItStaysAVariableInAFileWithHundredsOfOthers(string target)
    {
        var main = "local out, isVariable = print, _VERSION ~= \"Lua 5.1\"\n"
            + string.Concat(Enumerable.Range(0, 230).Select(i => $"local a{i}, b{i} = {i}, tostring({i})\n"))
            + "local _ENV = {}\nout((os == nil) == isVariable, `{true}`, a229, b229)    --> true	true	229	229\n";

        Assert.Empty(LuaProgram.Of(("main.neb", main)).Check(target));
    }

    [Theory]
    [InlineData(LuaVersion.Lua54, "Lua looks it up in the '_ENV' of line 1; write '_ENV.count'")]
    [InlineData(LuaVersion.Lua51, "declare 'count', import it from another module, or check for a typo")]
    public void TheHelpForAnUndeclaredNameTellsWhereItIs(LuaVersion target, string help)
    {
        var error = Assert.Single(ProjectBuild.Run(config => config.Target = target, ("src/main.neb", "local _ENV: any = {}\nprint(count)\n")).Errors);

        Assert.Equal((DiagnosticCode.ErrUndeclaredSymbol, help), (error.Code, error.Help));
    }

    [Fact]
    public void AVariableThatNothingUsesByNameIsKept()
    {
        const string source = "local function run(): nil\n    local _ENV: any = {}\n    local other = 5\n    print(os)\nend\nrun()\n";
        var current = ProjectBuild.Run(config => config.Target = LuaVersion.Lua54, ("src/main.neb", source)).Lua("src/main.neb");
        var old = ProjectBuild.Run(config => config.Target = LuaVersion.Lua51, ("src/main.neb", source)).Lua("src/main.neb");

        Assert.Contains("local _ENV = {}\n\tprint(os)", current);
        Assert.DoesNotContain("other", current);
        Assert.DoesNotContain("_ENV", old);
    }
}
