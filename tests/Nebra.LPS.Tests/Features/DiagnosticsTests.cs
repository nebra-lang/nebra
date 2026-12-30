using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

public sealed class DiagnosticsTests
{
    [Fact]
    public async Task CleanFilePublishesNoDiagnostics()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local count: number = 3\nprint(count)\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task TypeMismatchIsReportedWhereTheCompilerReportsIt()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local {|name|}count: number = \"three\"\nprint(count)\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");

        var error = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(session.Marker("name").Position, error.Range.Start);
        Assert.Equal(new Position(0, 19), error.Range.End);
    }

    [Fact]
    public async Task AnUnfinishedStatementAtTheEndReportsALocatedSyntaxError()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local count: number = 3\ncount:\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");

        var error = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("end of file", error.Message);
        Assert.True(error.Range.Start.Line > 0);
    }

    [Theory]
    [InlineData("interface A\n    x: string = \"\"\n    y: number\nend\nclass Y implements A\n    x: string = \"a\"\n    y: number = 1\nend\n")]
    [InlineData("class A\n    : number\n    : string\nend\nprint(A)\n")]
    [InlineData("class A\n    set (first: number, second: number) end\nend\nprint(A)\n")]
    [InlineData("local x: = 2\nprint(x)\n")]
    public async Task ASyntaxErrorIsNotFollowedByMessagesAboutWhatItLeavesOut(string source)
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", "name = \"app\"\ntarget = \"5.4\"\npreset = \"strict\"\n"), ("src/main.neb", source));

        var diagnostics = await session.OpenAsync("src/main.neb");

        Assert.All(diagnostics, diagnostic => Assert.StartsWith("E0", diagnostic.Code?.String));
    }

    [Fact]
    public async Task DeclarationsFromAnInstalledDependencyResolve()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/dep/nebra.toml", "name = \"dep\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\ntypes_only = true\n"),
            ("nebra_modules/dep/src/dep.d.neb", "declare function depAnswer(): number\n"),
            ("src/main.neb", "local value: number = depAnswer()\nprint(value)\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task ErrorsInFilesNeverOpenedArePublished()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "print(1)\n"),
            ("src/other.neb", "local count: number = \"three\"\nprint(count)\n"));

        await session.OpenAsync("src/main.neb");
        var diagnostics = await session.PublishedDiagnostics("src/other.neb");

        Assert.Single(diagnostics);
    }

    [Fact]
    public async Task UnknownAnnotationsAreReportedLikeTheBuildReportsThem()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "@doesNotExist\nlocal function helper(): nil\nend\n\nhelper()\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");

        var error = Assert.Single(diagnostics);
        Assert.Contains("doesNotExist", error.Message);
    }

    [Fact]
    public async Task ImportersKeepResolvingWhileTheImportedFileDoesNotParse()
    {
        await using var session = await LspSession.StartAsync(
            ("src/lib.neb", "export function answer(): number\n    return 42\nend\n"),
            ("src/main.neb", "import { answer } from \"lib\"\n\nlocal value: number = answer()\nprint(value)\n"));

        await session.OpenAsync("src/lib.neb");
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        var broken = await session.ChangeAsync("src/lib.neb", "export function answer(): number\n    return )\nend\n", 2);

        Assert.NotEmpty(broken);
        Assert.Empty(await session.PublishedDiagnostics("src/main.neb"));
    }

    [Fact]
    public async Task EditingAFileRepublishesItsDiagnostics()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local count: number = 3\nprint(count)\n"));

        await session.OpenAsync("src/main.neb");
        var broken = await session.ChangeAsync("src/main.neb", "local count: number = \"three\"\nprint(count)\n", 2);
        var fixedAgain = await session.ChangeAsync("src/main.neb", "local count: number = 4\nprint(count)\n", 3);

        Assert.Single(broken);
        Assert.Empty(fixedAgain);
    }

    [Fact]
    public async Task ChangingAnImportedModuleRechecksItsOpenImporter()
    {
        await using var session = await LspSession.StartAsync(
            ("src/lib.neb", "export function answer(): number\n    return 42\nend\n"),
            ("src/main.neb", "import { answer } from \"lib\"\n\nlocal value: number = answer()\nprint(value)\n"));

        await session.OpenAsync("src/lib.neb");
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        var importer = session.NextDiagnostics("src/main.neb");
        await session.ChangeAsync("src/lib.neb", "export function answer(): string\n    return \"42\"\nend\n", 2);

        Assert.Single(await importer);
    }
}
