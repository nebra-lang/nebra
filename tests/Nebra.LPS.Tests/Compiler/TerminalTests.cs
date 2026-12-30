using Nebra.LPS.Tests.Harness;
using Nebra.LPS.Tests.Tooling;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What a program leaves on the terminal, and what it writes when there is none.</summary>
public sealed class TerminalTests
{
    private const string Interrupt = "\u0003";

    private static PseudoTerminal Run(string source, string? awaited = null, string keys = "")
    {
        using var project = new CommandLineProject(("src/main.neb", source + "\n"));
        var terminal = new PseudoTerminal(60);
        terminal.Run(project.Root, "run", awaited, keys);
        return terminal;
    }

    [Theory]
    [InlineData("local s = console.spinner(\"work\") error(\"oops\")", 1)]
    [InlineData("local s = console.spinner(\"work\") os.exit(3)", 3)]
    [InlineData("local s = console.spinner(\"work\") os.exit(true, true)", 0)]
    [InlineData("local s = console.spinner(\"work\")", 0)]
    [InlineData("local s = console.spinner(\"work\") s:succeed(\"done\")", 0)]
    [InlineData("local p = console.progress(4, \"work\") local s = console.spinner(\"work\") error(\"oops\")", 1)]
    public void TheCursorIsVisibleWhenTheProgramEnds(string source, int exitCode)
    {
        if (!PseudoTerminal.IsAvailable) return;

        var terminal = Run(source);

        Assert.Equal(exitCode, terminal.ExitCode);
        Assert.Contains("\e[?25l", terminal.Written);
        Assert.True(terminal.HasCursor, terminal.Written);
    }

    [Theory]
    [InlineData("console.select(\"Pick\", { \"a\", \"b\" })")]
    [InlineData("console.multiselect(\"Pick\", { \"a\", \"b\" })")]
    [InlineData("local s = console.spinner(\"a\") while true do end")]
    public void TheCursorIsVisibleAfterAnInterruption(string source)
    {
        if (!PseudoTerminal.IsAvailable) return;

        var terminal = Run(source, "a", Interrupt);

        Assert.Equal(130, terminal.ExitCode);
        Assert.True(terminal.HasCursor, terminal.Written);
    }

    [Theory]
    [InlineData("io.write(\"abc\")", "abc")]
    [InlineData("io.write(\"a\")", "a")]
    [InlineData("print(\"abc\")", "abc")]
    [InlineData("io.write(string.rep(\"x\", 59))", "59")]
    [InlineData("local p = console.progress(4, \"work\") p:update(2)", "███████████████░░░░░░░░░░░░░░░  50% work")]
    [InlineData("local n = 0", null)]
    public void AnErrorBeginsOnALineOfItsOwn(string source, string? before)
    {
        if (!PseudoTerminal.IsAvailable) return;

        var terminal = Run(source + "\nerror(\"oops\")");

        string[] expected = before == null ? [] : [before == "59" ? new string('x', 59) : before];
        Assert.Equal([.. expected, "nebra run: runtime error: src/main.neb:2: oops"], terminal.Lines);
    }

    [Fact]
    public void AChoiceIsMadeWithTheKeys()
    {
        if (!PseudoTerminal.IsAvailable) return;

        var single = Run("print(\"chosen\", console.select(\"Pick\", { \"one\", \"two\", \"three\" }))", "three", "\e[B\e[B\e[A\r");
        Assert.Equal(["  → two", "chosen\ttwo"], single.Lines[^2..]);

        var several = Run("print(#console.multiselect(\"Pick\", { \"one\", \"two\" }))", "two", " \e[B \r");
        Assert.Equal(["  → [one, two]", "2"], several.Lines[^2..]);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("NO_COLOR", "", true)]
    [InlineData("NO_COLOR", "1", false)]
    [InlineData("TERM", "dumb", false)]
    public void ColorsCanBeTurnedOff(string? variable, string? value, bool hasColors)
    {
        if (!PseudoTerminal.IsAvailable) return;

        using var project = new CommandLineProject(
            ("src/main.neb", "local unused = 1\nconsole.success(\"done\")\nlocal s = console.spinner(\"work\") s:succeed()\nlocal p = console.progress(1) p:finish()\n"),
            ("tests/a_test.neb", "import { test } from \"nebra:test\"\ntest(\"works\", function() end)\n"));
        (string, string)[] environment = variable == null ? [] : [(variable, value!)];

        foreach (var command in new[] { "run", "test", "repl" })
        {
            var terminal = new PseudoTerminal(80);
            terminal.Run(project.Root, command, "nebra>", ":quit\r", environment);
            Assert.True(hasColors == terminal.Written.Contains("m✓") || command == "repl", terminal.Written);
            Assert.Equal(hasColors, System.Text.RegularExpressions.Regex.IsMatch(terminal.Written, @"\e\[\d+m"));
        }
    }

    [Fact]
    public void OutputThatIsNotATerminalHasNoCodes()
    {
        using var project = new CommandLineProject(
            ("src/main.neb", """
                console.info("info") console.success("success") console.warn("warn") console.error("error") console.header("header") console.dim("dim")
                local s = console.spinner("work") s:fail("failed")
                local p = console.progress(2, "half") p:update(1) p:finish()
                console.input("Name", "x") console.confirm("Sure") console.password("Secret") console.select("One", { "a" }) console.multiselect("Many", { "a" })
                io.write("abc")
                error("oops")
                """),
            ("tests/a_test.neb", """
                import { test, describe, skip } from "nebra:test"
                describe("group", function()
                    test("works", function() end)
                    skip("skipped", function() end)
                    test("fails", function() error("no") end)
                end)
                """));

        var run = project.Run("run");
        Assert.DoesNotContain('\e', run.Output + run.Errors);
        Assert.EndsWith("abc", run.Output);
        Assert.StartsWith("nebra run: runtime error", run.Errors);
        Assert.Contains("✗ failed", run.Output);

        var test = project.Run("test");
        Assert.DoesNotContain('\e', test.Output + test.Errors);
        Assert.Contains("✗ 1 failed, 1 passed (", test.Output);
    }

    [Fact]
    public void TheSessionAsksOnALineOfItsOwn()
    {
        if (!PseudoTerminal.IsAvailable) return;

        using var project = new CommandLineProject();
        var terminal = new PseudoTerminal(80);

        terminal.Run(project.Root, "repl", "nebra>", "s = console.spinner(\"work\")\rio.write(\"abc\")\r:quit\r");

        Assert.True(terminal.HasCursor);
        Assert.Contains("abc", terminal.Lines);
    }
}
