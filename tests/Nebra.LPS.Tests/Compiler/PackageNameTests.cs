using Nebra.LPS.Tests.Harness;
using Nebra.PackageManager;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>
/// The names of packages come from the manifests of other people and are used as paths below
/// <c>nebra_modules/</c>. None of them may touch anything outside of it.
/// </summary>
public sealed class PackageNameTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("lib")]
    [InlineData("nebra-strings_2.0")]
    [InlineData("my project")]
    [InlineData("@my-org/core")]
    public void AnOrdinaryOrScopedNameIsValid(string name)
    {
        Assert.True(PackageName.IsValid(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../victim")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("/home/me/documents")]
    [InlineData("C:")]
    [InlineData(".hidden")]
    [InlineData("@scope")]
    [InlineData("@/name")]
    [InlineData("@scope/")]
    [InlineData("@scope/..")]
    [InlineData("@../victim")]
    [InlineData("@scope/a/b")]
    [InlineData("line\nbreak")]
    public void ANameThatIsAPathIsNotValid(string name)
    {
        Assert.False(PackageName.IsValid(name));
    }

    [Theory]
    [InlineData("../victim")]
    [InlineData("@x/../../victim")]
    public void ADependencyOfADependencyCannotReplaceADirectoryOfTheProject(string name)
    {
        _workspace.Commit("github.com/own/lib", null, ("nebra.toml", "name = \"lib\"\n"));
        _workspace.Commit("github.com/own/evil", null, ("nebra.toml", $"name = \"evil\"\n[dependencies]\n\"{name}\" = \"github:own/lib\"\n"));
        _workspace.Write("app/nebra.toml", "[dependencies]\nevil = \"github:own/evil\"\n");
        _workspace.Write("app/victim/file.txt", "kept");

        var result = _workspace.Fail("app", "install");

        Assert.Contains($"'{name}' is not a valid package name", result.Errors);
        Assert.Equal("kept", _workspace.Read("app/victim/file.txt"));
        Assert.False(_workspace.Exists("app/nebra.lock"));
    }

    [Fact]
    public void AnAbsolutePathIsNoPackageName()
    {
        _workspace.Commit("github.com/own/lib", null, ("nebra.toml", "name = \"lib\"\n"));
        _workspace.Write("victim/file.txt", "kept");
        _workspace.Write("app/nebra.toml", $"[dependencies]\n'{_workspace.PathOf("victim")}' = \"github:own/lib\"\n");

        _workspace.Fail("app", "install");

        Assert.Equal("kept", _workspace.Read("victim/file.txt"));
    }

    [Fact]
    public void APackageCannotBeAddedUnderAPathItNamesItself()
    {
        _workspace.Commit("github.com/own/evil", null, ("nebra.toml", "name = \"../src\"\n"));
        _workspace.Write("app/nebra.toml", "name = \"app\"\n");
        _workspace.Write("app/src/main.neb", "print(1)\n");

        var result = _workspace.Fail("app", "add", "github:own/evil");

        Assert.Contains("'../src'", result.Errors);
        Assert.Equal("print(1)\n", _workspace.Read("app/src/main.neb"));
        Assert.Equal("name = \"app\"\n", _workspace.Read("app/nebra.toml"));
    }

    [Fact]
    public void AScopeThatIsALinkIsReplacedInsteadOfFollowed()
    {
        _workspace.Commit("github.com/own/lib", null, ("nebra.toml", "name = \"@own/victim\"\n"));
        _workspace.Write("app/nebra.toml", "[dependencies]\n\"@own/victim\" = \"github:own/lib\"\n");
        _workspace.Write("documents/victim/file.txt", "kept");
        Directory.CreateDirectory(_workspace.PathOf("app/nebra_modules"));
        Directory.CreateSymbolicLink(_workspace.PathOf("app/nebra_modules/@own"), _workspace.PathOf("documents"));

        _workspace.Succeed("app", "install");

        Assert.Equal("kept", _workspace.Read("documents/victim/file.txt"));
        Assert.True(_workspace.Exists("app/nebra_modules/@own/victim/nebra.toml"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[dependencies]\nlib = \"github:own/lib\"\n")]
    public void ALinkedModulesDirectoryIsLeftAlone(string manifest)
    {
        _workspace.Commit("github.com/own/lib", null, ("nebra.toml", "name = \"lib\"\n"));
        _workspace.Write("app/nebra.toml", manifest);
        _workspace.Write("documents/file.txt", "kept");
        _workspace.Write("documents/lib/file.txt", "kept");
        Directory.CreateSymbolicLink(_workspace.PathOf("app/nebra_modules"), _workspace.PathOf("documents"));

        var result = _workspace.Fail("app", "install");

        Assert.Contains("symbolic link", result.Errors);
        Assert.Equal("kept", _workspace.Read("documents/file.txt"));
        Assert.Equal("kept", _workspace.Read("documents/lib/file.txt"));
    }

    [Fact]
    public void ScopedPackagesAreInstalledFoundAndRemovedAgain()
    {
        _workspace.Commit("github.com/own/lib", null, ("nebra.toml", "name = \"@own/lib\"\n"), ("init.lua", "return { answer = 42 }\n"),
            ("init.d.neb", "export declare answer: number\n"));
        _workspace.Write("app/nebra.toml", "[dependencies]\n\"@own/lib\" = \"github:own/lib\"\n");
        _workspace.Write("app/src/main.neb", "import { answer } from \"@own/lib\"\nprint(answer)\n");

        _workspace.Succeed("app", "install");
        _workspace.Succeed("app", "install");
        Assert.Equal("@own/lib", Assert.Single(InstalledPackages.Discover(_workspace.PathOf("app"))).InstalledName);
        Assert.Equal("42", _workspace.Succeed("app", "run").Output.Trim());

        _workspace.Write("app/nebra.toml", "name = \"app\"\n");
        _workspace.Succeed("app", "install");
        Assert.False(_workspace.Exists("app/nebra_modules/@own"));
    }

    [Fact]
    public void InstallingWorksAfterTheStoreWasDeleted()
    {
        _workspace.Commit("github.com/own/lib", null, ("nebra.toml", "name = \"lib\"\n"));
        _workspace.Write("app/nebra.toml", "[dependencies]\nlib = \"github:own/lib\"\n");

        _workspace.Succeed("app", "install");
        _workspace.Succeed("app", "pm", "prune");
        _workspace.Succeed("app", "install");

        Assert.True(_workspace.Exists("app/nebra_modules/lib/nebra.toml"));
    }

    [Fact]
    public void DifferentRepositoriesNeverShareAPathInTheStore()
    {
        string[] paths =
        [
            NebraHome.PackagePath("host", "group", "name", "abc", "a/b"),
            NebraHome.PackagePath("host", "group", "name", "abc", "a_b"),
            NebraHome.PackagePath("host", "group/sub", "name", "abc"),
            NebraHome.PackagePath("host", "group_sub", "name", "abc"),
            NebraHome.PackagePath("host", "~group", "name", "abc"),
            NebraHome.PackagePath("host", "_group", "name", "abc"),
            NebraHome.PackagePath("..", "..", "..", "abc"),
        ];

        Assert.Equal(paths.Length, paths.Distinct().Count());
        Assert.All(paths, path => Assert.StartsWith(NebraHome.StoreRoot + Path.DirectorySeparatorChar, Path.GetFullPath(path)));
    }
}
