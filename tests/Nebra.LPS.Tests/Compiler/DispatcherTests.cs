using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The function under the plain name of overloads, which picks one by the arguments it receives.</summary>
public sealed class DispatcherTests
{
    private static string Lua(params string[] lines)
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", string.Join("\n", lines) + "\n"));
        Assert.Empty(build.Compiler.Diagnostics.Diagnostics.Select(diagnostic => diagnostic.Message));
        return build.Lua("src/main.neb").Replace("\r\n", "\n");
    }

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    [Fact]
    public void OnlyWhatTellsOverloadsApartIsTested()
    {
        Assert.Contains(Lines(
            "function f(...)",
            "\tlocal __a1, __a2 = ...",
            "\tif type(__a1) == \"string\" then",
            "\t\treturn f__string(...)",
            "\telseif type(__a1) == \"number\" and type(__a2) == \"string\" then",
            "\t\treturn f__number_string(...)",
            "\telseif type(__a1) == \"number\" then",
            "\t\treturn f__number(...)",
            "\tend",
            "\terror(\"no overload of 'f' takes these arguments\", 2)",
            "end"),
            Lua(
                "function f(value: number): nil end",
                "function f(value: string): nil end",
                "function f(value: number, text: string): nil end"));
    }

    [Fact]
    public void AnOverloadTakingEverythingNeedsNoTestAndLeavesNoError()
    {
        Assert.Contains(Lines(
            "function f(...)",
            "\tlocal __n = select(\"#\", ...)",
            "\tlocal __a1 = ...",
            "\tif __n == 1 and type(__a1) == \"number\" then",
            "\t\treturn f__number(...)",
            "\telse",
            "\t\treturn f__varargs(...)",
            "\tend",
            "end"),
            Lua("function f(value: number): nil end", "function f(...: any): nil end"));
    }

    [Theory]
    [InlineData("function f(call: (number) -> nil) end\nfunction f(call: (string) -> nil) end\n", "the overload 'f((string) -> nil)' takes the same arguments at runtime as 'f((number) -> nil)'")]
    [InlineData("class C\n    static function m(list: { a: number }) end\n    static function m(list: { b: number }) end\nend\n", "the overload 'm({ b: number })' takes the same arguments at runtime as 'm({ a: number })'")]
    [InlineData("class C\n    constructor(call: () -> number) end\n    constructor(call: () -> string) end\nend\n", "the overload 'constructor(() -> string)' takes the same arguments at runtime as 'constructor(() -> number)'")]
    public void OverloadsNothingTellsApartAtRuntimeAreReported(string source, string message)
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", source));

        var error = Assert.Single(build.Errors);
        Assert.Equal((DiagnosticCode.ErrOverloadAlikeAtRuntime, message), (error.Code, error.Message));
    }
}
