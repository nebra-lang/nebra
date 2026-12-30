using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.LPS.Tests.Features;

/// <summary>An exception in the compiler leaves the editor with the last version of the code the compiler could read.</summary>
public sealed class CompilerFailureTests
{
    private static readonly string MainPath = Path.GetFullPath("main.neb");
    private static readonly string OtherPath = Path.GetFullPath("other.neb");

    private static WorkspaceSnapshot Build(string main, IReadOnlyDictionary<string, string> lastParsed, int failures)
    {
        return WorkspaceSnapshot.Build(1, new Config(), [new SourceDocument(MainPath, main), new SourceDocument(OtherPath, "local other = 1\n")],
            lastParsed, passStarting: (pass, _, _) =>
            {
                if (pass == "InferTypes" && failures-- > 0) throw new InvalidOperationException("something is broken");
            });
    }

    [Fact]
    public void TheLastWorkingVersionIsKept()
    {
        var lastParsed = new Dictionary<string, string> { [MainPath] = "local first = 1\n", [OtherPath] = "local other = 1\n" };

        var snapshot = Build("local second = 1\n", lastParsed, failures: 1);

        Assert.True(snapshot.IsStale(MainPath));
        Assert.False(snapshot.IsStale(OtherPath));
        var declared = Assert.IsType<LocalDecl>(Assert.Single(snapshot.GetResult(MainPath)!.Hir.Body)).Variables[0].Name;
        Assert.Equal("first", declared.Name);
        Assert.Equal(TypeKind.PrimitiveNumber, snapshot.Names.TypeOf(declared.Sym)?.Kind);
    }

    [Fact]
    public void TheFailureIsReportedInTheChangedFileOnly()
    {
        var lastParsed = new Dictionary<string, string> { [MainPath] = "local first = 1\n", [OtherPath] = "local other = 1\n" };

        var snapshot = Build("local second = 1\n", lastParsed, failures: 1);

        Assert.IsType<InvalidOperationException>(snapshot.Failure);
        var diagnostic = Assert.Single(snapshot.DiagnosticsFor(MainPath));
        Assert.Equal(DiagnosticCode.ErrCompilerFailed, diagnostic.Code);
        Assert.Contains("something is broken", diagnostic.Message);
        Assert.DoesNotContain(snapshot.DiagnosticsFor(OtherPath), other => other.Code == DiagnosticCode.ErrCompilerFailed);
    }

    [Fact]
    public void WithoutAnEarlierVersionThePartThatWorkedIsAnswered()
    {
        var snapshot = Build("local second = 1\n", new Dictionary<string, string>(), failures: 5);

        Assert.IsType<InvalidOperationException>(snapshot.Failure);
        Assert.NotNull(snapshot.GetResult(MainPath));
    }
}
