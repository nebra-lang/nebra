using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Input that is piped in is read once, whether <c>io</c>, <c>console</c> or the REPL asks for it.</summary>
public sealed class PipedInputTests
{
    private const string Settings = "name = \"sample\"\n";

    private static string Run(string source, string input)
    {
        using var project = new CommandLine(("nebra.toml", Settings), ("src/main.neb", source)) { Input = input };
        var (exitCode, output, error) = project.Run("run");
        Assert.Equal((0, ""), (exitCode, error));
        return output;
    }

    [Theory]
    [InlineData("console.input(\"a\"), io.read(), console.input(\"b\"), io.read()", "1\n2\n3\n4\n", "1|2|3|4")]
    [InlineData("io.read(), console.input(\"a\"), io.stdin:read(\"L\"), console.input(\"b\", \"none\")", "1\n2\n3\n", "1|2|3\n|none")]
    [InlineData("io.read(\"n\"), console.input(\"a\"), io.read(2), console.input(\"b\")", "42 rest\nxyz\n", "42| rest|xy|z")]
    [InlineData("console.password(\"a\"), io.read(\"a\"), console.input(\"b\", \"none\")", "secret\n1\n2", "secret|1\n2|none")]
    [InlineData("console.input(\"a\"), console.confirm(\"b\"), io.read(0), io.read(), io.read()", "x\r\ny\nlast", "x|true||last|nil")]
    [InlineData("console.input(\"a\"), io.read(), console.input(\"b\")", "äöü\n€\n日本", "äöü|€|日本")]
    public void EveryLineIsReadOnce(string reads, string input, string expected)
    {
        var output = Run($"print(string.format(\"<{string.Join('|', reads.Split("), ").Select(_ => "%s"))}>\", {reads}))\n", input);

        Assert.EndsWith($"<{expected}>\n", output);
    }

    [Fact]
    public void ALoopOverTheLinesSharesThemWithAPrompt()
    {
        var output = Run("""
            for line in io.lines() do
                print("<" .. line .. "|" .. console.input("next", "none") .. ">")
            end
            """, "1\n2\n3\n4\n5\n");

        Assert.Equal(["<1|2>", "<3|4>", "<5|none>"], output.Split('\n').Where(line => line.StartsWith('<')));
    }

    [Fact]
    public void ATestReadsThemToo()
    {
        using var project = new CommandLine(("nebra.toml", Settings), ("src/input_test.neb", """
            import { it, expect } from "nebra:test"
            it("reads", function()
                expect(console.input("a")):toBe("1")
                expect(io.read()):toBe("2")
                expect(console.input("b")):toBe("3")
            end)
            """)) { Input = "1\n2\n3\n" };

        var (exitCode, output, error) = project.Run("test");

        Assert.True(exitCode == 0, output + error);
    }

    [Fact]
    public void TheReplHandsTheLinesBehindAnInputToIt()
    {
        using var project = new CommandLine(("nebra.toml", Settings))
        {
            Input = "a = io.read()\nfirst\nb = console.input(\"b\")\nsecond\nc = io.read(\"n\")\n7\nfor line in io.lines() do if line == \"stop\" then break end d = line end\nx\ny\nstop\n\"<\" .. a .. \"|\" .. b .. \"|\" .. c .. \"|\" .. d .. \">\"\n",
        };

        var (exitCode, output, error) = project.Run("repl");

        Assert.Equal((0, ""), (exitCode, error));
        Assert.Contains("<first|second|7|y>", output);
    }

    [Fact]
    public void TheReplReadsOnAfterAReset()
    {
        using var project = new CommandLine(("nebra.toml", Settings)) { Input = "x = 5\n:reset\nx, io.read()\nnext\n1 + 1" };

        var (exitCode, output, error) = project.Run("repl");

        Assert.Equal((0, ""), (exitCode, error));
        Assert.Contains("nil\tnext\n", output);
        Assert.Contains("nebra> 2\n", output);
    }
}
