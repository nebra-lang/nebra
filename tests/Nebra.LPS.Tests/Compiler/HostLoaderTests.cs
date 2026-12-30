using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>
/// A project written for a host with a loader of its own. The host is not there when Nebra runs the
/// code itself, so its modules and those of Nebra are found without it.
/// </summary>
public sealed class HostLoaderTests : IDisposable
{
    private const string PackageLoader = "import_statement = \"Package.Require(%s)\"\nimport_extension = \".lua\"\n";

    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("import_extension = \".lua\"\n")]
    [InlineData(PackageLoader)]
    [InlineData(PackageLoader + "import_path = \"relative\"\n")]
    [InlineData("import_statement = \"MODULES[%s]\"\nimport_path = \"package\"\n")]
    public void RunsAndTestsAreIndependentOfIt(string settings)
    {
        WriteProject(settings);

        Assert.Equal("2\t3\n", _workspace.Succeed("app", "run").Output);
        Assert.Equal("2\t3\n", _workspace.Succeed("app", "run", "src/main.neb").Output);
        Assert.Contains("all 1 test(s) passed", _workspace.Succeed("app", "test").Output);
    }

    [Fact]
    public void ARunLeavesTheOutputForTheHostAlone()
    {
        WriteProject(PackageLoader);
        _workspace.Succeed("app", "build");
        var built = _workspace.Read("app/out/main.lua");

        _workspace.Succeed("app", "run");

        Assert.Contains("Package.Require(\"other.lua\")", built);
        Assert.Equal(built, _workspace.Read("app/out/main.lua"));
    }

    [Fact]
    public void AGlobalIsSetWithoutTheHost()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\nruntime_global = \"App\"\nruntime_export = \"Package.Export(%name, %value)\"\n");
        _workspace.Write("app/src/init.neb", "export function two(): number return 2 end\n");
        _workspace.Write("app/tests/some.neb", """
            import { test, expect } from "nebra:test"
            import { two } from "../src/init"
            test("adds", function() expect(two()):toBe(2) end)
            """);

        Assert.Contains("all 1 test(s) passed", _workspace.Succeed("app", "test").Output);
        _workspace.Succeed("app", "build");
        Assert.Contains("Package.Export(\"App\", ", _workspace.Read("app/out/init.lua"));
    }

    private void WriteProject(string settings)
    {
        _workspace.Write("app/nebra.toml", $"name = \"app\"\nentry = \"main\"\n[code]\n{settings}");
        _workspace.Write("app/src/main.neb", "import { two } from \"./other\"\nimport { three } from \"./inner\"\nprint(two(), three())\n");
        _workspace.Write("app/src/other.neb", "export function two(): number return 2 end\n");
        _workspace.Write("app/src/inner/init.neb", "import { two } from \"../other\"\nexport function three(): number return two() + 1 end\n");
        _workspace.Write("app/tests/some.neb", """
            import { test, expect } from "nebra:test"
            import { three } from "../src/inner"
            test("adds", function() expect(three()):toBe(3) end)
            """);
    }
}
