using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class DiagnosticRendererTests
{
    [Fact]
    public void AFileChangedSinceTheLastErrorIsReadAgain()
    {
        var path = Path.GetTempFileName();
        var error = new Diagnostic(DiagnosticLevel.Error, DiagnosticCategory.Semantic, DiagnosticCode.ErrUndeclaredSymbol, "unknown", new TextSpan(path, 1, 1, 1, 5), null, null);

        File.WriteAllText(path, "first line\n");
        Assert.Contains("first line", DiagnosticRenderer.Render(error));

        File.WriteAllText(path, "second line\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        Assert.Contains("second line", DiagnosticRenderer.Render(error));

        File.Delete(path);
        Assert.DoesNotContain(" line", DiagnosticRenderer.Render(error).Split('\n').Last());
    }
}
