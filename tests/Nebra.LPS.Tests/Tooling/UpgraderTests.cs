using System.Security.Cryptography;

namespace Nebra.LPS.Tests.Tooling;

public sealed class UpgraderTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("nebra-upgrade-test").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("1.0.0-beta.10", "1.0.0-beta.2", true)]
    [InlineData("1.0.0", "1.0.0-rc.1", true)]
    [InlineData("1.0.0-rc.1", "1.0.0", false)]
    [InlineData("1.0.0-rc.1", "1.0.0-beta.3", true)]
    [InlineData("0.10.0", "0.9.9", true)]
    [InlineData("0.5.25", "0.5.25", false)]
    [InlineData("0.5.25", "unknown", true)]
    public void VersionsAreComparedByTheirMeaning(string version, string other, bool isNewer)
    {
        Assert.Equal(isNewer, Upgrader.IsNewer(version, other));
    }

    [Theory]
    [InlineData("--dry-run")]
    [InlineData("--force", "0.5.0")]
    public void AnUnknownArgumentStopsTheUpgrade(params string[] arguments)
    {
        Assert.StartsWith($"error: unexpected argument '{arguments[^1]}'.", Upgrader.FindObstacle(arguments, Program("nebra")));
    }

    [Theory]
    [InlineData]
    [InlineData("--force")]
    [InlineData("-f")]
    public void AnInstalledBinaryIsUpgraded(params string[] arguments)
    {
        Assert.Null(Upgrader.FindObstacle(arguments, Program("nebra")));
        Assert.Null(Upgrader.FindObstacle(arguments, Program("nebra.exe")));
    }

    [Fact]
    public void OnlyAnInstalledBinaryIsReplaced()
    {
        Assert.NotNull(Upgrader.FindObstacle([], Program("dotnet")));
        Assert.NotNull(Upgrader.FindObstacle([], Program("dotnet.exe")));
        Assert.NotNull(Upgrader.FindObstacle([], null));

        File.WriteAllText(Program("nebra.dll"), "");
        Assert.NotNull(Upgrader.FindObstacle([], Program("nebra")));
    }

    [Fact]
    public async Task ADownloadHasToMatchItsChecksum()
    {
        var archive = Program("nebra-linux-x64.tar.gz");
        await File.WriteAllTextAsync(archive, "content");
        var hash = Convert.ToHexString(SHA256.HashData("content"u8));

        Assert.True(await Upgrader.MatchesChecksumAsync(archive, $"{hash.ToLowerInvariant()}  nebra-linux-x64.tar.gz\n"));
        Assert.True(await Upgrader.MatchesChecksumAsync(archive, hash));
        Assert.False(await Upgrader.MatchesChecksumAsync(archive, new string('0', 64) + "  nebra-linux-x64.tar.gz\n"));
        Assert.False(await Upgrader.MatchesChecksumAsync(archive, ""));
    }

    private string Program(string name) => Path.Combine(_directory, name);
}
