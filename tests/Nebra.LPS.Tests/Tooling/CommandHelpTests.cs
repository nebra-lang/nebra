using System.Text.RegularExpressions;

namespace Nebra.LPS.Tests.Tooling;

public sealed class CommandHelpTests
{
    [Theory]
    [InlineData("build", "Usage: nebra build [flags] [files...]\n")]
    [InlineData("docs", "Usage: nebra docs [flags]\n")]
    [InlineData("migrate", "Usage: nebra migrate [flags] [dir]\n")]
    [InlineData("rm", "Usage: nebra remove <name>\n")]
    [InlineData("use", "Usage: nebra use [path]\n")]
    public void EveryCommandAnswersHelpWithoutRunning(string command, string usage)
    {
        using var project = new CommandLineProject();

        var result = project.Run(command, "--help");

        Assert.Equal((0, ""), (result.ExitCode, result.Errors));
        Assert.StartsWith(usage, result.Output);
        Assert.Empty(Directory.EnumerateFileSystemEntries(project.Root));
        Assert.Equal(result, project.Run("help", command));
    }

    [Fact]
    public void TheOverviewNamesEveryCommandAndEachHasHelp()
    {
        using var project = new CommandLineProject();

        var overview = project.Run("--help").Output;

        var commands = Regex.Matches(overview, "^  ([a-z]+)  ", RegexOptions.Multiline).Select(match => match.Groups[1].Value).ToList();
        Assert.Contains("upgrade", commands);
        Assert.All(commands, command => Assert.Equal(0, CommandHelp.TryAnswer(command, ["-h"])));
        Assert.Equal(overview, project.Run("help").Output);
        Assert.Equal(overview, project.Run().Output);
    }

    [Fact]
    public void HelpAfterTheSeparatorBelongsToTheProgram()
    {
        using var project = new CommandLineProject(("src/main.neb", "print(\"ran\")\n"));

        Assert.EndsWith("ran\n", project.Run("run", "--", "--help").Output);
        Assert.EndsWith("ran\n", project.Run("run", "src/main.neb", "--help").Output);
        Assert.StartsWith("Usage: nebra run", project.Run("run", "--help").Output);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("--version")]
    public void TheVersionIsAllThatIsPrinted(string argument)
    {
        using var project = new CommandLineProject();

        Assert.Matches(@"^nebra \d+\.\d+\.\d+\S*\n$", project.Run(argument).Output);
    }

    [Fact]
    public void ACommandWithoutArgumentsRefusesThem()
    {
        using var project = new CommandLineProject();

        var result = project.Run("init", "my-app");

        Assert.Equal((1, "error: 'nebra init' takes no arguments, but got 'my-app'.\n"), (result.ExitCode, result.Errors));
        Assert.Empty(Directory.EnumerateFileSystemEntries(project.Root));
    }

    [Fact]
    public void AnUnknownCommandHasNoHelp()
    {
        using var project = new CommandLineProject();

        Assert.Equal("Unknown command: --bild\nRun 'nebra help' for available commands.\n", project.Run("help", "--bild").Errors);
        Assert.Equal("Unknown command: bild\nRun 'nebra help' for available commands.\n", project.Run("bild", "--help").Errors);
        Assert.Equal("Unknown command: bild\nRun 'nebra help' for available commands.\n", project.Run("help", "bild").Errors);
    }
}
