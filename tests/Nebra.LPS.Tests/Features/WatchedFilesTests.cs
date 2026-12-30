using Nebra.LPS.Handlers;
using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;

namespace Nebra.LPS.Tests.Features;

public sealed class WatchedFilesTests
{
    [Fact]
    public async Task AnErrorWrittenToAClosedFileIsPublished()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "print(1)\n"),
            ("src/other.neb", "local count: number = 3\nprint(count)\n"));

        await session.OpenAsync("src/main.neb");
        Assert.Empty(await session.PublishedDiagnostics("src/other.neb"));

        var next = session.NextDiagnostics("src/other.neb");
        session.ChangeOnDisk(("src/other.neb", "local count: number = \"three\"\nprint(count)\n"));

        Assert.Single(await next);
    }

    [Fact]
    public async Task DeletingAFileClearsItsDiagnostics()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "print(1)\n"),
            ("src/other.neb", "local count: number = \"three\"\nprint(count)\n"));

        await session.OpenAsync("src/main.neb");
        Assert.Single(await session.PublishedDiagnostics("src/other.neb"));

        var next = session.NextDiagnostics("src/other.neb");
        session.ChangeOnDisk(("src/other.neb", null));

        Assert.Empty(await next);
    }

    [Fact]
    public async Task EditingTheProjectConfigurationTakesEffect()
    {
        const string config = "name = \"lps-test\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\noutput = \"out\"\n";
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", config),
            ("types/ambient.d.neb", "declare ambientValue: number\n"),
            ("src/main.neb", "local value: number = ambientValue\nprint(value)\n"));

        Assert.NotEmpty(await session.OpenAsync("src/main.neb"));

        var next = session.NextDiagnostics("src/main.neb");
        session.ChangeOnDisk(("nebra.toml", config + "globals = [\"types\"]\n"));

        Assert.Empty(await next);
    }

    [Theory]
    [InlineData("nebra_modules/lib")]
    [InlineData("nebra.lock")]
    public async Task APackageInstalledFromATerminalIsNoticed(string changed)
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", "name = \"app\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\noutput = \"out\"\n\n[dependencies]\nlib = \"file:../lib\"\n"),
            ("src/main.neb", "import { go } from \"lib\"\n\ngo()\n"));
        Assert.Contains(await session.OpenAsync("src/main.neb"), diagnostic => diagnostic.Code?.String == "E3001");

        Directory.CreateDirectory(session.FullPath("nebra_modules/lib/src"));
        await File.WriteAllTextAsync(session.FullPath("nebra_modules/lib/nebra.toml"), "name = \"lib\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\nentry = \"src/init.neb\"\n");
        await File.WriteAllTextAsync(session.FullPath("nebra_modules/lib/src/init.neb"), "export function go(): nil\nend\n");
        var next = session.DiagnosticsWithout("src/main.neb", "E3001");
        session.Client.Workspace.DidChangeWatchedFiles(new DidChangeWatchedFilesParams
        {
            Changes = new Container<FileEvent>(new FileEvent { Uri = session.Uri(changed), Type = FileChangeType.Created })
        });

        Assert.DoesNotContain(await next, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void TheEditorIsAskedToWatchTheInstalledPackages()
    {
        IRegistration<DidChangeWatchedFilesRegistrationOptions, DidChangeWatchedFilesCapability> handler = new WatchedFilesHandler(null!);

        var patterns = handler.GetRegistrationOptions(new DidChangeWatchedFilesCapability(), new ClientCapabilities()).Watchers!.Select(watcher => watcher.GlobPattern.Pattern);

        Assert.Equal(["**/*.neb", "**/*.toml", "**/nebra.lock", "**/nebra_modules/*", "**/nebra_modules/@*/*"], patterns);
    }
}
