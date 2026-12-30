using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

public sealed class InstallTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    private void WriteManifest(string manifest) => _workspace.Write("app/nebra.toml", manifest);

    private void Commit(string repository, string? tag, string manifest)
    {
        _workspace.Commit($"github.com/{repository}", tag, ("nebra.toml", manifest), ("version.txt", tag ?? ""));
    }

    [Fact]
    public void ALocalPackageFindsItsOwnLocalPackagesFromItsDirectory()
    {
        WriteManifest("[dependencies]\nfirst = \"file:../packages/first\"\n");
        _workspace.Write("packages/first/nebra.toml", "name = \"first\"\n[dependencies]\nsecond = \"file:../second\"\n");
        _workspace.Write("packages/second/nebra.toml", "name = \"second\"\n");

        _workspace.Succeed("app", "install");

        Assert.True(_workspace.Exists("app/nebra_modules/second/nebra.toml"));
        Assert.Contains("resolved = \"file:../packages/second\"", _workspace.Read("app/nebra.lock"));
        _workspace.Succeed("app", "install", "--frozen");
    }

    [Fact]
    public void APackageOfARepositoryFindsItsNeighboursAtTheSameCommit()
    {
        _workspace.Commit("github.com/own/mono", "v1.0.0",
            ("packages/first/nebra.toml", "name = \"first\"\n[dependencies]\nsecond = \"file:../second\"\n"),
            ("packages/second/nebra.toml", "name = \"second\"\n"), ("packages/second/version.txt", "1"));
        WriteManifest("[dependencies]\nfirst = \"github:own/mono/packages/first@^1\"\n");
        _workspace.Succeed("app", "install");
        Assert.Equal("1", _workspace.Read("app/nebra_modules/second/version.txt"));

        _workspace.Commit("github.com/own/mono", "v1.1.0", ("packages/second/version.txt", "2"));
        _workspace.Succeed("app", "install", "--frozen");
        Assert.Equal("1", _workspace.Read("app/nebra_modules/second/version.txt"));

        _workspace.Succeed("app", "pm", "update");
        Assert.Equal("2", _workspace.Read("app/nebra_modules/second/version.txt"));
    }

    [Theory]
    [InlineData("file:../../outside")]
    [InlineData("file:/outside")]
    public void APackageOfARepositoryCannotReachDirectoriesOfTheUser(string specifier)
    {
        Commit("own/lib", null, $"name = \"lib\"\n[dependencies]\noutside = \"{specifier}\"\n");
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n");

        Assert.Contains("leads out of the repository", _workspace.Fail("app", "install").Errors);
    }

    [Theory]
    [InlineData("lib = \"own/lib\"", "'own/lib' is not a package")]
    [InlineData("lib = 5", "expected a specifier")]
    [InlineData("lib = \"file:../missing\"", "does not exist")]
    [InlineData("lib = \"github:own/missing\"", "git clone failed")]
    [InlineData("lib = \"github:own/other@^7\"", "no tag of https://github.com/own/other.git matches '^7'")]
    public void ADependencyThatCannotBeInstalledIsNamed(string dependency, string error)
    {
        Commit("own/other", "v1.0.0", "name = \"other\"\n");
        WriteManifest($"[dependencies]\n{dependency}\n");

        var result = _workspace.Fail("app", "install");

        Assert.Contains("'lib'", result.Errors);
        Assert.Contains(error, result.Errors);
    }

    [Fact]
    public void RepositoriesOfOneNameInDifferentGroupsAreDifferentPackages()
    {
        _workspace.Commit("gitlab.com/group/one/lib", null, ("nebra.toml", "name = \"one\"\n"));
        _workspace.Commit("gitlab.com/group/two/lib", null, ("nebra.toml", "name = \"two\"\n"));
        _workspace.Commit("example.com/lib", null, ("nebra.toml", "name = \"three\"\n"));
        WriteManifest("[dependencies]\none = \"https://gitlab.com/group/one/lib.git\"\ntwo = \"https://gitlab.com/group/two/lib.git\"\nthree = \"https://example.com/lib.git\"\n");

        _workspace.Succeed("app", "install");

        foreach (var name in new[] { "one", "two", "three" }) Assert.Contains(name, _workspace.Read($"app/nebra_modules/{name}/nebra.toml"));
    }

    [Fact]
    public void APackageThatCannotBeAddedLeavesTheProjectAsItWas()
    {
        const string manifest = "name = \"app\"\n";
        Commit("own/broken", null, "name = \"broken\"\n[dependencies]\nmissing = \"github:own/missing\"\n");
        WriteManifest(manifest);

        _workspace.Fail("app", "add", "github:own/missing");
        _workspace.Fail("app", "add", "github:own/broken");
        Assert.Contains("file:../lib", _workspace.Fail("app", "add", "../lib").Errors);

        Assert.Equal(manifest, _workspace.Read("app/nebra.toml"));
        Assert.False(_workspace.Exists("app/nebra.lock"));
    }

    [Fact]
    public void AddingMovesAPackageBetweenRuntimeAndDevelopment()
    {
        Commit("own/lib", "v1.0.0", "name = \"lib\"\n");
        WriteManifest("name = \"app\"\n\n[dependencies]\nlib = \"github:own/lib\"\n");

        _workspace.Succeed("app", "add", "github:own/lib@^1", "--dev");

        Assert.Equal("name = \"app\"\n\n[dependencies]\n\n[dev_dependencies]\nlib = \"github:own/lib@^1\"\n", _workspace.Read("app/nebra.toml"));
    }

    [Theory]
    [InlineData("lib")]
    [InlineData("@own/library")]
    [InlineData("@own/library@^1")]
    public void APackageIsRemovedByEveryNameItWasAddedBy(string name)
    {
        Commit("own/lib", "v1.0.0", "name = \"lib\"\n");
        _workspace.WriteRegistry("""{ "@own/library": "github:own/lib" }""");
        WriteManifest("name = \"app\"\n");
        _workspace.Succeed("app", "add", "@own/library@^1");

        _workspace.Succeed("app", "remove", name);

        Assert.DoesNotContain("library", _workspace.Read("app/nebra.toml"));
        Assert.False(_workspace.Exists("app/nebra_modules/lib"));
    }

    [Theory]
    [InlineData("github:own/lib")]
    [InlineData("gh:own/lib")]
    public void APackageIsRemovedByItsRepository(string name)
    {
        Commit("own/lib", "v1.0.0", "name = \"library\"\n");
        WriteManifest("name = \"app\"\n");
        _workspace.Succeed("app", "add", "github:own/lib@^1");

        _workspace.Succeed("app", "remove", name);
        _workspace.Fail("app", "remove", name);

        Assert.False(_workspace.Exists("app/nebra_modules/library"));
    }

    [Fact]
    public void ADependencyOfAnExtendedFileIsNotRemovedFromTheWrongPlace()
    {
        Commit("own/lib", null, "name = \"lib\"\n");
        _workspace.Write("app/base.toml", "[dependencies]\nlib = \"github:own/lib\"\n");
        WriteManifest("extends = [\"base.toml\"]\n");

        Assert.Contains("extends", _workspace.Fail("app", "remove", "lib").Errors);
    }

    [Fact]
    public void PeersThatAreMissingOrTooOldAreReported()
    {
        Commit("own/core", "v1.0.0", "name = \"core\"\n");
        Commit("own/plugin", null, "name = \"plugin\"\n[peer_dependencies]\ncore = \">=2.0.0\"\n");
        WriteManifest("[dependencies]\nplugin = \"github:own/plugin\"\n");
        Assert.Contains("'plugin' needs 'core' (>=2.0.0), which is not installed", _workspace.Succeed("app", "install").Errors);

        WriteManifest("[dependencies]\nplugin = \"github:own/plugin\"\ncore = \"github:own/core@^1\"\n");
        Assert.Contains("'plugin' needs 'core' (>=2.0.0), but v1.0.0 is installed", _workspace.Succeed("app", "install").Errors);

        Commit("own/core", "v2.1.0", "name = \"core\"\n");
        WriteManifest("[dependencies]\nplugin = \"github:own/plugin\"\ncore = \"github:own/core@^2\"\n");
        Assert.DoesNotContain("warning", _workspace.Succeed("app", "install").Errors);
    }

    [Fact]
    public void AConflictIsReportedUnlessOneVersionSuitsBoth()
    {
        Commit("own/core", "v1.0.0", "name = \"core\"\n");
        Commit("own/core", "v1.4.0", "name = \"core\"\n");
        Commit("own/plugin", null, "name = \"plugin\"\n[dependencies]\ncore = \"github:own/core@^1.2\"\n");
        WriteManifest("[dependencies]\ncore = \"github:own/core@^1\"\nplugin = \"github:own/plugin\"\n");
        Assert.DoesNotContain("warning", _workspace.Succeed("app", "install").Errors);

        WriteManifest("[dependencies]\ncore = \"github:own/core@1.0.0\"\nplugin = \"github:own/plugin\"\n");
        Assert.Contains("'core' requested twice", _workspace.Succeed("app", "install").Errors);
        Assert.Equal("v1.0.0", _workspace.Read("app/nebra_modules/core/version.txt"));
    }

    [Theory]
    [InlineData(null, "nebra_modules/\n")]
    [InlineData("out", "out\nnebra_modules/\n")]
    [InlineData("# not nebra_modules\n", "# not nebra_modules\nnebra_modules/\n")]
    [InlineData("/nebra_modules\n", "/nebra_modules\n")]
    public void TheModulesDirectoryIsIgnoredOnce(string? before, string after)
    {
        Commit("own/lib", null, "name = \"lib\"\n");
        WriteManifest("[dependencies]\nlib = \"github:own/lib\"\n");
        if (before != null) _workspace.Write("app/.gitignore", before);

        _workspace.Succeed("app", "install");
        _workspace.Succeed("app", "install");

        Assert.Equal(after, _workspace.Read("app/.gitignore"));
    }

    [Theory]
    [InlineData("name=\"value with spaces\"; echo \"[$name]\"", "[value with spaces]")]
    [InlineData("echo 'a \"quoted\" word'", "a \"quoted\" word")]
    [InlineData("echo `echo nested`", "nested")]
    public void AScriptReachesTheShellAsItIsWritten(string script, string output)
    {
        if (OperatingSystem.IsWindows()) return;

        _workspace.Write("app/nebra.toml", $"[scripts]\npre_build = ['''{script}''']\n");
        _workspace.Write("app/src/main.neb", "print(1)\n");

        Assert.Contains(output + "\n", _workspace.Succeed("app", "build").Output);
    }

    [Theory]
    [InlineData("", "", false)]
    [InlineData("", "--allow-scripts", true)]
    [InlineData("", "--allow-scripts=other", false)]
    [InlineData("", "--allow-scripts=part", true)]
    [InlineData("[install]\nallow_scripts = true\n", "", true)]
    public void ScriptsOfAPackageRunOnlyWhenTheyAreAllowed(string settings, string flag, bool isAllowed)
    {
        WriteManifest("[dependencies]\npart = \"file:../part\"\n" + settings);
        _workspace.Write("part/nebra.toml", "name = \"part\"\n[scripts]\npre_install = [\"echo before linking\"]\npost_install = [\"echo after linking\"]\n");

        var output = _workspace.Succeed("app", flag == "" ? ["install"] : ["install", flag]).Output;

        Assert.Equal(isAllowed, output.Contains("\nbefore linking"));
        Assert.Equal(isAllowed, output.Contains("\nafter linking"));
        Assert.Equal(!isAllowed, output.Contains("part: pre_install (1 cmd)"));
        Assert.Equal(!isAllowed, output.Contains("part: post_install (1 cmd)"));
    }

    [Theory]
    [InlineData("copy", false)]
    [InlineData("auto", true)]
    public void TheLinkerDecidesWhetherAPackageIsCopied(string linker, bool isLinked)
    {
        WriteManifest($"[dependencies]\npart = \"file:../part\"\n[install]\nlinker = \"{linker}\"\n");
        _workspace.Write("part/nebra.toml", "name = \"part\"\n");

        _workspace.Succeed("app", "install");

        Assert.True(_workspace.Exists("app/nebra_modules/part/nebra.toml"));
        Assert.Equal(isLinked, new DirectoryInfo(_workspace.PathOf("app/nebra_modules/part")).LinkTarget != null);
    }
}
