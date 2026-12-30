using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Methods declare a <c>self</c> that is written nowhere. A clash with it is reported at the other name.</summary>
public sealed class SelfNameTests
{
    [Theory]
    [InlineData("class A function pick<self>(x: number): number return x end end\n", 1, 23)]
    [InlineData("class A function pick(self: number): number return 1 end end\n", 1, 23)]
    [InlineData("class A\n    constructor(self) end\nend\n", 2, 17)]
    [InlineData("extend string\n    function pick<self>(): nil end\nend\n", 2, 19)]
    [InlineData("local a = {}\nfunction a:pick<self>() end\n", 2, 17)]
    [InlineData("declare class A\n    function pick<self>(x: number): number\nend\n", 2, 19)]
    public void ASecondSelfHasAPosition(string source, int line, int column)
    {
        var error = Assert.Single(ProjectBuild.Run(null, ("src/main.neb", source)).Errors);

        Assert.Equal((DiagnosticCode.ErrRedeclaration, line, column), (error.Code, error.Span.StartLn, error.Span.StartCol));
        Assert.EndsWith("main.neb", error.Span.File);
        Assert.Null(error.Help);
    }
}
