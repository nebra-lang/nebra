using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>How overloads that a class adds to a method it inherits are written to Lua, and what is reported about them.</summary>
public sealed class InheritedOverloadTests
{
    private const string Shapes = "class Shape end\nclass Square extends Shape end\n";
    private const string Printers = Shapes + "class Printer\n    function show(value: Shape): string return \"shape\" end\nend\n";
    private const string Fancy = Printers + "class Fancy extends Printer\n    function show(value: Square): number return 4 end\nend\n";

    private static ProjectBuild Build(string source) => ProjectBuild.Run(_ => { }, ("src/main.neb", source));

    private static string LuaOf(string source)
    {
        var build = Build(source);
        Assert.Empty(build.Errors);
        return build.Lua("src/main.neb");
    }

    [Fact]
    public void ACallOnTheSubclassNamesItsOverload()
    {
        var lua = LuaOf(Fancy + "function use(fancy: Fancy, shape: Shape, square: Square, value: any): any\n    return { fancy:show(shape), fancy:show(square), fancy:show(value) }\nend\n");

        Assert.Contains("Fancy.show__Shape = Printer.show", lua);
        Assert.Contains("fancy:show__Shape(shape)", lua);
        Assert.Contains("fancy:show__Square(square)", lua);
        Assert.Contains("fancy:show__in_Fancy(value)", lua);
    }

    [Fact]
    public void ACallOnTheBaseClassKeepsThePlainName()
    {
        var lua = LuaOf(Fancy + "function use(printer: Printer, square: Square): string return printer:show(square) end\n");

        Assert.Contains("printer:show(square)", lua);
        Assert.DoesNotContain("function Fancy:show(", lua);
    }

    [Theory]
    [InlineData("class Loud extends Printer end\n")]
    [InlineData("class Loud extends Printer\n    override function show(value: Shape): string return \"loud\" end\nend\n")]
    public void AClassAddingNoOverloadGetsNoFunctionsForThem(string subclass)
    {
        var lua = LuaOf(Printers + subclass + "function use(loud: Loud, shape: Shape): string return loud:show(shape) end\n");

        Assert.Contains("loud:show(shape)", lua);
        Assert.DoesNotContain("show__", lua);
    }

    [Fact]
    public void TheResultOfACallOnTheSubclassIsThatOfItsOverload()
    {
        Assert.Empty(Build(Fancy + "local fancy = new Fancy()\nlocal shape: Shape = new Square()\nlocal text: string = fancy:show(shape)\nlocal count: number = fancy:show(new Square())\nprint(text, count)\n").Errors);
    }

    [Fact]
    public void AnOverloadTriedBeforeTheOneOfAnInterfaceHasToReturnWhatItPromises()
    {
        const string source = Shapes + "interface Shows method show(value: Shape): string end\nclass Base function show(value: Square): number return 4 end end\n"
            + "class Sub extends Base implements Shows\n    function show(value: Shape): string return \"shape\" end\nend\n";

        var error = Assert.Single(Build(source).Errors);

        Assert.Equal((DiagnosticCode.ErrInterfaceMethodReturnType, 6), (error.Code, error.Span.StartLn));
        Assert.Contains("'show(Square)' of 'Base'", error.Help);
    }

    [Fact]
    public void OverloadsDifferingOnlyInTheirVarargsAreTold()
    {
        var lua = LuaOf("function join(...: number): string return \"numbers\" end\nfunction join(...: string): string return \"strings\" end\nprint(join(1, 2), join(\"a\"))\n");

        Assert.Contains("join__varargs(1, 2)", lua);
        Assert.Contains("join__varargs_2(\"a\")", lua);
    }

    [Theory]
    [InlineData("function join(...: number): string return \"a\" end\nfunction join(...: number): string return \"b\" end\n", DiagnosticCode.ErrIndistinguishableOverload)]
    [InlineData("function join(...: (number) -> nil): string return \"a\" end\nfunction join(...: (string) -> nil): string return \"b\" end\n", DiagnosticCode.ErrOverloadAlikeAtRuntime)]
    public void VarargsThatAreTheSameAtRuntimeAreReported(string source, DiagnosticCode code)
    {
        Assert.Equal(code, Assert.Single(Build(source).Errors).Code);
    }
}
