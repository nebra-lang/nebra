using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Imports inside of functions and other blocks. What they do at runtime is in <c>test/programs/modules</c>.</summary>
public sealed class NestedImportTests
{
    private const string Other = "export local value = 1\nexport local more = 2\n";

    private static string Lua(Action<Config>? configure, string body)
    {
        var build = ProjectBuild.Run(configure, ("src/game/other.neb", Other), ("src/game/main.neb", $"export function run()\n{body}\nend\n"));
        Assert.Empty(build.Errors);
        return build.Lua("src/game/main.neb");
    }

    [Theory]
    [InlineData("root", "require(\"game/other\")")]
    [InlineData("package", "require(\"app/game/other\")")]
    [InlineData("relative", "require(\"./other\")")]
    public void ThePathFollowsImportPath(string importPath, string expected)
    {
        var lua = Lua(config => (config.Name, config.Code.ImportPath) = ("app", importPath), "    import { value } from \"./other\"\n    print(value)");

        Assert.Contains($"\tlocal value = {expected}.value\n", lua);
    }

    [Fact]
    public void TheStatementFollowsImportStatementAndExtension()
    {
        var lua = Lua(config => (config.Code.ImportStatement, config.Code.ImportExtension) = ("include(%s)", ".lua"), "    import * as other from \"./other\"\n    print(other.value)");

        Assert.Contains("\tlocal other = include(\"game/other.lua\")\n", lua);
    }

    [Fact]
    public void ANameNothingUsesIsNotBound()
    {
        var lua = Lua(null, "    import { value, more } from \"./other\"\n    print(more)");

        Assert.Contains("\tlocal more = require(\"game/other\").more\n", lua);
        Assert.DoesNotContain("local value", lua);
    }

    [Fact]
    public void AnImportOfAModuleOfAnotherSideIsReported()
    {
        var build = ProjectBuild.Run(config =>
            {
                config.Sides["src/server/**"] = ["server"];
                config.Sides["src/client/**"] = ["client"];
            },
            ("src/server/secret.neb", Other),
            ("src/client/ui.neb", "export function show()\n    import { value } from \"server/secret\"\n    print(value)\nend\n"));

        Assert.Equal([(DiagnosticCode.ErrImportWrongSide, 2)], build.Errors.Select(error => (error.Code, error.Span.StartLn)));
    }

    [Fact]
    public void ModulesThatNeedEachOtherInsideOfFunctionsAreNoCycle()
    {
        var build = ProjectBuild.Run(null,
            ("src/first.neb", "export function first(depth: number): number\n    import { second } from \"second\"\n    return depth == 0 and 0 or second(depth - 1) + 1\nend\n"),
            ("src/second.neb", "export function second(depth: number): number\n    import { first } from \"first\"\n    return depth == 0 and 0 or first(depth - 1) + 1\nend\n"),
            ("src/main.neb", "import { first } from \"first\"\nprint(first(3))\n"));

        Assert.Empty(build.Errors);
    }

    [Theory]
    [InlineData("if true then", "end")]
    [InlineData("while true do", "end")]
    [InlineData("repeat", "until true")]
    [InlineData("try", "catch (problem) print(problem) end")]
    public void AnImportInABlockThatRunsWithTheFileCountsForACycle(string start, string end)
    {
        var build = ProjectBuild.Run(null,
            ("src/first.neb", $"{start}\n    import {{ size }} from \"second\"\n    print(size)\n{end}\nexport local value = 1\n"),
            ("src/second.neb", "import { value } from \"first\"\nexport local size = value\n"));

        Assert.Contains(DiagnosticCode.ErrTopLevelCycle, build.Errors.Select(error => error.Code));
    }

    [Fact]
    public void ADirectoryImportIsExpandedWhereItStands()
    {
        var build = ProjectBuild.Run(null,
            ("src/parts/one.neb", "print(1)\n"),
            ("src/parts/two.neb", "print(2)\n"),
            ("src/main.neb", "print(\"start\")\nif true then\n    import \"parts/*\"\n    print(\"loaded\")\nend\n"));

        Assert.Empty(build.Errors);
        Assert.Contains("if true then\n\trequire(\"parts/one\")\n\trequire(\"parts/two\")\n\tprint(\"loaded\")\nend", build.Lua("src/main.neb"));
    }

    [Fact]
    public void AReExportInABlockIsReportedLikeAnyExport()
    {
        var build = ProjectBuild.Run(null, ("src/other.neb", Other), ("src/main.neb", "do\n    export { value } from \"other\"\nend\nprint(1)\n"));

        Assert.Equal(["an export can only stand at the top level of a file"], build.Errors.Select(error => error.Message));
    }

    [Fact]
    public async Task TheEditorKnowsAnImportInsideOfAFunction()
    {
        await using var session = await LspSession.StartAsync(
            ("src/deep/other.neb", "{|file|}export function {|declaration|}greet(): string\n    return \"hi\"\nend\nexport local extra = 1\n"),
            ("src/user/main.neb", "function run(): string\n    import { {|name|}greet } from \"deep/{|path|}other\"\n    return {|use|}greet()\nend\nprint(run())\n"),
            ("src/typing.neb", "function run()\n    import { {|typing|} } from \"deep/other\"\nend\nrun()\n"));

        Assert.Empty(await session.OpenAsync("src/user/main.neb"));
        Assert.Equal([session.Location("declaration")], await session.DefinitionAsync("use"));
        Assert.Equal([session.Location("declaration")], await session.DefinitionAsync("name"));
        Assert.Equal([session.Location("file")], await session.DefinitionAsync("path"));
        Assert.Equal(
            [session.Location("declaration"), session.Location("name"), session.Location("use")],
            await session.ReferencesAsync("use", includeDeclaration: true));

        await session.OpenAsync("src/typing.neb");
        Assert.Contains("extra", await session.CompletionLabelsAsync("typing"));
    }
}
