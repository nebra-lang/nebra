using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>Diagnostics in the editor carry the code, the help and the notes the command line prints.</summary>
public sealed class DiagnosticTextTests
{
    [Fact]
    public async Task ADiagnosticHasTheCodeAndTheHelpOfTheCommandLine()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "local bad: number = \"s\"\nprint(bad)\n"));

        var error = Assert.Single(await session.OpenAsync("src/main.neb"));

        Assert.Equal("E2001", error.Code?.String);
        var lines = error.Message.Split('\n');
        Assert.Equal("expected 'number', but got 'string'", lines[0]);
        Assert.StartsWith("help: ", lines[1]);
    }

    [Fact]
    public void EveryCodeIsReadBackFromItsText()
    {
        foreach (var code in Enum.GetValues<DiagnosticCode>())
        {
            Assert.Equal(code, DiagnosticCodes.Parse(DiagnosticCodes.Text(code)));
        }

        Assert.Null(DiagnosticCodes.Parse("ErrTypeMismatch"));
        Assert.Null(DiagnosticCodes.Parse(null));
    }
}
