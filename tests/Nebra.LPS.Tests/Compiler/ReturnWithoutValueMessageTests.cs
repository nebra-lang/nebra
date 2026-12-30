using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What is said about a <c>return</c> or <c>guard</c> without the value its function has to return.</summary>
public sealed class ReturnWithoutValueMessageTests
{
    [Theory]
    [InlineData("return", false)]
    [InlineData("return", true)]
    [InlineData("guard value > 1", false)]
    [InlineData("guard value > 1", true)]
    public void TheHelpNamesBothWaysToWriteTheValue(string statement, bool strictNil)
    {
        var code = $"local function f(value: number): number\n    if value > 5 then {statement} end\n    return value\nend\nprint(f)\n";
        var result = ProjectBuild.Run(config => config.Rules.StrictNil = strictNil, ("src/main.neb", code));

        var error = Assert.Single(result.Compiler.Diagnostics.Diagnostics);
        Assert.Equal(DiagnosticCode.ErrMissingReturn, error.Code);
        Assert.Equal("not all code paths return a 'number'", error.Message);
        Assert.Equal("write the value behind it, as in `return value` or `guard ... else value`, or make the return type nilable ('number?')", error.Help);
        Assert.Equal((2, 23), (error.Span.StartLn, error.Span.StartCol));
    }
}
