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

    [Theory]
    [InlineData("function() end", true)]
    [InlineData("function(a: number) print(a) end", true)]
    [InlineData("function(a: number, b: number?) print(a, b) end", true)]
    [InlineData("function(a, b, c) print(a, b, c) end", true)]
    [InlineData("function(...: number) print(...) end", true)]
    [InlineData("function(...: any) print(...) end", true)]
    [InlineData("function(a: string) print(a) end", false)]
    [InlineData("function(a: number, b: string) print(a, b) end", false)]
    [InlineData("function(...: string) print(...) end", false)]
    public void ACallbackFitsWhenEachOfItsParametersTakesTheFurtherArguments(string callback, bool fits)
    {
        var errors = Errors($"function run(callback: (...number) -> nil): nil\n    callback(1, 2)\nend\nrun({callback})\n");

        Assert.Equal(fits, errors.Count == 0);
    }

    [Fact]
    public void TheTypeOfTheFurtherArgumentsMayBeGeneric()
    {
        Assert.Empty(Errors("class Event<T>\n    function send(...: T): nil\n    end\n    function on(handler: (...T) -> nil): nil\n    end\nend\nlocal function use(event: Event<number>): nil\n    event:send(1, 2)\n    event:on(function(a: number, b: number) print(a, b) end)\nend\nprint(use)\n"));
        Assert.Equal(["2001 expected 'number', but got 'string'", "2001 expected '(...number) -> nil', but got '(string) -> nil'"],
            Errors("class Event<T>\n    function send(...: T): nil\n    end\n    function on(handler: (...T) -> nil): nil\n    end\nend\nlocal function use(event: Event<number>): nil\n    event:send(1, \"a\")\n    event:on(function(a: string) print(a) end)\nend\nprint(use)\n"));
    }
}
