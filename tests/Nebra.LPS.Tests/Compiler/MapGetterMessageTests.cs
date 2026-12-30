using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What is said about extension getters that a key of the extended map hides.</summary>
public sealed class MapGetterMessageTests
{
    [Fact]
    public void AGetterThatReadsAsAKeyNamesTheMethodToDeclareInstead()
    {
        var result = ProjectBuild.Run(null, ("src/main.neb", "extend { [string]: number }\n    get total(): number return 0 end\nend\n"));

        var warning = Assert.Single(result.Compiler.Diagnostics.Diagnostics);
        Assert.Equal(DiagnosticCode.WarnGetterIsKey, warning.Code);
        Assert.Equal("the getter 'total' is never read from a map: '.total' on a '{ [string]: number }' reads the key 'total'", warning.Message);
        Assert.Equal("declare it as a method, which ':total()' calls on maps as well", warning.Help);
    }

    [Fact]
    public void MethodsAndGettersOfOtherKeysAreNotReported()
    {
        var result = ProjectBuild.Run(null, ("src/main.neb", "extend { [string]: number }\n    function total(): number return 0 end\nend\nextend { [number]: number }\n    get total(): number return 0 end\nend\n"));

        Assert.Empty(result.Compiler.Diagnostics.Diagnostics);
    }
}
