using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>
/// What <c>nebra compile</c> leaves behind when it is interrupted. A script takes the place of the
/// .NET SDK, so that publishing takes as long as a test needs and uses no network.
/// </summary>
public sealed class InterruptedCompileTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new() { UsesOwnProgram = true };

    public InterruptedCompileTests()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\n");
        _workspace.Write("app/src/main.neb", "print(1)\n");
        Directory.CreateDirectory(_workspace.PathOf("temporary"));
    }

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("INT")]
    [InlineData("TERM")]
    [InlineData("HUP")]
    public void ASignalRemovesTheTemporaryDirectoryAndEndsPublishing(string signal)
    {
        if (OperatingSystem.IsWindows()) return;

        UseSdk("for step in $(seq 100); do mkdir -p obj/more; echo x > obj/more/$RANDOM; echo $$ > \"$STARTED\"; sleep 0.05; done");
        using var command = _workspace.Begin("app", "compile");
        command.WaitForFile("../started");

        command.Signal(signal);

        Assert.True(command.WaitForExit() > 128, command.Output + command.Errors);
        Assert.DoesNotContain("dotnet publish failed", command.Errors);
        Assert.Empty(Directory.GetFileSystemEntries(_workspace.PathOf("temporary"), "nebra-compile-*"));
        Assert.False(Directory.Exists($"/proc/{_workspace.Read("started").Trim()}"));
    }

    [Fact]
    public void AnIgnoredSignalDoesNotLeaveTheCommandWaiting()
    {
        if (OperatingSystem.IsWindows()) return;

        UseSdk("echo $$ > \"$STARTED\"; sleep 10");
        using var command = _workspace.BeginIgnoring("TERM", "app", "compile");
        command.WaitForFile("../started");

        command.Signal("TERM");

        Assert.Equal(1, command.WaitForExit());
        Assert.Empty(Directory.GetFileSystemEntries(_workspace.PathOf("temporary"), "nebra-compile-*"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ACommandThatEndsRemovesTheTemporaryDirectory(int exitCode)
    {
        if (OperatingSystem.IsWindows()) return;

        UseSdk($"cp Launcher.csproj \"$STARTED\"; mkdir publish; echo binary > publish/app; exit {exitCode}");

        Assert.Equal(exitCode, _workspace.Run("app", "compile").ExitCode);

        Assert.Empty(Directory.GetFileSystemEntries(_workspace.PathOf("temporary"), "nebra-compile-*"));
        Assert.Contains("<NuGetAudit>false</NuGetAudit>", _workspace.Read("started"));
    }

    [Fact]
    public void TheDirectoryIsKeptOnRequest()
    {
        if (OperatingSystem.IsWindows()) return;

        UseSdk("exit 1");

        Assert.Contains("temp dir retained at", _workspace.Run("app", "compile", "--keep-build").Output);
        Assert.Single(Directory.GetFileSystemEntries(_workspace.PathOf("temporary"), "nebra-compile-*"));
    }

    /// <summary>Lets <c>dotnet publish</c> run <paramref name="publish"/> in the working directory of the build.</summary>
    private void UseSdk(string publish)
    {
        var script = _workspace.PathOf("sdk/dotnet");
        _workspace.Write("sdk/dotnet", $"#!/bin/bash\nif [ \"$1\" != publish ]; then echo '10.0.100 [/sdk]'; exit 0; fi\n{publish}\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _workspace.Set("PATH", $"{_workspace.PathOf("sdk")}:{Environment.GetEnvironmentVariable("PATH")}");
        _workspace.Set("TMPDIR", _workspace.PathOf("temporary"));
        _workspace.Set("STARTED", _workspace.PathOf("started"));
    }
}
