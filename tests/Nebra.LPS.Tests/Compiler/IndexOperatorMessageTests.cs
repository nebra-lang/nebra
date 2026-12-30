using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Messages about keys and values an index operator does not take.</summary>
public sealed class IndexOperatorMessageTests
{
    private const string Doc = """
        class Doc
            operator []=(key: number, value: number) end
            operator [](key: number): number return 1 end
        end
        class Mode
            operator [](key: "slow"): number return 1 end
        end
        local doc = new Doc()
        local mode = new Mode()

        """;

    [Theory]
    [InlineData("doc[\"k\"] = 1", "expected 'number', but got 'string'")]
    [InlineData("doc[1] = \"a\"", "expected 'number', but got 'string'")]
    [InlineData("print(doc[\"k\"])", "expected 'number', but got 'string'")]
    [InlineData("print(mode[\"fast\"])", "expected '\"slow\"', but got '\"fast\"'")]
    public void ALiteralIsNamedByItsBaseTypeUnlessALiteralIsAskedFor(string statement, string message)
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", Doc + statement + "\n"));

        var error = Assert.Single(build.Errors);
        Assert.Equal((DiagnosticCode.ErrTypeMismatch, message), (error.Code, error.Message));
    }
}
