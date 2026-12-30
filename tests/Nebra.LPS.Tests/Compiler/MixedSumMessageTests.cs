using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What is said about the operator joining text where a value may be text or a number.</summary>
public sealed class MixedSumMessageTests
{
    private static List<Diagnostic> Check(string concatOperator, string calculation)
    {
        var code = $"local function f(value: number | string) return {calculation} end\nprint(f)\n";
        return ProjectBuild.Run(config => config.Code.ConcatOperator = concatOperator, ("src/main.neb", code)).Compiler.Diagnostics.Diagnostics.ToList();
    }

    [Theory]
    [InlineData("+", "value + 1")]
    [InlineData("-", "1 - value")]
    public void TheOperatorSaysThatItCalculates(string concatOperator, string calculation)
    {
        var warning = Assert.Single(Check(concatOperator, calculation));

        Assert.Equal(DiagnosticCode.WrnCalculatesWithText, warning.Code);
        Assert.Equal($"'{concatOperator}' calculates with this 'number | string' as Lua does, which fails for text that is no number", warning.Message);
        Assert.Equal("join text with '..', or find out first with 'is' which one the value is", warning.Help);
    }

    [Theory]
    [InlineData("+", "value * 2")]
    [InlineData("-", "value + 1")]
    [InlineData("..", "value + 1")]
    public void OtherOperatorsStillAskForANumber(string concatOperator, string calculation)
    {
        Assert.Equal(DiagnosticCode.ErrTypeMismatch, Assert.Single(Check(concatOperator, calculation)).Code);
    }

    [Theory]
    [InlineData("value + \"text\"")]
    [InlineData("value .. 1 .. 2")]
    public void NothingIsSaidBesideAString(string calculation)
    {
        Assert.Empty(Check("+", calculation));
    }
}
