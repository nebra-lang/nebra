using System.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

public sealed class WatchCommandTests : IDisposable
{
    private readonly CommandLine _project = new(("nebra.toml", "name = \"sample\"\n"), ("src/main.neb", "print(1)\n"));
    private readonly Process _process;
    private readonly List<string> _lines = [];

    public WatchCommandTests()
    {
        _process = _project.Start("watch", "--debounce", "50");
        _process.OutputDataReceived += (_, line) => Append(line.Data);
        _process.ErrorDataReceived += (_, line) => Append(line.Data);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        Until(() => File.Exists(_project.PathOf("out/main.lua")));
    }

    public void Dispose()
    {
        _process.Kill(entireProcessTree: true);
        _process.WaitForExit();
        _process.Dispose();
        _project.Dispose();
    }

    private void Append(string? line)
    {
        lock (_lines) _lines.Add(line ?? "");
    }

    private void UntilWritten(string text) => Until(() =>
    {
        lock (_lines) return _lines.Exists(line => line.Contains(text, StringComparison.Ordinal));
    });

    private void UntilOutput(string path, string text)
    {
        Until(() => File.Exists(_project.PathOf(path)) && File.ReadAllText(_project.PathOf(path)).Contains(text, StringComparison.Ordinal));
    }

    private static void Until(Func<bool> condition)
    {
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), "The watcher did not do what was expected in time.");
            Thread.Sleep(20);
        }
    }

    [Fact]
    public void TheOutputOfAMovedOrDeletedSourceIsRemoved()
    {
        _project.Write("src/area/new.neb", "print(2)\n");
        Until(() => File.Exists(_project.PathOf("out/area/new.lua")));
        File.WriteAllText(_project.PathOf("out/kept.txt"), "written by something else");

        File.Move(_project.PathOf("src/area/new.neb"), _project.PathOf("src/renamed.neb"));
        Until(() => File.Exists(_project.PathOf("out/renamed.lua")) && !Directory.Exists(_project.PathOf("out/area")));

        File.Delete(_project.PathOf("src/renamed.neb"));
        Until(() => !File.Exists(_project.PathOf("out/renamed.lua")));
        Assert.True(File.Exists(_project.PathOf("out/kept.txt")));
        Assert.True(File.Exists(_project.PathOf("out/main.lua")));
    }

    [Fact]
    public void ADirectoryMovedIntoTheSourceIsNoticed()
    {
        _project.Write("elsewhere/deep/quick.neb", "print(3)\n");

        Directory.Move(_project.PathOf("elsewhere"), _project.PathOf("src/moved"));

        Until(() => File.Exists(_project.PathOf("out/moved/deep/quick.lua")));
    }

    [Fact]
    public void ASourceDirectoryThatIsCreatedAgainIsWatchedAgain()
    {
        _project.Write("src/other.neb", "print(1)\n");
        UntilOutput("out/other.lua", "print(1)");

        for (var round = 2; round < 5; round++)
        {
            Directory.Delete(_project.PathOf("src"), recursive: true);
            UntilWritten("the source directory was deleted");
            Assert.True(File.Exists(_project.PathOf("out/main.lua")));
            lock (_lines) _lines.Clear();

            _project.Write("src/main.neb", $"print({round})\n");
            UntilOutput("out/main.lua", $"print({round})");
            _project.Write("src/main.neb", $"print({round * 10})\n");
            UntilOutput("out/main.lua", $"print({round * 10})");
            Until(() => !File.Exists(_project.PathOf("out/other.lua")));
            lock (_lines) _lines.Clear();
        }
    }

    [Fact]
    public void ASourceDirectoryThatIsReplacedAtOnceIsWatchedAgain()
    {
        _project.Write("next/main.neb", "print(2)\n");

        Directory.Move(_project.PathOf("src"), _project.PathOf("previous"));
        Directory.Move(_project.PathOf("next"), _project.PathOf("src"));
        UntilOutput("out/main.lua", "print(2)");

        _project.Write("previous/main.neb", "print(3)\n");
        _project.Write("src/main.neb", "print(4)\n");
        UntilOutput("out/main.lua", "print(4)");
    }

    [Fact]
    public void AConfigurationThatIsGoneIsWaitedFor()
    {
        File.Delete(_project.PathOf("nebra.toml"));
        UntilWritten("nebra.toml deleted, waiting for it to come back");
        _project.Write("src/main.neb", "print(2)\n");
        Thread.Sleep(300);
        Assert.Contains("print(1)", File.ReadAllText(_project.PathOf("out/main.lua")));

        _project.Write("nebra.toml", "name = \"sample\"\noutput = \"build\"\n");
        UntilOutput("build/main.lua", "print(2)");
        _project.Write("src/main.neb", "print(3)\n");
        UntilOutput("build/main.lua", "print(3)");
    }

    [Fact]
    public void AnotherSourceDirectoryIsFollowed()
    {
        _project.Write("src/old.neb", "print(1)\n");
        UntilOutput("out/old.lua", "print(1)");
        _project.Write("nebra.toml", "name = \"sample\"\nsource = \"code/game/lua\"\n");
        UntilWritten("'code/game/lua' not found");

        _project.Write("code/game/lua/main.neb", "print(2)\n");
        UntilOutput("out/main.lua", "print(2)");
        Until(() => !File.Exists(_project.PathOf("out/old.lua")));

        Directory.Move(_project.PathOf("code"), _project.PathOf("gone"));
        UntilWritten("the source directory was deleted");
        _project.Write("code/game/lua/main.neb", "print(3)\n");
        UntilOutput("out/main.lua", "print(3)");
        _project.Write("code/game/lua/main.neb", "print(4)\n");
        UntilOutput("out/main.lua", "print(4)");
    }

    [Fact]
    public void AnInvalidConfigurationIsReportedOnceAndRepaired()
    {
        _project.Write("nebra.toml", "target = \"7.7\"\n");
        UntilWritten("7.7");

        _project.Write("nebra.toml", "name = \"sample\"\n");
        _project.Write("src/main.neb", "print(2)\n");

        UntilOutput("out/main.lua", "print(2)");
    }

    [Fact]
    public void SourcesThatCannotBeReadKeepTheirOutput()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;

        _project.Write("src/area/new.neb", "print(2)\n");
        UntilOutput("out/area/new.lua", "print(2)");

        File.SetUnixFileMode(_project.PathOf("src/area"), UnixFileMode.None);
        UntilWritten($"Access to the path '{_project.PathOf("src/area")}' is denied");
        _project.Write("src/main.neb", "print(3)\n");
        Thread.Sleep(300);
        Assert.True(File.Exists(_project.PathOf("out/area/new.lua")));

        File.SetUnixFileMode(_project.PathOf("src/area"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        UntilOutput("out/main.lua", "print(3)");
        _project.Write("src/area/new.neb", "print(4)\n");
        UntilOutput("out/area/new.lua", "print(4)");
    }
}
