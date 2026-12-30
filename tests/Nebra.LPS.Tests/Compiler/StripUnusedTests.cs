namespace Nebra.LPS.Tests.Compiler;

public sealed class StripUnusedTests
{
    private static string Lua(string main, bool strips = true, params (string Name, string Source)[] others)
    {
        var build = ProjectBuild.Run(config =>
        {
            config.Code.StripUnused = strips;
            config.Reflection.Mode = Nebra.Configuration.ReflectionMode.None;
        }, others.Append(("src/main.neb", main)).ToArray());
        Assert.Empty(build.Errors);
        return build.Lua("src/main.neb").Trim();
    }

    private static readonly (string, string) Library = ("src/lib.neb", "export function first(): number\n    return 1\nend\n\nexport function second(): number\n    return 2\nend\n");

    [Fact]
    public void AFunctionNothingCallsIsLeftOut()
    {
        const string source = "local function never(): number\n    return never()\nend\n\nlocal function helper(): number\n    return 1\nend\n\nlocal function caller(): number\n    return helper()\nend\n\nprint(\"main\")\n";

        Assert.Equal("print(\"main\")", Lua(source));
        Assert.Contains("local function never()", Lua(source, strips: false));
    }

    [Fact]
    public void AFunctionIsKeptWhereverItIsUsed()
    {
        var lua = Lua("local function early(): number\n    return late()\nend\n\nlocal function late(): number\n    return 1\nend\n\nlocal function given(): number\n    return 2\nend\n\nlocal api = {}\nfunction api.run(value: number = given()): number\n    return early() + value\nend\n\nprint(api.run())\n");

        Assert.Contains("function early()", lua);
        Assert.Contains("function late()", lua);
        Assert.Contains("function given()", lua);
        Assert.Contains("local api = {}", lua);
    }

    [Fact]
    public void AVariableIsLeftOutUnlessItsValueDoesSomething()
    {
        var lua = Lua("local number = 5\nlocal list = { 1, 2, { name = \"x\" } }\nlocal called = tostring(1)\nlocal a, b = 1, 2\nprint(a)\ndo\n    local inner = function() end\nend\n");

        Assert.Equal("local called = tostring(1)\nlocal a, b = 1, 2\nprint(a)\ndo\nend", lua);
    }

    [Fact]
    public void AClosedVariableIsKept()
    {
        Assert.Contains("local lock <close> = nil", Lua("local lock <close> = nil\nprint(1)\n"));
    }

    [Fact]
    public void OnlyTheImportedNamesInUseAreBound()
    {
        Assert.Equal("local first = require(\"lib\").first\nprint(first())", Lua("import { first, second } from \"lib\"\nprint(first())\n", true, Library));
        Assert.Equal("local _mod0 = require(\"lib\")\nlocal first = _mod0.first\nlocal second = _mod0.second\nprint(first())", Lua("import { first, second } from \"lib\"\nprint(first())\n", false, Library));
    }

    [Fact]
    public void AModuleIsLoadedWithoutAnyOfItsNames()
    {
        Assert.Equal("require(\"lib\")\nprint(1)", Lua("import { first } from \"lib\"\nprint(1)\n", true, Library));
        Assert.Equal("require(\"lib\")\nprint(1)", Lua("import * as lib from \"lib\"\nprint(1)\n", true, Library));
    }

    [Fact]
    public void WhatReflectionFindsIsKept()
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", "local function found(): number\n    return 1\nend\n\nprint(#reflect.functions())\n"));

        Assert.Contains("local function found()", build.Lua("src/main.neb"));
    }

    private const string Unused = "local function found(): number\n    return 1\nend\nlocal limit = 5\n";

    /// <summary>With the settings a new project has, which record everything for reflection.</summary>
    [Theory]
    [InlineData("print(1)", false)]
    [InlineData("local reflected = \"reflection\"\nprint(reflected)", false)]
    [InlineData("local reflect = { functions = 1 }\nprint(reflect.functions)", false)]
    [InlineData("print(#reflect.functions())", true)]
    [InlineData("print(#_G.reflect.functions())", true)]
    [InlineData("print(_G[\"reflect\"])", true)]
    public void OnlyCodeUsingReflectionKeepsWhatNothingElseUses(string use, bool isKept)
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", Unused + use + "\n"));
        Assert.Empty(build.Errors);
        var lua = build.Lua("src/main.neb");

        Assert.Equal(isKept, lua.Contains("function found()"));
        Assert.Equal(isKept, lua.Contains("limit = 5"));
    }

    [Theory]
    [InlineData("src/other.neb")]
    [InlineData("nebra_modules/other/init.neb")]
    public void ReflectionInAnotherFileOfTheBuildKeepsThemAsWell(string file)
    {
        string Main(string other) => ProjectBuild.Run(null, (file, other), (file.Replace(".neb", ".lua"), ""), ("src/main.neb", "import \"other\"\n" + Unused)).Lua("src/main.neb");

        Assert.Contains("function found()", Main("print(#reflect.functions())\n"));
        Assert.DoesNotContain("function found()", Main("print(1)\n"));
    }

    [Fact]
    public void ReflectionLimitedToAnnotatedDeclarationsKeepsOnlyThose()
    {
        var lua = ProjectBuild.Run(config => config.Reflection.Mode = Nebra.Configuration.ReflectionMode.Annotated,
            ("src/main.neb", "@reflectable\nlocal function found(): number\n    return 1\nend\nlocal function other(): number\n    return 1\nend\nprint(#reflect.functions())\n")).Lua("src/main.neb");

        Assert.Contains("function found()", lua);
        Assert.DoesNotContain("function other()", lua);
    }
}
