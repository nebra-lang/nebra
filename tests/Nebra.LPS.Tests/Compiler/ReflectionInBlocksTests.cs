using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Which classes, interfaces and enums of blocks and functions the generated code records for reflection.</summary>
public sealed class ReflectionInBlocksTests
{
    private const string Types = "local function make()\n    class Inner end\n    interface Shape end\n    enum Level Low end\n    return new Inner()\nend\nprint(make())\n";

    [Fact]
    public void NothingIsRecordedInAProgramThatNeverAsks()
    {
        Assert.DoesNotContain("Inner.__nebra", ProjectBuild.Run(null, ("src/main.neb", Types)).Lua("src/main.neb"));
    }

    [Fact]
    public void AnyFileOfTheProgramCanAsk()
    {
        var lua = ProjectBuild.Run(null, ("src/main.neb", Types), ("src/other.neb", "print(#reflect.all())\n")).Lua("src/main.neb");

        Assert.Contains("[\"main::Inner@2:11\"] = ", lua);
        Assert.Contains("Inner.__nebra = \"main::Inner@2:11\"", lua);
        Assert.Contains("[\"main::Shape@3:15\"] = ", lua);
        Assert.Contains("[\"main::Level@4:10\"] = ", lua);
    }

    [Theory]
    [InlineData(ReflectionMode.None, "", false)]
    [InlineData(ReflectionMode.None, "@reflectable ", false)]
    [InlineData(ReflectionMode.All, "", false)]
    [InlineData(ReflectionMode.All, "@reflectable ", true)]
    [InlineData(ReflectionMode.Annotated, "", false)]
    [InlineData(ReflectionMode.Annotated, "@reflectable ", true)]
    public void TheModeDecides(ReflectionMode mode, string mark, bool isRecorded)
    {
        var lua = ProjectBuild.Run(config => config.Reflection.Mode = mode, ("src/main.neb", $"do\n    {mark}class Inner end\n    print(new Inner())\nend\n")).Lua("src/main.neb");

        Assert.Equal(isRecorded, lua.Contains("__nebra_reflect"));
        Assert.Equal(isRecorded, lua.Contains("Inner.__nebra"));
    }

    [Theory]
    [InlineData("main::Inner@2:11", new DiagnosticCode[0])]
    [InlineData("main::Inner", new[] { DiagnosticCode.WarnUnknownReflectionId })]
    public void TheIdHasThePlaceOfTheType(string id, DiagnosticCode[] expected)
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", $"{Types}print(reflect.get(\"{id}\"))\n"));

        Assert.Equal(expected, build.Compiler.Diagnostics.Diagnostics.Select(diagnostic => diagnostic.Code));
    }
}
