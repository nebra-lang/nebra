using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>The server lives as long as its editor and ends the way the protocol describes.</summary>
public sealed class LifetimeTests
{
    [Fact]
    public async Task AnExitAfterAShutdownIsASuccess()
    {
        using var server = new ServerProcess();
        await server.InitializeAsync();

        Assert.Null((await server.RequestAsync("shutdown"))["error"]);
        server.Notify("exit");

        Assert.Equal(0, await server.ExitCodeAsync());
    }

    [Fact]
    public async Task AnExitWithoutAShutdownIsAFailure()
    {
        using var server = new ServerProcess();
        await server.InitializeAsync();

        server.Notify("exit");

        Assert.Equal(1, await server.ExitCodeAsync());
    }

    [Fact]
    public async Task AnExitBeforeInitializeEndsTheServer()
    {
        using var server = new ServerProcess();

        server.Notify("exit");

        Assert.Equal(1, await server.ExitCodeAsync());
    }

    [Fact]
    public async Task ARequestBeforeInitializeIsRefusedByItsId()
    {
        using var server = new ServerProcess();

        var response = await server.RequestAsync("textDocument/hover");

        Assert.Equal(-32002, response["error"]?["code"]?.ToObject<int>());
        Assert.Equal(-32002, (await server.RequestAsync("shutdown"))["error"]?["code"]?.ToObject<int>());

        await server.InitializeAsync();
        Assert.Null((await server.RequestAsync("shutdown"))["error"]);
        server.Notify("exit");
        Assert.Equal(0, await server.ExitCodeAsync());
    }

    [Fact]
    public async Task ANotificationBeforeInitializeIsIgnored()
    {
        using var server = new ServerProcess();
        server.Notify("textDocument/didOpen");
        server.Notify("nebra/unknown");

        var response = await server.RequestAsync("initialize", new() { ["processId"] = null, ["rootUri"] = null, ["capabilities"] = new Newtonsoft.Json.Linq.JObject() });

        Assert.NotNull(response["result"]);
    }

    [Fact]
    public async Task ASecondInitializeIsRefused()
    {
        using var server = new ServerProcess();
        await server.InitializeAsync();

        var response = await server.RequestAsync("initialize", new() { ["processId"] = null, ["rootUri"] = null, ["capabilities"] = new Newtonsoft.Json.Linq.JObject() });

        Assert.Equal(-32600, response["error"]?["code"]?.ToObject<int>());
    }

    [Fact]
    public async Task RequestsAfterAShutdownAreRefused()
    {
        using var server = new ServerProcess();
        await server.InitializeAsync();
        await server.RequestAsync("shutdown");

        var response = await server.RequestAsync("workspace/symbol", new() { ["query"] = "a" });

        Assert.Equal(-32600, response["error"]?["code"]?.ToObject<int>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheServerEndsWhenItsInputIsClosed(bool isInitialized)
    {
        using var server = new ServerProcess();
        if (isInitialized) await server.InitializeAsync(Environment.ProcessId);

        server.CloseInput();

        Assert.Equal(1, await server.ExitCodeAsync());
    }

    [Fact]
    public async Task AnExitRightBeforeTheInputIsClosedStillCounts()
    {
        using var server = new ServerProcess();
        await server.InitializeAsync();
        await server.RequestAsync("shutdown");

        server.Notify("exit");
        server.CloseInput();

        Assert.Equal(0, await server.ExitCodeAsync());
    }

    [Fact]
    public async Task TheServerEndsWithTheProcessOfItsEditor()
    {
        using var editor = new ServerProcess();
        using var server = new ServerProcess();
        await server.InitializeAsync(editor.Id);

        editor.Kill();

        Assert.Equal(1, await server.ExitCodeAsync());
    }

    [Fact]
    public async Task AnEditorThatCannotBeSeenIsNoReasonToEnd()
    {
        using var editor = new ServerProcess();
        editor.Kill();
        await editor.ExitCodeAsync();

        using var server = new ServerProcess();
        await server.InitializeAsync(editor.Id);

        Assert.Null((await server.RequestAsync("workspace/symbol", new() { ["query"] = "a" }))["error"]);
    }
}
