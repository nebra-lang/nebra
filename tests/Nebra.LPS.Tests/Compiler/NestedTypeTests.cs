using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>
/// Types holding the same parts twice on every level: written out they double in length each time, so nothing
/// may go through them place by place.
/// </summary>
public sealed class NestedTypeTests
{
    private const int Levels = 60;
    private const int TimeLimit = 60_000;

    private static string Nested(string name, string start, string rest = "", string prefix = "") =>
        string.Join("\n", Enumerable.Range(0, Levels).Select(level => level == 0
            ? $"{prefix}local {name}0 = {start}"
            : $"{prefix}local {name}{level} = {{ l = {name}{level - 1}, r = {name}{level - 1}{rest} }}")) + "\n";

    private static Task<ProjectBuild> BuildAsync(string source) =>
        Task.Run(() => ProjectBuild.Run(config => config.Target = LuaVersion.Lua54, ("src/main.neb", source)));

    [Theory(Timeout = TimeLimit)]
    [InlineData("a59 = b59")]
    [InlineData("print({ a59, b59 })")]
    [InlineData("local either = os.time() > 0 and a59 or b59 print(either)")]
    public async Task TablesAreComparedAndJoined(string statement)
    {
        var build = await BuildAsync(Nested("a", "{ x = 1 }") + Nested("b", "{ x = 1, y = 2 }", ", extra = 1") + statement);

        Assert.Empty(build.Errors);
    }

    [Fact(Timeout = TimeLimit)]
    public async Task AMistakeIsShownInAReadableLength()
    {
        var build = await BuildAsync(Nested("a", "{ x = 1 }") + Nested("b", "{ x = \"1\" }") + "a59 = b59");

        var error = Assert.Single(build.Errors);
        Assert.Equal(DiagnosticCode.ErrTypeMismatch, error.Code);
        Assert.StartsWith("expected '{ l: { l: ", error.Message);
        Assert.InRange(error.Message.Length, 100, 2100);
    }

    [Fact(Timeout = TimeLimit)]
    public async Task ADeclarationWritesSmallTablesInFull()
    {
        var build = await BuildAsync(Nested("a", "{ x = 1 }", prefix: "export "));

        Assert.Empty(build.Errors);
        var declaration = (string)build.Compiler.Cache["GeneratedDeclarations"]!;
        Assert.Contains("a1: { l: { x: number }, r: { x: number } }", declaration);
        Assert.Contains("a59: table", declaration);
        Assert.InRange(declaration.Length, 1000, 1_000_000);
    }
}
