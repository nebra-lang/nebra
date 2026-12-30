using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class ImmutabilityMessageTests
{
    [Theory]
    [InlineData("local x = 1\nx = 2\n", "declare it with 'local mut' to assign to it")]
    [InlineData("local x <const> = 1\nx = 2\n", "leave out its attribute to assign to it")]
    [InlineData("for x = 1, 2 do x = 2 end\n", "copy it into a 'local mut' to change the value")]
    [InlineData("for x in pairs({}) do x = 2 end\n", "copy it into a 'local mut' to change the value")]
    public void TheHelpFitsTheKindOfVariable(string main, string help)
    {
        var error = Assert.Single(ProjectBuild.Run(config => config.Rules.ImmutableDefault = true, ("src/main.neb", main)).Errors);

        Assert.Equal(DiagnosticCode.ErrAssignToImmutable, error.Code);
        Assert.Equal(help, error.Help);
    }
}
