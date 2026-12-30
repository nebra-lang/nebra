using Nebra.Configuration;
using Nebra.LPS.Tests.Harness;
using Nebra.Repl;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Errors only the generated Lua shows, such as too many variables in a function once those of the compiler are added.</summary>
public sealed class ErrorsOfGeneratedCodeTests : IDisposable
{
    private static readonly string Crowded = "local function crowded()\n"
        + string.Concat(Enumerable.Range(0, 200).Select(index => $"    local value{index} = 1\n"))
        + $"    print({string.Join(" + ", Enumerable.Range(0, 200).Select(index => $"value{index}"))})\n    print(value1++)\nend\ncrowded()\n";

    private readonly CommandLineWorkspace _workspace = new();

    public ErrorsOfGeneratedCodeTests()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\nversion = \"1.0.0\"\nentry = \"main\"\n");
    }

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("build", "Build FAILED.")]
    [InlineData("build src/main.neb", "Build FAILED.")]
    [InlineData("run", "Build FAILED.")]
    [InlineData("run src/main.neb", "Build FAILED.")]
    [InlineData("compile", "E4059")]
    [InlineData("docs", "E4059")]
    public void NoCommandWritesOrRunsSuchCode(string command, string message)
    {
        _workspace.Write("app/src/main.neb", Crowded);

        var result = _workspace.Fail("app", command.Split(' '));

        Assert.Contains("E4059", result.Errors);
        Assert.Contains(message, result.Errors);
        Assert.DoesNotContain("SUCCESS", result.Output);
        Assert.False(_workspace.Exists("app/out"));
    }

    [Fact]
    public void TestsWithSuchCodeDoNotRun()
    {
        _workspace.Write("app/src/main.neb", "print(1)\n");
        _workspace.Write("app/tests/crowded.test.neb", Crowded);

        var result = _workspace.Fail("app", "test");

        Assert.Contains("E4059", result.Errors);
        Assert.Contains("nebra test: compilation FAILED.", result.Errors);
        Assert.DoesNotContain("passed", result.Output);
    }

    [Fact]
    public void TheOutputOfTheLastGoodBuildStays()
    {
        _workspace.Write("app/src/main.neb", "print(1)\n");
        _workspace.Succeed("app", "build");
        var output = _workspace.Read("app/out/main.lua");
        _workspace.Write("app/src/main.neb", Crowded);

        _workspace.Fail("app", "build");

        Assert.Equal(output, _workspace.Read("app/out/main.lua"));
    }

    [Fact]
    public void TheWatcherReportsSuchCodeAndGoesOn()
    {
        _workspace.Write("app/src/main.neb", Crowded);
        using var watcher = _workspace.Begin("app", "watch", "--debounce", "50");
        watcher.WaitForText("Build FAILED.");
        Assert.False(_workspace.Exists("app/out/main.lua"));

        _workspace.Write("app/src/main.neb", "print(1)\n");

        watcher.WaitForFile("out/main.lua");
    }

    [Fact]
    public void TheInteractiveSessionReportsSuchCode()
    {
        using var session = new ReplSession(new Config { ProjectRoot = _workspace.Root }, _workspace.Root, _ => { });

        Assert.Contains("E4059", string.Join("\n", session.Evaluate(Crowded).Errors));
        Assert.Equal(["2"], session.Evaluate("1 + 1").Values);
    }
}
