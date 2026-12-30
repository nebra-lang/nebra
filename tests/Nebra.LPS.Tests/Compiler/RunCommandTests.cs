using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

public sealed class RunCommandTests
{
    private const string Settings = "name = \"sample\"\n[code]\nindex_base = 1\n";

    [Fact]
    public void ArgumentsArriveUnchanged()
    {
        using var project = new CommandLine(("nebra.toml", Settings), ("src/main.neb", "print(#arg, arg[1], arg[2], arg[3])\n"));

        var (exitCode, output, error) = project.Run("run", "--", "a\nb", "\"\\ä", "");

        Assert.Equal((0, "3\ta\nb\t\"\\ä\t\n", ""), (exitCode, output.ReplaceLineEndings("\n"), error));
    }

    [Fact]
    public void WithoutArgumentsTheListIsEmpty()
    {
        using var project = new CommandLine(("nebra.toml", Settings), ("src/main.neb", "print(#arg)\n"));

        Assert.Equal("0", project.Run("run").Output.Trim());
    }

    [Theory]
    [InlineData("print(1)", 0)]
    [InlineData("os.exit(4)", 4)]
    [InlineData("error(\"boom\")", 1)]
    public void ASingleFileLeavesNothingBehind(string source, int exitCode)
    {
        using var project = new CommandLine(("other.neb", source + "\n"));

        Assert.Equal(exitCode, project.Run("run", "other.neb").ExitCode);
        Assert.Empty(project.LeftBehind());
    }

    [Fact]
    public void AMissingEntryLeavesNothingBehind()
    {
        using var project = new CommandLine(("a/one.neb", "print(1)\n"), ("a/two.neb", "print(2)\n"));

        Assert.Equal(1, project.Run("run", "a/one.neb", "a/two.neb").ExitCode);
        Assert.Empty(project.LeftBehind());
    }

    [Fact]
    public void AnErrorFollowsWhatWasWrittenBeforeAndNamesTheSource()
    {
        using var project = new CommandLine(
            ("nebra.toml", Settings),
            ("src/main.neb", "import { fail } from \"./fail\"\nio.write(\"pending\")\nfail()\n"),
            ("src/fail.neb", "export function fail(): nil\n    error(\"boom\")\nend\n"));

        var (exitCode, output, error) = project.Run("run");

        Assert.Equal((1, "pending", "nebra run: runtime error: src/fail.neb:2: boom"), (exitCode, output, error.Trim()));
    }

    [Fact]
    public void LibraryFunctionsFailAnyNumberOfTimes()
    {
        using var project = new CommandLine(
            ("nebra.toml", Settings),
            ("src/main.neb", "for _ = 1, 200 do\n    pcall(json.decode, \"{\")\n    pcall(fs.readFile, \"/nope\")\nend\nprint(\"done\")\n"));

        var (exitCode, output, _) = project.Run("run");

        Assert.Equal((0, "done"), (exitCode, output.Trim()));
    }

    [Fact]
    public void AnOutputThatCannotBeWrittenIsReported()
    {
        using var project = new CommandLine(("nebra.toml", Settings), ("src/main.neb", "print(1)\n"), ("out", "a file"));

        foreach (var command in new[] { "build", "run" })
        {
            var (exitCode, _, error) = project.Run(command);

            Assert.Equal(1, exitCode);
            Assert.StartsWith("error: ", error);
            Assert.DoesNotContain("   at ", error);
        }
    }

    [Fact]
    public void ASetupScriptReportsPositionsInItsSource()
    {
        using var project = new CommandLine(("template/setup.neb", "local unused = 1\nprint(\"ä\")\nerror(\"bad\")\n"));

        var (exitCode, _, error) = project.Run("create", "./template/setup.neb", "made");

        Assert.Equal(1, exitCode);
        Assert.Contains("nebra create: runtime error: setup.neb:3: bad", error);
        Assert.Empty(project.LeftBehind());
    }

    [Fact]
    public void ASetupScriptThatDoesNotCompileShowsTheSource()
    {
        using var project = new CommandLine(("template/setup.neb", "local value: number = \"a\"\n"));

        var (exitCode, _, error) = project.Run("create", "./template/setup.neb", "made");

        Assert.Equal(1, exitCode);
        Assert.Contains("error[E2001]", error);
        Assert.Contains("1 | local value: number = \"a\"", error);
        Assert.Empty(project.LeftBehind());
    }

    [Fact]
    public void ASetupScriptMayEndTheProcess()
    {
        using var project = new CommandLine(("template/setup.neb", "print(#arg)\nos.exit(3)\n"));

        Assert.Equal(3, project.Run("create", "./template/setup.neb", "made").ExitCode);
        Assert.Empty(project.LeftBehind());
    }
}
