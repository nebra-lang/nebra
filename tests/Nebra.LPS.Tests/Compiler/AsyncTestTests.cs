using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Async tests and hooks run by <c>nebra test</c>, which have to come to their end to count as passed.</summary>
public sealed class AsyncTestTests
{
    private const string Prelude = """
        import { test, describe, beforeEach, afterEach, expect } from "nebra:test"
        local waiting: ((number) -> nil)[] = {}
        local function later(callback: (number) -> nil): nil
            table.insert(waiting, callback)
        end
        local function now(callback: (number) -> nil): nil
            callback(1)
        end
        local function continueAll(): nil
            local callbacks = waiting
            waiting = {}
            for _, callback in ipairs(callbacks) do callback(3) end
        end

        """;

    private static readonly int LinesBefore = Prelude.Count(character => character == '\n');

    private const string NotFinished = "did not finish: it is still waiting at an `await`";

    private static (int ExitCode, string Output, string Error) RunTests(string content, string settings = "")
    {
        using var project = new CommandLine(("nebra.toml", "name = \"sample\"\n" + settings), ("tests/sample.neb", Prelude + content));
        return project.Run("test");
    }

    /// <summary>An error as it is reported for a line of the content.</summary>
    private static string At(int line, string error) => $"tests/sample.neb:{LinesBefore + line}: {error}";

    [Theory]
    [InlineData("")]
    [InlineData("[mangle]\nenabled = true\nmangle_top_level = true\nkeep_function_names = false\n")]
    [InlineData("minify = true\n")]
    public void ATestThatStillWaitsFailsAndTheOneContinuingItDoesNot(string settings)
    {
        var (exitCode, output, _) = RunTests("""
            test("waits", async function()
                expect(await later()):toBe(2)
            end)
            test("continues", function() continueAll() end)
            """, settings);

        Assert.Equal(1, exitCode);
        Assert.Contains("✗ waits", output);
        Assert.Contains(At(1, "the test " + NotFinished), output);
        Assert.Contains("✓ continues", output);
        Assert.DoesNotContain("expected 3 to be 2", output);
        Assert.Contains("✗ 1 failed, 1 passed", output);
    }

    [Fact]
    public void ATestThatFinishesIsJudgedByWhatItDid()
    {
        var (exitCode, output, _) = RunTests("""
            test("at once", async function() expect(await now()):toBe(1) end)
            test("without waiting", async function() expect(1):toBe(1) end)
            test("wrong", async function() expect(await now()):toBe(2) end)
            test("raises", async function() error("broken") end)
            async function deeper(): number return await now() end
            test("deeper", async function() expect(await deeper()):toBe(1) end)
            """);

        Assert.Equal(1, exitCode);
        foreach (var name in new[] { "at once", "without waiting", "deeper" }) Assert.Contains("✓ " + name, output);
        Assert.Contains(At(3, "expected 1 to be 2"), output);
        Assert.Contains(At(4, "broken"), output);
        Assert.DoesNotContain("did not finish", output);
    }

    [Fact]
    public void WhatContinuesATestMayBeAHookOfIt()
    {
        var (exitCode, output, _) = RunTests("""
            afterEach(function() continueAll() end)
            test("right", async function() expect(await later()):toBe(3) end)
            test("wrong", async function() expect(await later()):toBe(4) end)
            """);

        Assert.Equal(1, exitCode);
        Assert.Contains("✓ right", output);
        Assert.Contains(At(3, "expected 3 to be 4"), output);
        Assert.DoesNotContain("did not finish", output);
    }

    [Theory]
    [InlineData("beforeEach(async function() await later() end)", "the beforeEach hook " + NotFinished, false)]
    [InlineData("afterEach(async function() await later() end)", "the afterEach hook " + NotFinished, true)]
    [InlineData("beforeEach(async function() await now() error(\"hook broke\") end)", "hook broke", false)]
    [InlineData("afterEach(async function() await now() error(\"hook broke\") end)", "hook broke", true)]
    public void AnAsyncHookFailsTheTest(string hook, string error, bool isBodyRun)
    {
        var (exitCode, output, _) = RunTests(hook + "\ntest(\"body\", function() print(\"body ran\") end)\n");

        Assert.Equal(1, exitCode);
        Assert.Contains(At(1, error), output);
        Assert.Equal(isBodyRun, output.Contains("body ran", StringComparison.Ordinal));
        Assert.Contains("✗ 1 failed, 0 passed", output);
    }

    [Fact]
    public void AnAsyncHookThatFinishesLetsTheTestPass()
    {
        var (exitCode, output, _) = RunTests("""
            local value = 0
            beforeEach(async function() value = await now() end)
            test("body", function() expect(value):toBe(1) end)
            """);

        Assert.True(exitCode == 0, output);
    }

    [Fact]
    public void AnAsyncGroupHasToFinish()
    {
        var (exitCode, output, _) = RunTests("""
            describe("group", async function()
                test("first", function() end)
                await later()
                test("second", function() end)
            end)
            """);

        Assert.Equal(1, exitCode);
        Assert.Contains("the group " + NotFinished, output);
        Assert.Contains("✗ 1 failed, 1 passed", output);
    }

    [Fact]
    public void AsyncFunctionsWithFurtherParametersFinishAsWell()
    {
        var (exitCode, output, _) = RunTests("""
            test("optional", async function(count: number?) expect(count):toBeNil() expect(await now()):toBe(1) end)
            test("any number", async function(...) expect(select("#", ...)):toBe(0) await now() end)
            test("any number waiting", async function(...) await later() end)
            test("plain optional", function(count: number?) expect(count):toBeNil() end)
            test("plain any number", function(...) expect(select("#", ...)):toBe(0) end)
            """);

        Assert.Equal(1, exitCode);
        Assert.Contains(At(3, "the test " + NotFinished), output);
        Assert.Contains("✗ 1 failed, 4 passed", output);
    }

    [Fact]
    public void EndingTheProcessFailsAnAsyncTest()
    {
        var (exitCode, output, _) = RunTests("test(\"ends\", async function() await now() pcall(os.exit, 0) end)\n");

        Assert.Equal(1, exitCode);
        Assert.Contains("which would have ended the test run", output);
    }
}
