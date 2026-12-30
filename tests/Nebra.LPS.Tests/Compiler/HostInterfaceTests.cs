using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary><c>@overrideIs</c> on an interface, whose implementing objects only the host knows.</summary>
public sealed class HostInterfaceTests
{
    private const string Host = """
        @overrideIs("$value:IsA($class)")
        declare interface Pawn
            name: string
        end

        declare interface Character extends Pawn
            health: number
        end

        @overrideIs("$value:Holds('$class')")
        declare interface Slot<T>
            item: T
        end

        declare function find(): any


        """;

    private static string Lua(string source)
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", Host + source));
        Assert.True(build.Errors.Count == 0, string.Join("\n", build.Errors.Select(error => error.Message)));
        return build.Lua("src/main.neb");
    }

    [Theory]
    [InlineData("local x = find()\nif x is Pawn then\n    print(x.name)\nend\n")]
    [InlineData("local x = find()\nif x instanceof Pawn then\n    print(x)\nend\n")]
    [InlineData("local x = find()\nmatch x\n    case pawn: Pawn then\n        print(pawn.name)\n    case _ then\n        print(\"none\")\nend\n")]
    [InlineData("local x: Pawn | string = find()\nif x is Pawn then\n    print(x.name)\nend\n")]
    public void EveryTestUsesTheTemplate(string source)
    {
        var lua = Lua(source);

        Assert.Contains("x:IsA(Pawn)", lua);
        Assert.DoesNotContain("__nebra_implements", lua);
    }

    [Fact]
    public void TheValueIsEvaluatedOnce() => Assert.Single(System.Text.RegularExpressions.Regex.Matches(Lua("print(find() is Pawn)\n"), @"find\(\)"));

    [Fact]
    public void AGenericInterfaceKeepsItsTemplate() => Assert.Contains("x:Holds('Slot')", Lua("local x = find()\nprint(x is Slot<number>)\n"));

    [Fact]
    public void AnExtendingInterfaceHasATestOfItsOwn()
    {
        var lua = Lua("local x = find()\nprint(x is Character)\n");

        Assert.Contains("__nebra_implements(x, \"Character\")", lua);
        Assert.DoesNotContain("IsA", lua);
    }

    [Fact]
    public void AFieldOfAContractIsTestedWithTheTemplate() =>
        Assert.Contains(":IsA(Pawn)", Lua("contract Spawn\n    pawn: Pawn\nend\n\nlocal x = find()\nprint(x is Spawn)\n"));

    [Fact]
    public void AContractKeepsItsOwnTest()
    {
        var error = Assert.Single(ProjectBuild.Run(null, ("src/main.neb", "@overrideIs(\"$value:IsA($class)\")\ncontract Spawn\n    id: number\nend\n\nlocal x: any = 1\nprint(x is Spawn)\n")).Errors);

        Assert.Equal(DiagnosticCode.ErrAnnotationTargetMismatch, error.Code);
        Assert.Equal("Annotation '@overrideIs' cannot be applied to contracts", error.Message);
    }
}
