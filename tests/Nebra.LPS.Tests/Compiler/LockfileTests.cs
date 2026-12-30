using Nebra.LPS.Tests.Harness;
using Nebra.PackageManager;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What <c>nebra.lock</c> promises: the same commits everywhere, until someone asks for others.</summary>
public sealed class LockfileTests : IDisposable
{
    private const string Library = "github.com/own/lib";

    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    private void WriteManifest(string dependencies) => _workspace.Write("app/nebra.toml", dependencies);

    private string InstalledVersion(string name = "lib") => _workspace.Read($"app/nebra_modules/{name}/version.txt");

    private LockedPackage Locked(string name = "lib") => Lockfile.Load(_workspace.PathOf("app/nebra.lock"))!.Find(name)!;

    private void Release(string version, string repository = Library, string? tag = null)
    {
        _workspace.Commit(repository, tag, ("nebra.toml", $"name = \"{repository.Split('/')[^1]}\"\n"), ("version.txt", version));
    }

    [Theory]
    [InlineData("github:own/lib")]
    [InlineData("github:own/lib@main")]
    [InlineData("github:own/lib@^1")]
    public void InstallKeepsTheLockedCommitAndUpdateMovesIt(string specifier)
    {
        WriteManifest($"[dependencies]\nlib = \"{specifier}\"\n");
        Release("1", tag: "v1.0.0");
        _workspace.Succeed("app", "install");
        var written = _workspace.Read("app/nebra.lock");

        Release("2", tag: "v1.1.0");
        _workspace.Succeed("app", "install");
        Assert.Equal("1", InstalledVersion());
        Assert.Equal(written, _workspace.Read("app/nebra.lock"));

        _workspace.Succeed("app", "pm", "update", "lib");
        Assert.Equal("2", InstalledVersion());
    }

    [Fact]
    public void ALockedPackageIsInstalledWithoutItsRepository()
    {
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n");
        Release("1");
        _workspace.Succeed("app", "install");

        _workspace.SetReachable(Library, false);
        _workspace.Succeed("app", "install");
        _workspace.Succeed("app", "install", "--frozen");
        Directory.Delete(_workspace.PathOf("home/store"), recursive: true);
        _workspace.Succeed("app", "install", "--offline");

        Assert.Equal("1", InstalledVersion());
    }

    [Fact]
    public void OfflineResolvesFromTheCacheAndNamesWhatIsMissing()
    {
        Release("1", tag: "v1.0.0");
        Release("1", "github.com/own/other");
        _workspace.WriteRegistry("""{ "@own/lib": "github:own/lib" }""");
        WriteManifest("[dependencies]\nlib = \"@own/lib@^1\"\n");
        _workspace.Succeed("app", "install");
        File.SetLastWriteTimeUtc(_workspace.PathOf("home/cache/registry/index.json"), DateTime.UtcNow.AddDays(-30));

        File.Delete(_workspace.PathOf("app/nebra.lock"));
        _workspace.Succeed("app", "install", "--offline");
        Assert.Equal("1", InstalledVersion());

        WriteManifest("[dependencies]\nother = \"github:own/other\"\n");
        Assert.Contains("offline mode", _workspace.Fail("app", "install", "--offline").Errors);
    }

    [Fact]
    public void FrozenNeedsALockfile()
    {
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n");
        Release("1");

        Assert.Contains("there is no nebra.lock", _workspace.Fail("app", "install", "--frozen").Errors);
        Assert.False(_workspace.Exists("app/nebra_modules/lib"));
    }

    [Theory]
    [InlineData("[dependencies]\nlib = \"github:own/lib@v1.0.0\"\n", "does not pin 'github:own/lib@v1.0.0'")]
    [InlineData("[dependencies]\nlib = \"github:own/lib\"\nother = \"github:own/other\"\n", "does not pin 'github:own/other'")]
    [InlineData("name = \"app\"\n", "nothing depends on 'lib' anymore")]
    public void FrozenFailsWhenTheManifestHasChanged(string manifest, string error)
    {
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n");
        Release("1", tag: "v1.0.0");
        Release("1", "github.com/own/other");
        _workspace.Succeed("app", "install");
        var written = _workspace.Read("app/nebra.lock");

        WriteManifest(manifest);

        Assert.Contains(error, _workspace.Fail("app", "install", "--frozen").Errors);
        Assert.Equal(written, _workspace.Read("app/nebra.lock"));
    }

    [Theory]
    [InlineData("version = \n")]
    [InlineData("version = 2\n")]
    [InlineData("version = 1\n[[packages]]\nname = \"lib\"\nspec = \"github:own/lib\"\nresolved = \"github:own/lib\"\n")]
    [InlineData("version = 1\n[[packages]]\nname = \"lib\"\nspec = \"github:own/lib\"\nresolved = \"github:own/lib\"\ncommit = \"--output=/tmp/x\"\n")]
    [InlineData("version = 1\n[[packages]]\nname = \"../lib\"\nspec = \"file:../lib\"\nresolved = \"file:../lib\"\n")]
    public void ALockfileThatCannotBeReadIsReportedAndKept(string lockfile)
    {
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n");
        Release("1");
        _workspace.Write("app/nebra.lock", lockfile);

        Assert.Contains("nebra.lock cannot be read", _workspace.Fail("app", "install", "--frozen").Errors);
        Assert.Contains("nebra.lock cannot be read", _workspace.Fail("app", "install").Errors);
        Assert.Equal(lockfile, _workspace.Read("app/nebra.lock"));

        _workspace.Succeed("app", "pm", "update");
        Assert.Equal("1", InstalledVersion());
    }

    [Fact]
    public void AFailedUpdateLeavesTheLockfileAlone()
    {
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n");
        Release("1");
        _workspace.Succeed("app", "install");
        var written = _workspace.Read("app/nebra.lock");
        _workspace.SetReachable(Library, false);

        _workspace.Fail("app", "pm", "update");
        _workspace.Fail("app", "pm", "update", "lib");

        Assert.Equal(written, _workspace.Read("app/nebra.lock"));
        _workspace.Succeed("app", "install");
    }

    [Fact]
    public void UpdatingOnePackageLeavesTheOthersLocked()
    {
        const string other = "github.com/own/other";
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\nother = \"github:own/other\"\n");
        Release("1");
        Release("1", other);
        _workspace.Succeed("app", "install");
        Release("2");
        Release("2", other);

        _workspace.Succeed("app", "pm", "update", "lib");

        Assert.Equal(("2", "1"), (InstalledVersion(), InstalledVersion("other")));
        Assert.Contains("'nothing' is not a dependency", _workspace.Fail("app", "pm", "update", "nothing").Errors);
    }

    [Fact]
    public void LeavingOutDevelopmentDependenciesKeepsThemLocked()
    {
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n[dev_dependencies]\nother = \"github:own/other\"\n");
        Release("1");
        Release("1", "github.com/own/other");
        _workspace.Succeed("app", "install");
        var written = _workspace.Read("app/nebra.lock");

        _workspace.Succeed("app", "install", "--no-dev");
        Assert.False(_workspace.Exists("app/nebra_modules/other"));
        Assert.Equal(written, _workspace.Read("app/nebra.lock"));

        _workspace.Succeed("app", "install", "--no-dev", "--frozen");
        _workspace.Succeed("app", "install", "--frozen");
        Assert.True(_workspace.Exists("app/nebra_modules/other"));
    }

    [Fact]
    public void AMovedTagIsFollowedOnlyByAnUpdate()
    {
        WriteManifest("[dependencies]\nlib = \"github:own/lib@v1.0.0\"\n");
        Release("1", tag: "v1.0.0");
        _workspace.Succeed("app", "install");
        Release("2", tag: "v1.0.0");

        _workspace.Succeed("app", "install");
        Assert.Equal("1", InstalledVersion());

        _workspace.Succeed("app", "pm", "update");
        Assert.Equal("2", InstalledVersion());
    }

    [Fact]
    public void ARegistryPackageIsPinnedWithTheRepositoryItWasFoundIn()
    {
        Release("1", tag: "v1.0.0");
        _workspace.WriteRegistry("""{ "@own/lib": "github:own/lib" }""");
        WriteManifest("[dependencies]\nlib = \"@own/lib@^1\"\n");
        _workspace.Succeed("app", "install");
        Assert.Equal(("@own/lib@^1", "github:own/lib@^1", "v1.0.0"), (Locked().Spec, Locked().Source, Locked().Version));

        File.Delete(_workspace.PathOf("home/cache/registry/index.json"));
        _workspace.Succeed("app", "install", "--frozen");
    }

    [Fact]
    public void ALockfileOfAnEarlierVersionStaysValid()
    {
        Release("1", tag: "v1.0.0");
        _workspace.WriteRegistry("""{ "@own/lib": "github:own/lib" }""");
        WriteManifest("[dependencies]\nlib = \"@own/lib@^1\"\nlocal = \"file:../local\"\n");
        _workspace.Write("local/nebra.toml", "name = \"local\"\n");
        _workspace.Succeed("app", "install");
        var commit = Locked().Commit;
        _workspace.Write("app/nebra.lock", $"""
            version = 1

            [[packages]]
            name = "lib"
            spec = "github:own/lib@^1"
            resolved = "github:own/lib"
            commit = "{commit}"
            version = "v1.0.0"
            integrity = "{Locked().Integrity}"
            deps = []

            [[packages]]
            name = "local"
            spec = "file:../local"
            resolved = 'file:{_workspace.PathOf("local")}'
            commit = ""
            integrity = "sha256-of-another-time"
            deps = []
            """);
        Release("2", tag: "v1.1.0");

        _workspace.Succeed("app", "install", "--frozen");
        _workspace.Succeed("app", "install");

        Assert.Equal((commit, "@own/lib@^1"), (Locked().Commit, Locked().Spec));
        Assert.Equal("file:../local", Locked("local").Resolved);
    }

    [Fact]
    public void ALocalPackageMayChangeWithoutBreakingTheLockfile()
    {
        _workspace.Write("local/nebra.toml", "name = \"local\"\n");
        WriteManifest("[dependencies]\nlocal = \"file:../local\"\n");
        _workspace.Succeed("app", "install");
        var written = _workspace.Read("app/nebra.lock");
        Assert.DoesNotContain(_workspace.Root, written);

        _workspace.Write("local/init.lua", "return {}\n");

        _workspace.Succeed("app", "install", "--frozen");
        _workspace.Succeed("app", "install");
        Assert.Equal(written, _workspace.Read("app/nebra.lock"));
    }

    [Fact]
    public void ChangedFilesInTheStoreAreNotInstalled()
    {
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n");
        Release("1");
        _workspace.Succeed("app", "install");
        _workspace.Write("app/nebra_modules/lib/version.txt", "tampered");

        var result = _workspace.Fail("app", "install", "--frozen");
        Assert.Contains("integrity mismatch", result.Errors);
        Assert.Contains("nebra pm prune github:own/lib", result.Errors);

        _workspace.Succeed("app", "pm", "prune", "github:own/lib");
        _workspace.Succeed("app", "install", "--frozen");
        Assert.Equal("1", InstalledVersion());
    }

    [Fact]
    public void ThePackageThatBuildsNextToItsSourcesIsCheckedAsWell()
    {
        _workspace.Commit(Library, null, ("nebra.toml", "name = \"lib\"\nsource = \".\"\noutput = \".\"\n"), ("init.lua", "return {}\n"));
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n");
        _workspace.Succeed("app", "install");
        Assert.NotEqual(GitFetcher.IntegrityOfNothing, Locked().Integrity);

        _workspace.Write("app/nebra.lock", _workspace.Read("app/nebra.lock").Replace(Locked().Integrity, GitFetcher.IntegrityOfNothing));
        _workspace.Succeed("app", "install", "--frozen");

        _workspace.Write("app/nebra_modules/lib/init.lua", "os.exit(1)\n");
        Assert.Contains("integrity mismatch", _workspace.Fail("app", "install").Errors);
    }

    [Fact]
    public void InstallScriptsMayChangeTheirPackage()
    {
        _workspace.Commit(Library, null, ("nebra.toml", "name = \"lib\"\n[scripts]\npre_install = ['echo \"$HOME\" > built.txt']\n"));
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n");

        _workspace.Succeed("app", "install", "--allow-scripts");
        Assert.True(_workspace.Exists("app/nebra_modules/lib/built.txt"));

        _workspace.Succeed("app", "install");
        _workspace.Succeed("app", "install", "--frozen", "--allow-scripts=lib");
    }
}
