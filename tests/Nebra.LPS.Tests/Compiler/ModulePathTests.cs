using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>By which path the Lua of a module loads the others, and that each command finds them there.</summary>
public sealed class ModulePathTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("root", "require(\"x/util\")", "require(\"util\")")]
    [InlineData("package", "require(\"app/x/util\")", "require(\"app/util\")")]
    [InlineData("relative", "require(\"util\")", "require(\"../util\")")]
    public void TheConfigurationChoosesHowPathsAreWritten(string importPath, string nearest, string above)
    {
        var build = ProjectBuild.Run(config => (config.Name, config.Code.ImportPath) = ("app", importPath),
            ("src/util.neb", "export local a = 1"),
            ("src/x/util.neb", "export local b = 1"),
            ("src/main.neb", "import \"x/user\""),
            ("src/x/user.neb", "import { b } from \"util\"\nimport { a } from \"../util\"\nprint(a, b)"));

        Assert.Empty(build.Errors);
        Assert.Contains($"local b = {nearest}.b", build.Lua("src/x/user.neb"));
        Assert.Contains($"local a = {above}.a", build.Lua("src/x/user.neb"));
    }

    [Theory]
    [InlineData("root", "require(\"parts/shape\")")]
    [InlineData("package", "require(\"app/parts/shape\")")]
    [InlineData("relative", "require(\"../parts/shape\")")]
    public void ADefaultMethodIsLoadedByTheSamePathAsItsInterface(string importPath, string loaded)
    {
        var build = ProjectBuild.Run(config => (config.Name, config.Code.ImportPath) = ("app", importPath),
            ("src/parts/shape.neb", "local unit = \"cm\"\nexport interface Shape\n    function size(): number\n    function text(): string\n        return tostring(self:size()) .. unit\n    end\nend"),
            ("src/models/square.neb", "import { Shape } from \"../parts/shape\"\nexport class Square implements Shape\n    function size(): number\n        return 4\n    end\nend"));

        Assert.Empty(build.Errors);
        Assert.Contains($"return {loaded}.", build.Lua("src/models/square.neb"));
    }

    [Fact]
    public void ALibraryOfSeveralModulesWorksWhereItIsInstalled()
    {
        _workspace.Write("lib/nebra.toml", "name = \"@own/shapes\"\n[code]\nimport_path = \"package\"\n");
        _workspace.Write("lib/src/init.neb", "export { Square } from \"./model/square\"\nimport { created } from \"./model/base\"\nexport function count(): number\n    return created()\nend");
        _workspace.Write("lib/src/model/base.neb", "local amount = 0\nexport class Base\n    constructor()\n        amount = amount + 1\n    end\nend\nexport function created(): number\n    return amount\nend");
        _workspace.Write("lib/src/model/square.neb", "import { Base } from \"./base\"\nexport class Square extends Base\nend");
        _workspace.Write("lib/src/main.neb", "import { Square } from \"./model/square\"\nimport { count } from \"./init\"\nnew Square()\nprint(count())");
        _workspace.Write("lib/tests/square.test.neb", "import { test, expect } from \"nebra:test\"\nimport { Square } from \"model/square\"\nimport { created } from \"../src/model/base\"\ntest(\"counts\", function()\n    new Square()\n    expect(created()):toBe(1)\nend)");
        Assert.Equal("1", _workspace.Succeed("lib", "run").Output.Trim().Split('\n')[^1]);
        _workspace.Succeed("lib", "test");
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[dependencies]\n\"@own/shapes\" = \"file:../lib/out\"\n");
        _workspace.Write("app/src/main.neb", "import { Square, count } from \"@own/shapes\"\nimport { Square as Same } from \"@own/shapes/model/square\"\nnew Square()\nnew Same()\nprint(count())");
        _workspace.Write("app/src/model/base.neb", "print(\"not the one of the library\")");
        _workspace.Succeed("app", "install");

        Assert.Equal("2", _workspace.Succeed("app", "run").Output.Trim().Split('\n')[^1]);
    }

    [Fact]
    public void SingleFilesLoadTheirModulesFromWhereTheyAreWritten()
    {
        _workspace.Write("loose/tool.neb", "import { a } from \"./parts/a\"\nprint(a)");
        _workspace.Write("loose/parts/a.neb", "import { b } from \"./b\"\nimport { c } from \"../c\"\nexport local a = b .. c");
        _workspace.Write("loose/parts/b.neb", "export local b = \"b\"");
        _workspace.Write("loose/c.neb", "export local c = \"c\"");
        _workspace.Write("loose/parts/up.neb", "import { c } from \"../c\"\nimport { b } from \"b\"\nprint(c .. b)");

        Assert.Equal("bc", _workspace.Succeed("loose", "run", "tool.neb").Output.Trim());
        Assert.Equal("bc", _workspace.Succeed(".", "run", "loose/tool.neb").Output.Trim());
        Assert.Equal("cb", _workspace.Succeed("loose/parts", "run", "up.neb").Output.Trim());
    }

    [Fact]
    public void TestsShareTheModulesOfTheProjectHoweverTheyNameThem()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");
        _workspace.Write("app/src/state.neb", "print(\"state\")\nexport class State\n    static value: number = 0\nend");
        _workspace.Write("app/src/area/user.neb", "import { State } from \"../state\"\nexport function use(): number\n    State.value = State.value + 1\n    return State.value\nend");
        _workspace.Write("app/tests/support/helper.neb", "import { use } from \"../../src/area/user\"\nexport function twice(): number\n    use()\n    return use()\nend");
        _workspace.Write("app/tests/deep/a.test.neb", "import { test, expect } from \"nebra:test\"\nimport { State } from \"state\"\nimport { twice } from \"../support/helper\"\ntest(\"a\", function()\n    local used = twice()\n    expect(State.value):toBe(used)\nend)");
        _workspace.Write("app/tests/b.test.neb", "import { test, expect } from \"nebra:test\"\nimport { State } from \"../src/state\"\nimport { twice } from \"./support/helper\"\ntest(\"b\", function()\n    local used = twice()\n    expect(State.value):toBe(used)\nend)");

        var output = _workspace.Succeed("app", "test").Output;

        Assert.Single(output.Split('\n'), line => line.Trim() == "state");
    }

    [Fact]
    public void AFileTheBuildDoesNotWriteCannotBeImported()
    {
        var build = ProjectBuild.Run(config => config.Code.Libs = ["host"],
            ("other/lib.neb", "export local a = 1\nexport interface Shape\nend"),
            ("host/given.neb", "export local g = 1"),
            ("src/main.neb", "import { a } from \"../other/lib\"\nimport type { Shape } from \"../other/lib\"\nimport { g } from \"given\"\nlocal s: Shape? = nil\nprint(a, g, s)"));

        var error = Assert.Single(build.Errors);
        Assert.Equal((DiagnosticCode.ErrModuleOutsideSource, 1), (error.Code, error.Span.StartLn));
    }

    [Theory]
    [InlineData("require(%s)", true)]
    [InlineData("Package.Require(%s)", false)]
    public void ADotInAModuleNameIsReportedWhereRequireTakesItApart(string statement, bool isReported)
    {
        var build = ProjectBuild.Run(config => config.Code.ImportStatement = statement,
            ("src/a.b.neb", "export local a = 1"),
            ("src/main.neb", "import { a } from \"./a.b\"\nprint(a)"));

        Assert.Empty(build.Errors);
        Assert.Equal(isReported, build.Compiler.Diagnostics.Diagnostics.Any(diagnostic => diagnostic.Code == DiagnosticCode.WrnModuleNameWithDot));
    }

    [Fact]
    public void FilesThatDifferInCaseAreTwoModulesOnLinux()
    {
        if (!OperatingSystem.IsLinux()) return;

        var build = ProjectBuild.Run(_ => { },
            ("src/Foo.neb", "export local v: number = 1"),
            ("src/foo.neb", "import { v } from \"Foo\"\nexport local w: number = v + 1"),
            ("src/main.neb", "import { w } from \"foo\"\nprint(w)"));

        Assert.Empty(build.Errors);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("src")]
    public void AModuleOfTheProjectIsFoundBeforeAPackageOfTheSameName(string source)
    {
        var code = source == "." ? "" : source + "/";
        var build = ProjectBuild.Run(_ => { },
            ("nebra_modules/shapes/nebra.toml", $"name = \"shapes\"\nsource = \"{source}\""),
            ($"nebra_modules/shapes/{code}init.neb", "export local size = \"of the package\""),
            ("src/shapes.neb", "export local size = 5"),
            ("src/main.neb", "import { size } from \"shapes\"\nlocal own: number = size\nprint(own)"));

        Assert.Empty(build.Errors);
    }

    [Fact]
    public void AQuoteInAPathIsEscaped()
    {
        if (OperatingSystem.IsWindows()) return;

        var build = ProjectBuild.Run(_ => { }, ("src/we\"ird.neb", "export local x = 1"), ("src/main.neb", "import { x } from 'we\"ird'\nprint(x)"));

        Assert.Empty(build.Errors);
        Assert.Contains("""require("we\"ird")""", build.Lua("src/main.neb"));
    }

    [Theory]
    [InlineData("[code]\nimport_statement = \"require\"", "import_statement needs a '%s'")]
    [InlineData("[code]\nimport_path = \"package\"", "'name' has to be set")]
    public void SettingsThatCannotLoadAModuleAreErrors(string settings, string message)
    {
        _workspace.Write("app/nebra.toml", settings);
        _workspace.Write("app/src/main.neb", "print(1)");

        Assert.Contains(message, _workspace.Fail("app", "build").Errors);
    }

    [Fact]
    public void EveryMissingMemberIsReported()
    {
        var build = ProjectBuild.Run(_ => { },
            ("src/lib.neb", "local v: number = 2\nexport local w = v"),
            ("src/main.neb", "import { u } from \"lib\"\nimport { u as other } from \"lib\"\nimport { u as third, v, v as fourth } from \"lib\"\nprint(u, other, third, v, fourth, 1)"));

        Assert.Equal([1, 2, 3, 3, 3], build.Errors.Select(error => error.Span.StartLn).Order());
    }
}
