using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

/// <summary>Mistakes in <c>nebra.toml</c> are shown where they are, and the last configuration that worked stays in use.</summary>
public sealed class ConfigurationTests
{
    private const string Strict = "name = \"test\"\n\n[rules]\nstrict_nil = true\n";
    private const string Source = "local text: string = nil\nprint(text)\n";

    private static Task<LspSession> StartAsync(string config, params (string Path, string Text)[] files)
    {
        return LspSession.StartAsync([("nebra.toml", config), ("src/main.neb", Source), .. files]);
    }

    [Theory]
    [InlineData("name = \"test\"\n[[[broken\n", 1, "Unexpected token")]
    [InlineData("name = \"test\"\ntarget = \"9.9\"\n", 1, "Invalid Lua version string: '9.9'")]
    [InlineData("name = \"test\"\n\n[code]\nindex_base = \"one\"\n", 3, "'code.index_base' has to be a whole number")]
    public async Task ABrokenConfigurationIsReportedAndNotUsed(string broken, int line, string message)
    {
        await using var session = await StartAsync(Strict);
        Assert.Contains(await session.OpenAsync("src/main.neb"), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var published = session.NextDiagnostics("nebra.toml");
        session.ChangeOnDisk(("nebra.toml", broken));

        var diagnostic = Assert.Single(await published);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(line, diagnostic.Range.Start.Line);
        Assert.StartsWith(message, diagnostic.Message);
        Assert.StartsWith($"nebra.toml, line {line + 1}: {message}", (await session.NextMessageAsync()).Message);
        Assert.Contains(await session.ChangeAsync("src/main.neb", Source, version: 2), other => other.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task ARepairedConfigurationIsUsedAgain()
    {
        await using var session = await StartAsync("[[[broken\n");
        Assert.Single(await session.PublishedDiagnostics("nebra.toml"));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        var config = session.NextDiagnostics("nebra.toml");
        var source = session.NextDiagnostics("src/main.neb");
        session.ChangeOnDisk(("nebra.toml", Strict));

        Assert.Empty(await config);
        Assert.NotEmpty(await source);
    }

    [Fact]
    public async Task ASettingWithoutEffectIsAWarning()
    {
        await using var session = await StartAsync("name = \"test\"\n\n[rules]\nstrict_nill = true\n");

        var diagnostic = Assert.Single(await session.PublishedDiagnostics("nebra.toml"));

        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(new Position(3, 0), diagnostic.Range.Start);
        Assert.Contains("strict_nil", diagnostic.Message);
    }

    [Fact]
    public async Task AChangedFileTheConfigurationExtendsIsReadAgain()
    {
        await using var session = await StartAsync("extends = [\"base.toml\"]\n", ("base.toml", "name = \"test\"\n"));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        var strict = session.NextDiagnostics("src/main.neb");
        var repaired = session.NextDiagnostics("base.toml");
        session.ChangeOnDisk(("base.toml", Strict));
        Assert.NotEmpty(await strict);
        Assert.Empty(await repaired);

        var broken = session.NextDiagnostics("base.toml");
        session.ChangeOnDisk(("base.toml", "target = \"9.9\"\n"));
        Assert.Contains("9.9", Assert.Single(await broken).Message);
    }

    [Fact]
    public async Task AMissingFileToExtendIsNoticedWhenItAppears()
    {
        await using var session = await StartAsync("extends = [\"base.toml\"]\n");
        Assert.Contains("does not exist", Assert.Single(await session.PublishedDiagnostics("nebra.toml")).Message);

        var published = session.NextDiagnostics("nebra.toml");
        session.ChangeOnDisk(("base.toml", Strict));

        Assert.Empty(await published);
    }

    [Fact]
    public async Task NothingIsCompiledWithABrokenConfiguration()
    {
        await using var session = await StartAsync("target = \"9.9\"\n");
        await session.OpenAsync("src/main.neb");
        await session.NextMessageAsync();

        var message = await CompileCommandTests.CompileAsync(session, "src/main.neb");

        Assert.Equal(MessageType.Error, message.Type);
        Assert.EndsWith(" in nebra.toml, line 1", message.Message);
        Assert.False(Directory.Exists(session.FullPath("out")));
    }
}
