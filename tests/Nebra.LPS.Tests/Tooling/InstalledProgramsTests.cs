namespace Nebra.LPS.Tests.Tooling;

/// <summary>How <c>nebra upgrade</c> puts the programs of a release in place, without a release.</summary>
public sealed class InstalledProgramsTests : IDisposable
{
    private const int WindowsSharingViolation = unchecked((int)0x80070020);
    private const int WindowsDiskFull = unchecked((int)0x80070070);
    private const int TextFileBusy = 26;
    private const int ReadOnlyFileSystem = 30;

    private readonly string _root = Directory.CreateTempSubdirectory("nebra-installed-programs").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("nebra.exe")]
    [InlineData("neb.exe")]
    public void OnWindowsBothProgramsAreReplaced(string running)
    {
        Write("installed/nebra.exe", "old nebra");
        Write("installed/neb.exe", "old neb");
        Write("installed/" + running, "old running");
        Write("release/nebra.exe", "new nebra");
        Write("release/neb.exe", "new neb");

        InstalledPrograms.Replace(Updates(running), isWindows: true);

        Assert.StartsWith("new neb", Read("installed/" + running));
        Assert.Equal("new neb", Read("installed/neb.exe"));
        Assert.Equal("new nebra", Read("installed/nebra.exe"));
        InstalledPrograms.DeleteBackups(PathOf("installed/" + running));
        Assert.DoesNotContain(Directory.GetFiles(PathOf("installed")), file => file.EndsWith(".old", StringComparison.Ordinal));
    }

    [Fact]
    public void AProgramOfSomebodyElseStays()
    {
        Write("installed/nebra.exe", "old nebra");
        Write("installed/neb.exe", "something else");
        Write("release/nebra.exe", "new nebra");
        Write("release/neb.exe", "new neb");

        Assert.Equal([PathOf("installed/nebra.exe")], Updates("nebra.exe", _ => false).Select(update => update.Target));
    }

    [Fact]
    public void AMissingSecondProgramIsNotAdded()
    {
        Write("installed/nebra.exe", "old nebra");
        Write("release/nebra.exe", "new nebra");
        Write("release/neb.exe", "new neb");

        Assert.Equal([PathOf("installed/nebra.exe")], Updates("nebra.exe").Select(update => update.Target));
    }

    [Fact]
    public void AProgramWithAnotherNameGetsTheMainOne()
    {
        Write("installed/compiler.exe", "old");
        Write("release/nebra-win-x64/nebra.exe", "new nebra");

        InstalledPrograms.Replace(Updates("compiler.exe"), isWindows: true);

        Assert.Equal("new nebra", Read("installed/compiler.exe"));
    }

    [Fact]
    public void AReleaseWithoutTheProgramChangesNothing()
    {
        Write("installed/nebra", "old");
        Write("release/README.md", "text");

        Assert.Empty(InstalledPrograms.FindUpdates(PathOf("installed/nebra"), PathOf("release"), isWindows: false, _ => true));
    }

    [Fact]
    public void OnUnixTheRunningProgramIsReplaced()
    {
        if (OperatingSystem.IsWindows()) return;

        Write("installed/nebra", "old");
        Write("release/nebra", "new");

        InstalledPrograms.Replace(InstalledPrograms.FindUpdates(PathOf("installed/nebra"), PathOf("release"), isWindows: false, _ => true), isWindows: false);

        Assert.Equal("new", Read("installed/nebra"));
        Assert.True(File.GetUnixFileMode(PathOf("installed/nebra")).HasFlag(UnixFileMode.OtherExecute));
        Assert.Single(Directory.GetFiles(PathOf("installed")));
    }

    [Fact]
    public void WhenOneProgramCannotBeReplacedBothStay()
    {
        Write("installed/nebra.exe", "old nebra");
        Write("installed/neb.exe", "old neb");
        Write("release/nebra.exe", "new nebra");
        ProgramUpdate[] updates =
        [
            new(PathOf("installed/nebra.exe"), PathOf("release/nebra.exe")),
            new(PathOf("installed/neb.exe"), PathOf("release/missing.exe")),
        ];

        Assert.ThrowsAny<IOException>(() => InstalledPrograms.Replace(updates, isWindows: true));

        Assert.Equal("old nebra", Read("installed/nebra.exe"));
        Assert.Equal("old neb", Read("installed/neb.exe"));
    }

    [Theory]
    [InlineData(true, WindowsSharingViolation, true)]
    [InlineData(true, WindowsDiskFull, false)]
    [InlineData(false, TextFileBusy, true)]
    [InlineData(false, ReadOnlyFileSystem, false)]
    public void OnlyAProgramInUseIsWorthWaitingFor(bool isWindows, int code, bool expected)
    {
        Assert.Equal(expected, InstalledPrograms.IsInUse(new IOException("failed", code), isWindows));
        Assert.False(InstalledPrograms.IsInUse(new UnauthorizedAccessException("failed"), isWindows));
    }

    [Fact]
    public void AnUpgradeThatCannotWorkFails()
    {
        Write("release/nebra", "new");
        ProgramUpdate[] updates = [new(PathOf("no-such-directory/nebra"), PathOf("release/nebra"))];

        Assert.Equal(1, Upgrader.Install(updates, isWindows: false, "1.0.0 -> 2.0.0", _ => Assert.Fail("Nothing to wait for.")));
        Assert.Equal(1, Upgrader.Install(updates, isWindows: true, "1.0.0 -> 2.0.0", _ => Assert.Fail("Nothing to wait for.")));
    }

    [Fact]
    public async Task TheHelperReplacesEveryProgramItIsGiven()
    {
        Write("installed/nebra.exe", "old nebra");
        Write("installed/neb.exe", "old neb");
        Write("helper/nebra.exe.new", "new nebra");
        Write("helper/neb.exe.new", "new neb");

        var exitCode = await Upgrader.RunDeferredApplyAsync(
        [
            "--source", PathOf("helper/nebra.exe.new"), "--target", PathOf("installed/nebra.exe"),
            "--source", PathOf("helper/neb.exe.new"), "--target", PathOf("installed/neb.exe"),
            "--cleanup-dir", PathOf("helper"),
        ]);

        Assert.Equal(0, exitCode);
        Assert.Equal("new nebra", Read("installed/nebra.exe"));
        Assert.Equal("new neb", Read("installed/neb.exe"));
        Assert.False(Directory.Exists(PathOf("helper")));
    }

    private IReadOnlyList<ProgramUpdate> Updates(string running, Func<string, bool>? belongsToNebra = null) =>
        InstalledPrograms.FindUpdates(PathOf("installed/" + running), PathOf("release"), isWindows: true, belongsToNebra ?? (_ => true));

    private string PathOf(string name) => Path.Combine(_root, name);

    private string Read(string name) => File.ReadAllText(PathOf(name));

    private void Write(string name, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name))!);
        File.WriteAllText(PathOf(name), content);
    }
}
