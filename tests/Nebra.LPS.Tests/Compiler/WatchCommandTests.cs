using System.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

public sealed class WatchCommandTests : IDisposable
{
    private readonly CommandLine _project = new(("nebra.toml", "name = \"sample\"\n"), ("src/main.neb", "print(1)\n"));
    private readonly Process _process;

    public WatchCommandTests()
    {
        _process = _project.Start("watch", "--debounce", "50");
        _process.OutputDataReceived += (_, _) => { };
        _process.ErrorDataReceived += (_, _) => { };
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
}
