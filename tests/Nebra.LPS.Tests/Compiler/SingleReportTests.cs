using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>A mistake is reported once, however often the compiler looks at the expression it is in.</summary>
public sealed class SingleReportTests
{
    private const string Setup =
        """
        class A
            x: number = 1
            function f(): A return self end
        end
        local a = new A()

        """;

    [Theory]
    [InlineData("a.nope.start(\"x\")")]
    [InlineData("a.nope.start.more(\"x\")")]
    [InlineData("local b = a.nope.start(\"x\")\nprint(b)")]
    [InlineData("a.nope.x = 1")]
    [InlineData("a.nope.x[1] = 2")]
    [InlineData("a.nope.x++")]
    [InlineData("a.nope.x:start()")]
    public void AnUnknownFieldInAChain(string statement)
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", Setup + statement + "\n"));

        Assert.Equal([DiagnosticCode.ErrNoSuchField], build.Errors.Select(error => error.Code));
    }

    [Fact]
    public void AnUnknownMemberOfALibrary()
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", "jit.nope.start(\"x\")\n"));

        Assert.Single(build.Errors);
    }

    [Fact]
    public void AssignmentsAreStillChecked()
    {
        var build = ProjectBuild.Run(null, ("src/main.neb",
            """
            class A
                x: number = 1
                get size(): number return 1 end
            end
            local a = new A()
            a.size = 2
            a.x = "text"
            local list: number[] = { 1 }
            list[0] = "text"
            local map: { [string]: number } = {}
            map["a"] = nil
            print(a, list, map)
            """));

        Assert.Equal(
            [(DiagnosticCode.ErrWriteToReadonly, 6), (DiagnosticCode.ErrTypeMismatch, 7), (DiagnosticCode.ErrTypeMismatch, 9)],
            build.Errors.Select(error => (error.Code, error.Span.StartLn)).OrderBy(error => error.StartLn));
    }

    [Fact]
    public void ALongChainOfCallsDoesNotTakeLongerWithEveryLink()
    {
        var chain = string.Concat(Enumerable.Repeat(".again()", 60));
        var build = Task.Run(() => ProjectBuild.Run(null, ("src/main.neb", $"interface Step\n    again: () -> Step\nend\nlocal function walk(step: Step): nil\n    print(step{chain})\nend\nprint(walk)\n")));

        Assert.True(build.Wait(TimeSpan.FromSeconds(30)));
        Assert.Empty(build.Result.Errors);
    }
}
