using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>An <c>override</c> has to fit the member it replaces, or code holding the base class breaks.</summary>
public sealed class OverrideSignatureTests
{
    private static List<DiagnosticCode> Errors(string baseMembers, string overridingMembers) =>
        ProjectBuild.Run(null, ("src/main.neb",
                $"class Animal\n{baseMembers}\nend\n\nclass Dog extends Animal\n{overridingMembers}\nend\n\nprint(new Dog())\n"))
            .Errors.Select(error => error.Code).ToList();

    [Theory]
    [InlineData("function name(): string return \"\" end", "override function name(): string return \"\" end")]
    [InlineData("function name(): string return \"\" end", "override function name() return \"\" end")]
    [InlineData("function age(): number? return nil end", "override function age(): number return 1 end")]
    [InlineData("function parent(): Animal return self end", "override function parent(): Dog return self end")]
    [InlineData("function run() end", "override function run(): number return 1 end")]
    [InlineData("function map<T>(value: T): T return value end", "override function map<U>(value: U): U return value end")]
    [InlineData("function eat(food: string) end", "override function eat(food: string, amount: number = 1) end")]
    [InlineData("function eat(food: string) end", "override function eat(food: string, amount: number?) end")]
    [InlineData("function eat(food: string) end\nfunction eat(food: number) end", "override function eat(food: number) end")]
    [InlineData("async function run(): number return 1 end", "override async function run(): number return 2 end")]
    [InlineData("get size(): number? return nil end", "override get size(): number return 1 end")]
    public void AFittingOverrideIsAccepted(string baseMembers, string overridingMembers)
    {
        Assert.Empty(Errors(baseMembers, overridingMembers));
    }

    [Theory]
    [InlineData("function age(): number return 1 end", "override function age(): string return \"\" end")]
    [InlineData("get size(): number return 1 end", "override get size(): string return \"\" end")]
    [InlineData("set size(value: number | string) end", "override set size(value: number) end")]
    public void AnOverrideOfAnotherTypeIsReported(string baseMembers, string overridingMembers)
    {
        Assert.Equal([DiagnosticCode.ErrOverrideType], Errors(baseMembers, overridingMembers));
    }

    [Theory]
    [InlineData("function eat(food: string) end", "override function eat(food: number) end")]
    [InlineData("function eat(food: string) end", "override function eat(food) end")]
    [InlineData("function eat(food: string) end", "override function eat() end")]
    [InlineData("function eat(food: string) end", "override function eat(food: string, amount: number) end")]
    [InlineData("function eat(food: string) end\nfunction eat(food: number) end", "override function eat(food: boolean) end")]
    [InlineData("function eat(food: string) end\nfunction eat(food: number) end", "override function eat(food: string, amount: number = 1) end")]
    [InlineData("function eat(food: {[string]: number}) end", "override function eat(food: {[number]: string}) end")]
    public void AnOverrideTakingOtherParametersIsReported(string baseMembers, string overridingMembers)
    {
        Assert.Equal([DiagnosticCode.ErrOverrideParameters], Errors(baseMembers, overridingMembers));
    }

    [Theory]
    [InlineData("function eat(food: string) end", "override function eat(food: string, amount: number?) end")]
    [InlineData("function eat(food: string) end", "override function eat(food: string, amount: any?) end")]
    [InlineData("function eat(food: string) end", "override function eat(food: string, amount: number = 1, ...: string) end")]
    [InlineData("async function eat(food: string) end", "override async function eat(food: string, ...: number) end")]
    public void AnOverrideMayAddParametersThatCanBeLeftOut(string baseMembers, string overridingMembers)
    {
        Assert.Empty(Errors(baseMembers, overridingMembers));
    }

    [Theory]
    [InlineData("override async function eat(food: string, amount: number = 1) end")]
    [InlineData("override async function eat(food: string, amount: number?, ...: string) end")]
    public void AnAsyncOverrideKeepsThePlaceOfTheCallback(string overridingMember)
    {
        Assert.Equal([DiagnosticCode.ErrOverrideParameters], Errors("async function eat(food: string) end", overridingMember));
    }

    [Theory]
    [InlineData("function run(): number return 1 end", "override async function run(): number return 2 end")]
    [InlineData("async function run(): number return 1 end", "override function run(): number return 2 end")]
    public void AnOverrideKeepsWhetherItsMethodIsAsync(string baseMembers, string overridingMembers)
    {
        Assert.Equal([DiagnosticCode.ErrOverrideAsync], Errors(baseMembers, overridingMembers));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOverrideMayOnlyAddNilWithoutStrictNil(bool strictNil)
    {
        var build = ProjectBuild.Run(config => config.Rules.StrictNil = strictNil, ("src/main.neb",
            "class Animal\n    function age(): number return 1 end\nend\n\nclass Dog extends Animal\n    override function age(): number? return nil end\nend\n\nprint(new Dog())\n"));

        Assert.Equal(strictNil, build.Errors.Any(error => error.Code == DiagnosticCode.ErrOverrideType));
    }

    [Fact]
    public void AGenericBaseIsComparedWithItsTypeArguments()
    {
        const string source = "abstract class Box<T>\n    abstract function get(): T\nend\n\nclass NumberBox extends Box<number>\n    override function get(): {0}\n        return {1}\n    end\nend\n\nprint(new NumberBox())\n";

        Assert.Empty(ProjectBuild.Run(null, ("src/main.neb", source.Replace("{0}", "number").Replace("{1}", "1"))).Errors);
        Assert.Equal([DiagnosticCode.ErrOverrideType],
            ProjectBuild.Run(null, ("src/main.neb", source.Replace("{0}", "string").Replace("{1}", "\"\""))).Errors.Select(error => error.Code));
    }
}
