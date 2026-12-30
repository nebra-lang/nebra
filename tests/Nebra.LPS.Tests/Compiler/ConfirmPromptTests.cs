using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The answers <c>console.confirm</c> takes, from a pipe and from a terminal.</summary>
public sealed class ConfirmPromptTests
{
    private const string Program = "print(\"answer\", console.confirm(\"Delete?\", true), console.input(\"Next\", \"none\"))\n";

    [Theory]
    [InlineData("", 1, "true\tnone")]
    [InlineData("\nx\n", 1, "true\tx")]
    [InlineData("n\nx\n", 1, "false\tx")]
    [InlineData(" YES \nx\n", 1, "true\tx")]
    [InlineData("nope\nno\nx\n", 2, "false\tx")]
    [InlineData("nope\nmaybe\n\n", 3, "true\tnone")]
    public void AnAnswerItDoesNotUnderstandIsAskedForAgain(string input, int questions, string expected)
    {
        using var project = new CommandLine(("nebra.toml", "name = \"sample\"\n"), ("src/main.neb", Program)) { Input = input };

        var (exitCode, output, error) = project.Run("run");

        Assert.Equal((0, ""), (exitCode, error));
        Assert.EndsWith($"answer\t{expected}\n", output);
        Assert.Equal(questions, output.Split("Delete?").Length - 1);
        Assert.Equal(questions - 1, output.Split("Please answer yes or no.").Length - 1);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("nope\n")]
    public void AnInputThatEndsWithoutAnAnswerIsAnError(string input)
    {
        using var project = new CommandLine(("nebra.toml", "name = \"sample\"\n"), ("src/main.neb", Program)) { Input = input };

        var (exitCode, _, error) = project.Run("run");

        Assert.Equal(1, exitCode);
        Assert.Contains("src/main.neb:1: confirm: the answer 'nope' is neither yes nor no", error);
    }

    [Fact]
    public void ATerminalAsksAgain()
    {
        if (!PseudoTerminal.IsAvailable) return;

        using var project = new CommandLine(("nebra.toml", "name = \"sample\"\n"), ("src/main.neb", "print(\"answer\", console.confirm(\"Delete?\", true))\n"));
        var terminal = new PseudoTerminal(60);
        terminal.Run(project.Root, "run", "Delete?", "nope\nn\n");

        Assert.Equal(0, terminal.ExitCode);
        Assert.Contains("answer  false", terminal.Lines[^1].Replace("\t", "  "));
        Assert.Contains("Please answer yes or no.", terminal.Written);
    }
}
