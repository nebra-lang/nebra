using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The messages and help texts about the operators of classes behind <c>?</c> and in unions.</summary>
public sealed class ClassOperatorMessageTests
{
    private const string Types = "class Money\n    amount: number = 1\n    operator +(other: number): Money return self end\n    operator ==(other: number): boolean return self.amount == other end\nend\nclass Plain\nend\nclass Named\n    operator ==(other: string): boolean return true end\nend\n";

    private static Diagnostic Only(string source, bool strictNil = false) =>
        Assert.Single(ProjectBuild.Run(config => config.Rules.StrictNil = strictNil, ("src/main.neb", Types + source)).Compiler.Diagnostics.Diagnostics);

    [Fact]
    public void AnOperatorOfAValueThatMayBeNilIsReportedWithStrictNil()
    {
        var error = Only("local function add(money: Money?): Money return money + 1 end\nprint(add(nil))\n", strictNil: true);

        Assert.Equal(DiagnosticCode.ErrPossiblyNil, error.Code);
    }

    [Fact]
    public void TheMemberOfAUnionWithoutTheOperatorIsNamed()
    {
        var error = Only("local function add(value: Money | Plain): any return value + 1 end\nprint(add(new Plain()))\n");

        Assert.Equal(DiagnosticCode.ErrTypeMismatch, error.Code);
        Assert.Contains("'Plain' has no 'operator +'", error.Help);
    }

    [Fact]
    public void AComparisonOnlyOneClassOfAUnionTakesIsReported()
    {
        var error = Only("local function same(value: Money | Named): boolean return value == 1 end\nprint(same(new Money()))\n");

        Assert.Equal(DiagnosticCode.ErrTypeMismatch, error.Code);
        Assert.Contains("find out which type the value has with 'is' first", error.Help);
    }
}
