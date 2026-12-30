using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>A directory in <c>nebra.toml</c> or on the command line means the same however its path is written.</summary>
public sealed class PathSpellingTests : IDisposable
{
    private const string Test = "import { test } from \"nebra:test\"\ntest(\"runs\", function() end)\n";

    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData(".", "tests")]
    [InlineData("./", "./tests/")]
    [InlineData("tests/..", "tests/../tests")]
    [InlineData(".", ".\", \"tests")]
    public void ATestBelowTheSourcesRunsOnce(string source, string directories)
    {
        _workspace.Write("app/nebra.toml", $"name = \"app\"\nsource = \"{source}\"\n[test]\ndirs = [\"{directories}\"]\n");
        _workspace.Write("app/tests/some.test.neb", Test);

        Assert.Contains("all 1 test(s) passed", _workspace.Succeed("app", "test").Output);
        Assert.Contains("all 1 test(s) passed", _workspace.Succeed("app", "test", "tests/some.test.neb", "./tests/../tests/some.test.neb").Output);
    }

    [Theory]
    [InlineData("tests")]
    [InlineData("./tests/")]
    public void AProjectBelowTheTestsIsLeftOut(string directory)
    {
        _workspace.Write("app/nebra.toml", $"name = \"app\"\n[test]\ndirs = [\"{directory}\"]\n");
        _workspace.Write("app/src/main.neb", "print(1)\n");
        _workspace.Write("app/tests/some.neb", Test);
        _workspace.Write("app/tests/fixture/nebra.toml", "name = \"fixture\"\n");
        _workspace.Write("app/tests/fixture/main.neb", Test);

        Assert.Contains("all 1 test(s) passed", _workspace.Succeed("app", "test").Output);
    }

    [Fact]
    public void ATestDirectoryThatLinksToTheSourcesRunsOnce()
    {
        if (OperatingSystem.IsWindows()) return;

        _workspace.Write("app/nebra.toml", "name = \"app\"\n");
        _workspace.Write("app/src/specs/some.test.neb", Test);
        Directory.CreateSymbolicLink(_workspace.PathOf("app/tests"), _workspace.PathOf("app/src/specs"));

        Assert.Contains("all 1 test(s) passed", _workspace.Succeed("app", "test").Output);
    }

    [Theory]
    [InlineData("src")]
    [InlineData("src/")]
    [InlineData("./src/")]
    [InlineData("src/../src")]
    public void TheSourceDirectoryMayBeWrittenInAnyWay(string source)
    {
        _workspace.Write("lib/nebra.toml", $"name = \"lib\"\nsource = \"{source}\"\nruntime_global = \"Lib\"\ngenerate_docs = true\n[sides]\n\"src/server/**\" = [\"server\"]\n");
        _workspace.Write("lib/src/init.neb", "--- The answer.\nexport function answer(): number return 42 end\n");
        _workspace.Write("lib/src/server/store.neb", "export function save() end\n");
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[dependencies]\nlib = \"file:../lib\"\n");
        _workspace.Write("app/src/main.neb", "import { answer } from \"lib\"\nprint(answer())\n");

        Assert.Empty(_workspace.Succeed("lib", "build").Errors);
        Assert.Contains("_G[\"Lib\"] = ", _workspace.Read("lib/out/init.lua"));
        Assert.Contains("answer", _workspace.Read("lib/out/docs/index.md") + _workspace.Read("lib/out/docs/modules/init.md"));
        Assert.Contains("[\"init::answer\"]", _workspace.Read("lib/out/init.lua"));

        _workspace.Succeed("app", "install");
        _workspace.Succeed("app", "build");
        Assert.Contains("Lib or error(", _workspace.Read("app/out/main.lua"));
    }

    [Fact]
    public void ADirectoryNextToTheProjectIsNotPartOfIt()
    {
        var scopes = new Dictionary<string, List<string>> { ["-shared/**"] = ["server"] };

        Assert.Equal(Nebra.Configuration.Side.All, Configuration.SidesResolver.ResolveFileSide(scopes, "/work/app-shared/main.neb", "/work/app"));
    }
}
