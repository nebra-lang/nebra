using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The message where an interface or a contract extends something else.</summary>
public sealed class InterfaceBaseTests
{
    [Theory]
    [InlineData("interface Shape extends Point\nend\n", "Cannot extend 'Point': it is a class, not an interface")]
    [InlineData("interface Shape extends Color\nend\n", "Cannot extend 'Color': it is an enum, not an interface")]
    [InlineData("interface Shape extends Settings\nend\n", "Cannot extend 'Settings': it is a contract, not an interface")]
    [InlineData("contract Shape extends Point\nend\n", "Cannot extend 'Point': it is a class, neither a contract nor an interface")]
    public void TheMessageTellsWhatTheNameIs(string source, string message)
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", "import { Point, Color, Settings } from \"types\"\n" + source),
            ("src/types.neb", "export class Point\nend\nexport enum Color\n    Red\nend\nexport contract Settings\nend\n"));

        var error = Assert.Single(build.Errors);
        Assert.Equal(DiagnosticCode.ErrExtendsNonInterface, error.Code);
        Assert.Equal(message, error.Message);
    }
}
