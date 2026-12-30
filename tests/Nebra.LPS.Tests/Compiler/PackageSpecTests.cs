using Nebra.PackageManager;

namespace Nebra.LPS.Tests.Compiler;

public sealed class PackageSpecTests
{
    [Theory]
    [InlineData("github:own/lib@v1", "github", "own", "lib", null, "v1", "https://github.com/own/lib.git")]
    [InlineData("gh:own/lib@v1", "github", "own", "lib", null, "v1", "https://github.com/own/lib.git")]
    [InlineData("github:own/mono/packages/core@^1", "github", "own", "mono", "packages/core", "^1", "https://github.com/own/mono.git")]
    [InlineData("https://gitlab.com/group/sub/lib.git#v1", "gitlab.com", "group/sub", "lib", null, "v1", "https://gitlab.com/group/sub/lib.git")]
    [InlineData("https://example.com/lib.git", "example.com", "", "lib", null, null, "https://example.com/lib.git")]
    [InlineData("https://example.com:8443/own/lib", "example.com:8443", "own", "lib", null, null, "https://example.com:8443/own/lib.git")]
    [InlineData("git+ssh://git@example.com/own/lib.git#main", "example.com", "own", "lib", null, "main", "ssh://git@example.com/own/lib.git")]
    [InlineData("git@example.com:own/lib.git", "example.com", "own", "lib", null, null, "git@example.com:own/lib.git")]
    [InlineData("git@example.com:group/sub/lib#v2", "example.com", "group/sub", "lib", null, "v2", "git@example.com:group/sub/lib.git")]
    public void AGitSpecifierNamesItsRepository(string written, string host, string owner, string repo, string? subdir, string? reference, string cloneUrl)
    {
        var spec = PackageSpec.Parse(written);

        Assert.Equal((SpecKind.Git, host, owner, repo), (spec.Kind, spec.Host, spec.Owner, spec.Repo));
        Assert.Equal((subdir, reference, cloneUrl), (spec.Subdir, spec.Ref, spec.CloneUrl));
    }

    [Theory]
    [InlineData("../lib")]
    [InlineData("./lib")]
    [InlineData("/home/me/lib")]
    [InlineData("..")]
    public void APathIsAskedForAsAFileSpecifier(string written)
    {
        var error = Assert.Throws<PackageManagerException>(() => PackageSpec.Parse(written));

        Assert.Contains($"file:{written}", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("own/lib")]
    [InlineData("github:own")]
    [InlineData("https://example.com/")]
    [InlineData("github:own/lib@--upload-pack=touch")]
    [InlineData("https://example.com/lib.git#-x")]
    [InlineData("github:own/lib/../../other")]
    public void ASpecifierThatIsNoneIsRefused(string written)
    {
        Assert.Throws<PackageManagerException>(() => PackageSpec.Parse(written));
    }

    [Fact]
    public void ATableIsReadLikeTheSpecifierItStandsFor()
    {
        var spec = PackageSpec.FromValue(new Dictionary<string, object?> { ["git"] = "github:own/mono", ["tag"] = "v1", ["subdir"] = "packages/core" });

        Assert.Equal(("github", "own", "mono", "packages/core", "v1"), (spec.Host, spec.Owner, spec.Repo, spec.Subdir, spec.Ref));
    }
}
