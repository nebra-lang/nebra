using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Function types written with a <c>...</c> at the end of their parameters.</summary>
public sealed class VarargFunctionTypeTests
{
    private static List<string> Errors(string source)
    {
        return ProjectBuild.Run(null, ("src/main.neb", source)).Errors.Select(error => $"{(int)error.Code:X4} {error.Message}").ToList();
    }

    [Theory]
    [InlineData("log(\"a\")")]
    [InlineData("log(\"a\", 1)")]
    [InlineData("log(\"a\", 1, true, \"b\")")]
    [InlineData("sum()")]
    [InlineData("sum(1, 2, 3)")]
    public void ACallTakesAnyNumberOfFurtherArguments(string call)
    {
        Assert.Empty(Errors($"local log: (text: string, ...any) -> nil = function(text: string, ...: any): nil print(text, ...) end\nlocal sum: (...number) -> number = function(...: number): number return 1 end\nprint(log, sum)\n{call}\n"));
    }

    [Fact]
    public void EveryFurtherArgumentHasTheWrittenType()
    {
        Assert.Equal(["2001 expected 'number', but got 'string'"], Errors("function run(sum: (...number) -> number): number\n    return sum(1, \"a\")\nend\nprint(run)\n"));
    }

    [Fact]
    public void AMessageShowsTheFurtherArguments()
    {
        Assert.Equal(["2001 expected 'string', but got '(string, ...any) -> nil'", "2001 expected 'string', but got '(...(number | string)) -> nil'"],
            Errors("function run(log: (string, ...any) -> nil, sum: (...(number | string)) -> nil): nil\n    local first: string = log\n    local second: string = sum\n    print(first, second)\nend\nprint(run)\n"));
    }
}
