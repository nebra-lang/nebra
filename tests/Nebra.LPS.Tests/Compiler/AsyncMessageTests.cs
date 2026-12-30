using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class AsyncMessageTests
{
    private static Diagnostic Error(string main) =>
        Assert.Single(ProjectBuild.Run(_ => { }, ("src/main.neb", main)).Errors);

    [Theory]
    [InlineData("async function load(): number return 1 end\nprint(load())\n", "'load' is async, so calling it gives no value")]
    [InlineData("class Store\n    async function get(): number return 1 end\nend\nlocal store = new Store()\nprint(store:get())\n", "'store:get' is async, so calling it gives no value")]
    public void TheValueOfACallWithoutAwaitIsExplained(string main, string message)
    {
        var error = Error(main);

        Assert.Equal(DiagnosticCode.ErrMissingAwait, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Contains("write 'await' before the call", error.Help);
    }

    [Fact]
    public void AnAwaitedCallCountsTheArgumentsWithoutTheCallback()
    {
        var error = Error("local function get(url: string, callback: (string) -> nil): nil callback(url) end\nasync function main(): nil\n    await get()\nend\nmain()\n");

        Assert.Equal(DiagnosticCode.ErrFuncParamMismatch, error.Code);
        Assert.Contains("takes 1 argument(s), but 0", error.Message);
    }

    [Theory]
    [InlineData("load(1, 5)\n", "expected '((string) -> nil) | nil', but got 'number'")]
    [InlineData("load(1, function(count: number) end)\n", "expected '((string) -> nil) | nil', but got '(number) -> nil'")]
    public void TheCallbackForTheResultIsExplained(string call, string message)
    {
        var error = Error("async function load(id: number): string return \"\" end\n" + call);

        Assert.Equal(DiagnosticCode.ErrTypeMismatch, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Contains("a call of an async function without 'await' takes a function for its result after its arguments", error.Notes!);
    }

    [Fact]
    public void AnAwaitedCallHasOnePlaceForTheCallback()
    {
        var error = Error("class A\n    async function load(id: number): number return id end\nend\nclass B\n    async function load(id: number, limit: number?): number return id end\nend\n"
            + "async function use(source: A | B)\n    print(await source:load(1))\nend\n");

        Assert.Equal(DiagnosticCode.ErrAwaitDifferentFunctions, error.Code);
        Assert.Equal("'await' cannot call 'source:load', which may be functions with a different number of parameters before the callback", error.Message);
        Assert.Contains("for example with 'is'", error.Help);
    }

    [Fact]
    public void AnAsyncFunctionIsNamedAsSuchWhereAValueIsExpected()
    {
        var error = Error("async function double(x: number): number return x * 2 end\nlocal plain: (number) -> number = double\nprint(plain)\n");

        Assert.Equal("expected '(number) -> number', but got 'async (number) -> number'", error.Message);
    }
}
