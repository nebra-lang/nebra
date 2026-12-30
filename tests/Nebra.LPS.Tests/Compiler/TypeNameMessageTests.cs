using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The messages and help texts where the name of a type is written for a value of it.</summary>
public sealed class TypeNameMessageTests
{
    private const string Types = "class Box\n    size: number = 1\n    operator +(other: Box): number return self.size + other.size end\nend\nabstract class Base\nend\nenum Color\n    Red\n    Green\nend\ninterface Shape\nend\ncontract Settings\nend\n";

    private static Diagnostic Only(string source) => Assert.Single(ProjectBuild.Run(null, ("src/main.neb", Types + source)).Compiler.Diagnostics.Diagnostics);

    [Theory]
    [InlineData("local box: Box = Box\nprint(box)\n", "Box", "class Box", "'Box' is the class itself, not an instance of it; 'new Box(...)' creates one")]
    [InlineData("local base: Base = Base\nprint(base)\n", "Base", "class Base", "'Base' is the class itself, not an instance of it; create an object of a class extending it")]
    [InlineData("print(new Box() + Box)\n", "Box", "class Box", "'Box' is the class itself, not an instance of it; 'new Box(...)' creates one")]
    [InlineData("print(Box + new Box())\n", "Box", "class Box", "'Box' is the class itself, not an instance of it; 'new Box(...)' creates one")]
    [InlineData("local color: Color = Color\nprint(color)\n", "Color", "enum Color", "'Color' is the enum itself, not a value of it; write one of its members, such as 'Color.Red'")]
    public void TheNameOfATypeIsToldFromAValueOfIt(string source, string expected, string given, string help)
    {
        var error = Only(source);

        Assert.Equal(DiagnosticCode.ErrTypeMismatch, error.Code);
        Assert.Equal($"expected '{expected}', but got '{given}'", error.Message);
        Assert.Equal(help, error.Help);
    }

    [Fact]
    public void AnInstanceIsNotSuggestedWhereItDoesNotFit()
    {
        var error = Only("local count: number = Box\nprint(count)\n");

        Assert.Equal("expected 'number', but got 'class Box'", error.Message);
        Assert.DoesNotContain("new Box", error.Help ?? "");
    }

    [Fact]
    public void CallingAClassNamesNew()
    {
        var error = Only("print(Box(1))\n");

        Assert.Equal("expected 'function', but got 'class Box'", error.Message);
        Assert.Equal("an instance is created with 'new Box(...)'", error.Help);
    }

    [Fact]
    public void AMemberOfAnEnumValueIsExplained()
    {
        var error = Only("local color = Color.Red\nprint(color.Green)\n");

        Assert.Equal("type 'Color' has no field 'Green'", error.Message);
        Assert.Equal("this is a value of the enum; its members belong to the enum itself: 'Color.Green'", error.Help);
    }

    [Theory]
    [InlineData("print(Shape)\n", "'Shape' is an interface, which only exists as a type and has no value")]
    [InlineData("print(Settings)\n", "'Settings' is a contract, which only exists as a type and has no value")]
    [InlineData("print(Partial)\n", "'Partial' is a type of the compiler, which only exists as a type and has no value")]
    [InlineData("local function create<T>(): T return T end\nprint(create())\n", "'T' is a type parameter, which only exists as a type and has no value")]
    public void ATypeWithoutAValueIsReported(string source, string message)
    {
        var error = Only(source);

        Assert.Equal(DiagnosticCode.ErrTypeUsedAsValue, error.Code);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void AnInterfaceMayBeAskedAbout()
    {
        Assert.Empty(ProjectBuild.Run(null, ("src/main.neb", Types + "print(reflect.Of(Shape).name)\n")).Errors);
    }
}
