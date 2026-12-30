using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

public sealed class PrepareRenameTests
{
    private const string Library = "export function {|decl|}greet(): string\n    return \"hi\"\nend\n";

    /// <summary>The name the server offers to rename at <paramref name="marker"/> with its range, or null.</summary>
    private static async Task<(string Name, string Range)?> PrepareAsync(LspSession session, string marker)
    {
        var at = session.At(marker);
        var answer = await session.Client.TextDocument.PrepareRename(new PrepareRenameParams
        {
            TextDocument = at.TextDocument,
            Position = at.Position
        }, CancellationToken.None);

        var target = answer?.PlaceholderRange;
        return target == null
            ? null
            : (target.Placeholder, $"{target.Range.Start.Line}:{target.Range.Start.Character}-{target.Range.End.Line}:{target.Range.End.Character}");
    }

    [Fact]
    public async Task TheNameUnderTheCursorIsOfferedWithItsRange()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local total: number = 1\nprint(to{|inside|}tal, `{to{|text|}tal}`)\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Equal(("total", "1:6-1:11"), await PrepareAsync(session, "inside"));
        Assert.Equal(("total", "1:15-1:20"), await PrepareAsync(session, "text"));
    }

    [Fact]
    public async Task ANameImportedFromTheProjectCanBeRenamed()
    {
        await using var session = await LspSession.StartAsync(
            ("src/lib.neb", Library),
            ("src/main.neb", "import { {|import|}greet } from \"lib\"\n\nprint({|call|}greet())\n"));
        await session.OpenAsync("src/main.neb");
        await session.OpenAsync("src/lib.neb");

        Assert.Equal("greet", (await PrepareAsync(session, "import"))?.Name);
        Assert.Equal("greet", (await PrepareAsync(session, "call"))?.Name);
        Assert.Equal("greet", (await PrepareAsync(session, "decl"))?.Name);
    }

    /// <summary>The reason the server gives for not renaming what is at <paramref name="marker"/>.</summary>
    private static async Task<string> ReasonAsync(LspSession session, string marker)
    {
        return (await Assert.ThrowsAnyAsync<Exception>(() => PrepareAsync(session, marker))).Message;
    }

    [Theory]
    [InlineData("print({|cursor|}1)\n")]
    [InlineData("{|cursor|}local a = 1\nprint(a)\n")]
    [InlineData("print(\"te{|cursor|}xt\")\n")]
    [InlineData("local a: {|cursor|}number = 1\nprint(a)\n")]
    public async Task NothingElseIsOffered(string source)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", source));
        await session.OpenAsync("src/main.neb");

        Assert.Null(await PrepareAsync(session, "cursor"));
    }

    [Theory]
    [InlineData("{|cursor|}print(1)\n", "'print' belongs to the standard library")]
    [InlineData("print({|cursor|}missing)\n", "missing")]
    [InlineData("class P\n    x: number = 1\n\n    function get(): number\n        return {|cursor|}self.x\n    end\nend\n\nprint(new P():get())\n", "'self' is the receiver of the method")]
    public async Task ANameThatHasToStayIsRefusedWithTheReason(string source, string reason)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", source));
        await session.OpenAsync("src/main.neb");

        Assert.Contains(reason, await ReasonAsync(session, "cursor"));
    }

    [Fact]
    public async Task ANameOfAnInstalledPackageOrADeclarationFileStaysAsItIs()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/orm/nebra.toml", "name = \"orm\"\nversion = \"1.0.0\"\nsource = \"src\"\n"),
            ("nebra_modules/orm/src/init.neb", "export class Model\nend\n"),
            ("src/host.d.neb", "declare module \"host\"\n    function start(): nil\nend\n"),
            ("src/main.neb", "import { {|package|}Model } from \"orm\"\nimport { {|host|}start } from \"host\"\n\nstart()\nprint(new Model())\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Contains("'Model'", await ReasonAsync(session, "package"));
        Assert.Contains("'start'", await ReasonAsync(session, "host"));
    }

    [Fact]
    public async Task WhatIsOfferedIsWhatTheRenameEdits()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local function add({|parameter|}first: number, second: number): number\n    return first + second\nend\n\nfor {|loop|}index = 1, 2 do\n    print(add(index, 1))\nend\n"));
        await session.OpenAsync("src/main.neb");

        foreach (var marker in new[] { "parameter", "loop" })
        {
            Assert.NotNull(await PrepareAsync(session, marker));
            Assert.Equal(2, (await session.RenameAsync(marker, "renamed")).Count);
        }
    }
}
