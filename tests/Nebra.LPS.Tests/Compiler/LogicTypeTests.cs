using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The types of <c>and</c> and <c>or</c>: the falsy or truthy part of the left side, or the right side.</summary>
public sealed class LogicTypeTests
{
    private const string Declarations = """
        class Unfit
            unfit = 1
        end
        enum Level
            Low
        end
        local function flag(): boolean return true end
        local function text(): string? return nil end
        local function truth(): boolean? return nil end
        local function mode(): "on" | false return "on" end

        """;

    private static string TypeOf(string expression, bool strictNil = false)
    {
        var result = ProjectBuild.Run(config => config.Rules.StrictNil = strictNil, ("src/main.neb", $"{Declarations}local value = {expression}\nlocal unfit: Unfit = value\n"));
        var error = Assert.Single(result.Compiler.Diagnostics.Diagnostics);
        Assert.Equal(DiagnosticCode.ErrTypeMismatch, error.Code);
        return error.Message["expected 'Unfit', but got '".Length..^1];
    }

    [Theory]
    [InlineData("flag() and \"a\"", "false | string")]
    [InlineData("text() and 5", "number | nil")]
    [InlineData("truth() and \"a\"", "false | string | nil")]
    [InlineData("flag() and text()", "false | string | nil")]
    [InlineData("flag() and flag()", "boolean")]
    [InlineData("flag() and Level.Low", "false | Level")]
    [InlineData("not flag() and \"a\"", "false | string")]
    [InlineData("flag() and \"a\" and 5", "false | number")]
    [InlineData("mode() and 5", "false | number")]
    [InlineData("\"a\" and 5", "number")]
    [InlineData("Level.Low and 5", "number")]
    [InlineData("flag() and error(\"a\")", "false")]
    public void AndGivesTheFalsyPartOfTheLeftSideOrTheRightOne(string expression, string type)
    {
        Assert.Equal(type, TypeOf(expression));
        Assert.Equal(type, TypeOf(expression, strictNil: true));
    }

    [Theory]
    [InlineData("flag() or \"a\"", "true | string")]
    [InlineData("truth() or 5", "true | number")]
    [InlineData("flag() or flag()", "boolean")]
    [InlineData("truth() or false", "boolean")]
    [InlineData("mode() or 5", "\"on\" | number")]
    [InlineData("flag() and \"a\" or 5", "string | number")]
    [InlineData("flag() and text() or 5", "string | number")]
    [InlineData("(nil or text()) or 5", "string | number")]
    [InlineData("(flag() and \"a\") or error(\"a\")", "string")]
    [InlineData("(flag() and \"a\") ?? 5", "false | string | number")]
    public void OrGivesTheTruthyPartOfTheLeftSideOrTheRightOne(string expression, string type)
    {
        Assert.Equal(type, TypeOf(expression));
        Assert.Equal(type, TypeOf(expression, strictNil: true));
    }

    [Fact]
    public async Task HoverShowsWhatAVariableMayHold()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local function flag(): boolean return true end\nlocal {|name|}name = flag() and \"a\"\nif {|condition|}name then print({|use|}name) end\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Contains("name: false | string", await session.HoverAsync("name"));
        Assert.Contains("name: false | string", await session.HoverAsync("condition"));
        Assert.Contains("name: string", await session.HoverAsync("use"));
    }
}
