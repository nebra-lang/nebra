using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

public sealed class TrampolineTests
{
    private static string NewHome() => Directory.CreateTempSubdirectory("nebra-home").FullName;

    [Fact]
    public void UseSelectsABuildByItsDirectoryAndUnuseForgetsIt()
    {
        var home = NewHome();
        var build = Directory.CreateTempSubdirectory("nebra-build").FullName;
        var assembly = Path.Combine(build, "nebra.dll");
        File.WriteAllText(assembly, "");

        Assert.Equal(0, Trampoline.RunUse([build], home));
        Assert.Equal(assembly, Trampoline.ReadTarget(home));

        Assert.Equal(0, Trampoline.RunUnuse(home));
        Assert.Null(Trampoline.ReadTarget(home));
    }

    [Fact]
    public void UseRejectsAPathWithoutANebraBuild()
    {
        var home = NewHome();

        Assert.Equal(1, Trampoline.RunUse([Directory.CreateTempSubdirectory("nebra-empty").FullName], home));
        Assert.Null(Trampoline.ReadTarget(home));
    }

    [Theory]
    [InlineData("use")]
    [InlineData("unuse")]
    [InlineData("upgrade")]
    [InlineData("check")]
    public void CommandsThatManageTheInstallationAreNeverForwarded(string command)
    {
        var home = NewHome();
        File.WriteAllText(Path.Combine(home, "override"), "/missing/nebra");

        Assert.Null(Trampoline.TryForward([command], home));
    }

    [Fact]
    public void AMissingTargetFailsInsteadOfRunningTheInstalledVersion()
    {
        var home = NewHome();
        File.WriteAllText(Path.Combine(home, "override"), "/missing/nebra");

        Assert.Equal(1, Trampoline.TryForward(["build"], home));
    }

    [Fact]
    public void WithoutASelectedBuildTheCallIsHandledHere()
    {
        Assert.Null(Trampoline.TryForward(["build"], NewHome()));
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("other.dll")]
    [InlineData("nebra")]
    public void UseRejectsAFileThatIsNotNebra(string name)
    {
        var home = NewHome();
        var file = Path.Combine(Directory.CreateTempSubdirectory("nebra-build").FullName, name);
        File.WriteAllText(file, "#!/bin/sh\necho 1.0\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        Assert.Equal(1, Trampoline.RunUse([file], home));
        Assert.Equal(1, Trampoline.RunUse([Path.GetDirectoryName(file)!], home));
        Assert.Null(Trampoline.ReadTarget(home));
    }

    [Fact]
    public void UseSelectsAnExecutableOfAnyName()
    {
        if (OperatingSystem.IsWindows()) return;

        var home = NewHome();
        var file = Path.Combine(Directory.CreateTempSubdirectory("nebra-build").FullName, "nebra-0.6.1");
        File.WriteAllText(file, "#!/bin/sh\necho nebra 0.6.1\n");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        Assert.Equal(0, Trampoline.RunUse([file], home));
        Assert.Equal(file, Trampoline.ReadTarget(home));
        Assert.Equal(0, Trampoline.TryForward(["build"], home));
    }

    [Fact]
    public void UseTakesOnePath()
    {
        var home = NewHome();
        var build = Directory.CreateTempSubdirectory("nebra-build").FullName;
        File.WriteAllText(Path.Combine(build, "nebra.dll"), "");

        Assert.Equal(1, Trampoline.RunUse([build, build], home));
        Assert.Null(Trampoline.ReadTarget(home));
    }

    [Fact]
    public void ATargetThatCannotBeStartedAnyMoreFailsWithAMessage()
    {
        var home = NewHome();
        var target = Path.Combine(home, "nebra");
        File.WriteAllText(target, "");
        File.WriteAllText(Path.Combine(home, "override"), target);

        Assert.Equal(1, Trampoline.TryForward(["build"], home));
    }

    /// <summary>Selects a script that answers as Nebra does and runs <paramref name="script"/> for every other command.</summary>
    private static void UseScript(CommandLineWorkspace workspace, string script)
    {
        workspace.Write("build/nebra", $"#!/bin/sh\n[ \"$1\" = version ] && echo nebra 1.0.0 && exit\n{script}\n");
        File.SetUnixFileMode(workspace.PathOf("build/nebra"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        workspace.Write("home/override", workspace.PathOf("build/nebra"));
        Directory.CreateDirectory(workspace.PathOf("app"));
    }

    [Theory]
    [InlineData("TERM", 143)]
    [InlineData("HUP", 129)]
    [InlineData("INT", 130)]
    [InlineData("KILL", 137)]
    public void EndingTheCallEndsTheSelectedBuild(string signal, int exitCode)
    {
        if (OperatingSystem.IsWindows()) return;

        using var workspace = new CommandLineWorkspace();
        UseScript(workspace, "echo $$ > ../process; exec sleep 60");
        using var command = workspace.Begin("app", "watch");
        command.WaitUntil(() => workspace.Exists("process") && workspace.Read("process").EndsWith('\n'), "the build to start");

        command.Signal(signal);

        Assert.Equal(exitCode, command.WaitForExit());
        var build = int.Parse(workspace.Read("process"));
        command.WaitUntil(() => System.Diagnostics.Process.GetProcesses().All(process => process.Id != build), "the build to end");
    }

    [Fact]
    public void TheSelectedBuildDecidesWhatHappensOnASignal()
    {
        if (OperatingSystem.IsWindows()) return;

        using var workspace = new CommandLineWorkspace();
        UseScript(workspace, "trap 'echo bye; exit 3' TERM; echo ready; while true; do sleep 0.05; done");
        using var command = workspace.Begin("app", "watch");
        command.WaitForText("ready");

        command.Signal("TERM");

        Assert.Equal(3, command.WaitForExit());
        Assert.Contains("bye", command.Output);
    }

    [Theory]
    [InlineData("exit 7", 7)]
    [InlineData("kill -9 $$", 137)]
    public void TheExitCodeAndTheArgumentsPassThrough(string script, int exitCode)
    {
        if (OperatingSystem.IsWindows()) return;

        using var workspace = new CommandLineWorkspace();
        UseScript(workspace, "printf '%s|' \"$@\"; pwd; " + script);

        var result = workspace.Run("app", "run", "a b", "", "\u00e4");

        Assert.Equal((exitCode, $"run|a b||\u00e4|{workspace.PathOf("app")}\n"), (result.ExitCode, result.Output));
    }
}
