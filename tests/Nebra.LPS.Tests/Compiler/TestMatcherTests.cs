using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What the assertions of <c>nebra:test</c> accept, and where they report what they do not.</summary>
public sealed class TestMatcherTests
{
    private const string Prelude = """
        import { test, expect } from "nebra:test"
        class Action
            operator ()(): nil error("called") end
        end
        local raises = function()
            error(setmetatable({ message = "broken" }, { __tostring = function() return "Problem!" end }))
        end

        """;

    private static (int ExitCode, string Output, string Error) RunTest(string statement)
    {
        using var project = new CommandLine(("nebra.toml", "name = \"sample\"\n"), ("tests/sample.neb", Prelude + $"test(\"it\", function()\n    {statement}\nend)\n"));
        return project.Run("test");
    }

    [Theory]
    [InlineData("expect(raises):toThrow(\"broken\")")]
    [InlineData("expect(raises):toThrow(\"Problem!\")")]
    [InlineData("expect(function() error({ message = 404 }) end):toThrow(\"404\")")]
    [InlineData("expect(function() error({}) end):toThrow(\"table\")")]
    [InlineData("expect(new Action()):toThrow(\"called\")")]
    [InlineData("expect(new Action()):toThrow()")]
    [InlineData("expect(math.huge):toBeNear(math.huge)")]
    [InlineData("expect(\"abc\"):toHaveLength(3)")]
    [InlineData("expect(\"a1\"):toMatch(\"%d\")")]
    public void AMatcherAcceptsWhatItsDocumentationSays(string statement)
    {
        var (exitCode, output, error) = RunTest(statement);

        Assert.True(exitCode == 0, output + error);
    }

    [Theory]
    [InlineData("expect(raises):toThrow(\"other\")", "expected error to contain \"other\", got \"Problem!\" with the message \"broken\"")]
    [InlineData("expect(function() error({}) end):toThrow(\"nil\")", "expected error to contain \"nil\", got \"(error object is a table value)\"")]
    [InlineData("expect({}):toThrow()", "toThrow requires a function or a callable table, got {}")]
    [InlineData("expect(nil):toThrow()", "toThrow requires a function or a callable table, got nil")]
    [InlineData("expect(raises):toThrow({} as any)", "toThrow requires the text the error contains, got {}")]
    [InlineData("expect(nil):toHaveLength(1)", "toHaveLength requires a string or a list, got nil")]
    [InlineData("expect(5):toHaveLength(1)", "toHaveLength requires a string or a list, got 5")]
    [InlineData("expect(\"a\"):toMatch(\"[a\")", "toMatch requires a Lua pattern: malformed pattern (missing ']')")]
    [InlineData("expect(1):toBeNear(1, \"a\" as any)", "toBeNear requires numbers")]
    [InlineData("expect(math.huge):toBeNear(-math.huge)", "expected inf to be within 1e-09 of -inf")]
    [InlineData("expect(nil):toContain(1)", "toContain requires string or table")]
    [InlineData("expect(nil):toMatch(\"a\")", "toMatch requires a string")]
    public void AMatcherReportsTheLineOfTheTest(string statement, string error)
    {
        var (exitCode, output, _) = RunTest(statement);

        Assert.Equal(1, exitCode);
        Assert.Contains($"    tests/sample.neb:{Prelude.Count(character => character == '\n') + 2}: {error}", output);
    }
}
