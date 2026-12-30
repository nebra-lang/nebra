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
        var errors = _workspace.Succeed("app", "install").Errors;
        Assert.Contains("'core' requested twice", errors);
        Assert.Contains("The one your project declares is used", errors);
        Assert.Equal("v1.0.0", _workspace.Read("app/nebra_modules/core/version.txt"));
    }

    [Theory]
    [InlineData("{ git = \"https://github.com/own/core.git\", tag = \"v1.0.0\" }", "github:own/core@^1", true)]
    [InlineData("github:own/core@^1", "https://github.com/Own/core#1.0.0", true)]
    [InlineData("github:own/core@^1", "gh:own/core", true)]
    [InlineData("github:own/core@^1", "git@github.com:own/core.git#^1.0", true)]
    [InlineData("github:own/core@^1", "core@^1", true)]
    [InlineData("core@^1", "github:own/core@1.0.0", true)]
    [InlineData("core@^1", "same@^1", true)]
    [InlineData("github:own/core@main", "https://github.com/own/core.git#main", true)]
    [InlineData("github:own/core", "https://github.com/own/core.git", true)]
    [InlineData("file:../packages/core", "file:../core", true)]
    [InlineData("github:own/core@^1", "https://github.com/own/core.git#^2", false)]
    [InlineData("github:own/core@^1", "https://gitlab.com/own/core.git#^1", false)]
    [InlineData("github:own/core@^1", "github:own/core/packages/core@1.0.0", false)]
    [InlineData("github:own/core@^1", "other@^1", false)]
    [InlineData("github:own/core@^1", "unknown@^1", false)]
    [InlineData("github:own/core@main", "github:own/core@^1", false)]
    [InlineData("file:../packages/core", "file:../other", false)]
    [InlineData("file:../packages/core", "core@^1", false)]
    public void TheAddressesOfOneRepositoryAreNoConflict(string declared, string needed, bool isSame)
    {
        Commit("own/core", "v1.0.0", "name = \"core\"\n");
        _workspace.WriteRegistry("""{ "core": "https://github.com/own/core.git", "same": "github:own/core", "other": "github:own/other" }""");
        _workspace.Write("packages/core/nebra.toml", "name = \"core\"\n");
        _workspace.Write("packages/plugin/nebra.toml", $"name = \"plugin\"\n[dependencies]\ncore = \"{needed}\"\n");
        WriteManifest($"[dependencies]\ncore = {(declared.StartsWith('{') ? declared : $"\"{declared}\"")}\nplugin = \"file:../packages/plugin\"\n");

        foreach (var arguments in new[] { ["install"], new[] { "install", "--frozen" } })
        {
            var errors = _workspace.Succeed("app", arguments).Errors;
            if (isSame) Assert.DoesNotContain("warning", errors);
            else Assert.Contains("'core' requested twice", errors);
        }
    }

    [Fact]
    public void AnAddressWrittenInAnotherWayRemovesThePackage()
    {
        Commit("own/lib", "v1.0.0", "name = \"library\"\n");
        WriteManifest("name = \"app\"\n");
        _workspace.Succeed("app", "add", "github:own/lib@^1");

        _workspace.Succeed("app", "remove", "https://github.com/own/lib.git");

        Assert.False(_workspace.Exists("app/nebra_modules/library"));
    }

    [Fact]
    public void AConflictBetweenPackagesIsDecidedInTheManifest()
    {
        Commit("own/core", "v1.0.0", "name = \"core\"\n");
        Commit("own/core", "v2.0.0", "name = \"core\"\n");
        Commit("own/first", null, "name = \"first\"\n[dependencies]\ncore = \"github:own/core@^1\"\n");
        Commit("own/second", null, "name = \"second\"\n[dependencies]\ncore = \"github:own/core@^2\"\n");
        WriteManifest("[dependencies]\nfirst = \"github:own/first\"\nsecond = \"github:own/second\"\n");

        var errors = _workspace.Succeed("app", "install").Errors;

        Assert.Contains("'github:own/core@^2' in the nebra.toml of 'second'", errors);
        Assert.Contains("Add 'core' to the dependencies in nebra.toml to choose one", errors);
    }

    [Fact]
    public void MissingPeersAreReportedWithoutAnyOtherDependency()
    {
        WriteManifest("[peer_dependencies]\ncore = \">=2.0.0\"\n");

        var result = _workspace.Succeed("app", "install");

        Assert.Contains("this project needs 'core' (>=2.0.0), which is not installed", result.Errors);
        Assert.Contains("No dependencies.", result.Output);
    }

    [Fact]
    public void APackageIsNotAddedAsDevelopmentAndPeerDependencyAtOnce()
    {
        Commit("own/lib", null, "name = \"lib\"\n");
        WriteManifest("name = \"app\"\n");

        Assert.Contains("exclude each other", _workspace.Fail("app", "add", "github:own/lib", "--dev", "--peer").Errors);
        Assert.Equal("name = \"app\"\n", _workspace.Read("app/nebra.toml"));
    }

    [Theory]
    [InlineData("notes.txt", "is a file, but a package is a directory")]
    [InlineData("missing", "does not exist")]
    public void ALocalPackageHasToBeADirectory(string path, string message)
    {
        WriteManifest("");
        _workspace.Write("app/notes.txt", "notes");

        var errors = _workspace.Fail("app", "add", $"file:{path}").Errors;

        Assert.Contains($"'{_workspace.PathOf($"app/{path}")}' of 'file:{path}' {message}", errors);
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

    [Theory]
    [InlineData("maths", "init.d.neb", "lua-math", true)]
    [InlineData("maths", "types.d.neb", "lua-math", true)]
    [InlineData("maths", "types.d.neb", "socket", false)]
    [InlineData("lua-math", "init.d.neb", "lua-math", false)]
    [InlineData("lua-math", "init.d.neb", "lua-math/vector", false)]
    public void TypesDeclaredForAnotherModuleAreReported(string name, string file, string module, bool isReported)
    {
        _workspace.Write("math/nebra.toml", "name = \"lua-math\"\n");
        _workspace.Write("math/init.lua", "return { half = function(x) return x / 2 end }\n");
        _workspace.Write("math/" + file, $"-- declare module \"other\"\ndeclare module \"{module}\"\n    function half(x: number): number\nend\n");
        _workspace.Write("app/nebra.toml", $"name = \"app\"\n[dependencies]\n{name} = \"file:../math\"\n");

        var warning = $"warning: the types of 'maths' are declared for the module 'lua-math', which is not found when the program runs. Import it as 'maths', or name the dependency 'lua-math' in nebra.toml.";
        Assert.Equal(isReported, _workspace.Succeed("app", "install").Errors.Contains(warning, StringComparison.Ordinal));
    }

    [Fact]
    public void APackageUnderAnotherNameIsImportedByIt()
    {
        _workspace.Write("math/nebra.toml", "name = \"lua-math\"\n");
        _workspace.Write("math/init.lua", "return { half = function(x) return x / 2 end }\n");
        _workspace.Write("math/init.d.neb", "declare module \"lua-math\"\n    function half(x: number): number\nend\n");
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[dependencies]\nmaths = \"file:../math\"\n");
        _workspace.Write("app/src/main.neb", "import { half } from \"maths\"\nprint(half(3))\n");

        _workspace.Succeed("app", "install");
        Assert.Equal("1.5", _workspace.Succeed("app", "run").Output.Trim());

        _workspace.Write("app/src/main.neb", "import { half } from \"maths\"\nprint(half(\"a\"))\n");
        Assert.Contains("E2001", _workspace.Fail("app", "build").Errors);
    }

    [Fact]
    public void ModulesOfTheHostMayHaveAnyName()
    {
        _workspace.Write("types/nebra.toml", "name = \"host-types\"\ntypes_only = true\n");
        _workspace.Write("types/init.d.neb", "declare module \"host\"\n    function stop(): nil\nend\n");
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[dependencies]\ntypes = \"file:../types\"\n");

        Assert.DoesNotContain("warning", _workspace.Succeed("app", "install").Errors);
    }
}
