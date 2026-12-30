using Nebra.PackageManager;

namespace Nebra.LPS.Tests.Compiler;

public sealed class VersionRangeTests
{
    private static readonly string[] Tags =
    [
        "v0.0.3", "v0.0.4", "v0.2.0", "v0.2.5", "v0.3.0", "v1.0.0", "v1.2.0", "v1.2.7", "v1.10.0", "v2.0.0-rc.2", "v2.0.0-rc.10", "v3.0.0",
    ];

    [Theory]
    [InlineData("^1", "v1.10.0")]
    [InlineData("^1.2", "v1.10.0")]
    [InlineData("^1.2.0", "v1.10.0")]
    [InlineData("^0", "v0.3.0")]
    [InlineData("^0.2", "v0.2.5")]
    [InlineData("^0.0.3", "v0.0.3")]
    [InlineData("~1", "v1.10.0")]
    [InlineData("~1.2", "v1.2.7")]
    [InlineData("~1.2.3", "v1.2.7")]
    [InlineData(">=1.0.0", "v3.0.0")]
    [InlineData(">= 1.0", "v3.0.0")]
    [InlineData(">=1.0.0 <2.0.0", "v1.10.0")]
    [InlineData(">=1, <1.10", "v1.2.7")]
    [InlineData(">1.2", "v3.0.0")]
    [InlineData("<=1.2", "v1.2.7")]
    [InlineData("<1.2", "v1.0.0")]
    [InlineData("=1.2.0", "v1.2.0")]
    [InlineData("1.x", "v1.10.0")]
    [InlineData("1.2.*", "v1.2.7")]
    [InlineData("1.2.0", "v1.2.0")]
    [InlineData("v1", "v1.10.0")]
    [InlineData("*", "v3.0.0")]
    [InlineData("latest", "v3.0.0")]
    [InlineData("^2.0.0-rc.1", "v2.0.0-rc.10")]
    [InlineData("^2", null)]
    [InlineData("^4", null)]
    public void TheHighestVersionInTheRangeIsPicked(string written, string? expected)
    {
        Assert.True(SemVerRange.TryParse(written, out var range));

        var best = range!.PickBest(Tags.Select(tag => SemVer.TryParse(tag, out var version) ? version! : throw new InvalidOperationException(tag)));

        Assert.Equal(expected, best?.Raw);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("^main")]
    [InlineData("feature/1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("")]
    public void TheNameOfABranchIsNoRange(string written)
    {
        Assert.False(SemVerRange.TryParse(written, out _));
    }

    [Theory]
    [InlineData("1.2.3", true)]
    [InlineData("v1", true)]
    [InlineData("^1", false)]
    [InlineData("1.x", false)]
    [InlineData("latest", false)]
    public void APlainVersionMayBeATag(string written, bool isLiteral)
    {
        Assert.True(SemVerRange.TryParse(written, out var range));
        Assert.Equal(isLiteral, range!.IsLiteral);
    }

    [Theory]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1")]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11")]
    [InlineData("1.0.0-rc.1", "1.0.0")]
    [InlineData("1.9.0", "1.10.0")]
    public void VersionsAreOrderedBySemver(string lower, string higher)
    {
        Assert.True(SemVer.TryParse(lower, out var left));
        Assert.True(SemVer.TryParse(higher, out var right));

        Assert.True(left!.CompareTo(right) < 0);
        Assert.True(right!.CompareTo(left) > 0);
    }

    [Fact]
    public void BuildMetadataIsNoPreRelease()
    {
        Assert.True(SemVer.TryParse("1.0.0+build-5", out var version));
        Assert.Null(version!.PreRelease);
    }
}
