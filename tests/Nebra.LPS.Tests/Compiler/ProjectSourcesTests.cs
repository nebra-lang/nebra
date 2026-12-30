using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Annotation files that lie in the source directory of their project, as in a package with <c>source = "."</c>.</summary>
public sealed class ProjectSourcesTests : IDisposable
{
    private const string Annotation = """
        import { loud } from "./util/text"
        export local annotation = { target = "Function" }
        export function apply(target: any): any
            return { target, ir.exprStmt(ir.call("print", { loud("tag") })) }
        end
        """;

    private const string Helper = "export function loud(text: string) return ir.stringLiteral(text:upper()) end\n";

    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData(".", "annotations")]
    [InlineData(".", "./annotations/")]
    [InlineData("src", "src/annotations")]
    public void AnnotationFilesAreNoSources(string source, string annotations)
    {
        var directory = source == "." ? "app" : "app/src";
        _workspace.Write("app/nebra.toml", $"name = \"app\"\nsource = \"{source}\"\ngenerate_docs = true\nannotations = [\"{annotations}\"]\n");
        _workspace.Write($"{directory}/annotations/Tag.neb", Annotation);
        _workspace.Write($"{directory}/annotations/util/text.neb", Helper);
        _workspace.Write($"{directory}/main.neb", "@Tag\nexport function hello() print(\"hello\") end\nhello()\n");
        _workspace.Write($"{directory}/main.test.neb", "import { test } from \"nebra:test\"\ntest(\"runs\", function() end)\n");

        Assert.Contains("Build SUCCESS: 2 file(s)", _workspace.Succeed("app", "build").Output);
        Assert.False(_workspace.Exists("app/out/annotations"));
        Assert.DoesNotContain("annotation", _workspace.Read("app/out/app.d.neb"));
        Assert.DoesNotContain("annotations", _workspace.Read("app/out/docs/index.md"));
        Assert.Equal("TAG\nhello\n", _workspace.Succeed("app", "run").Output);
        Assert.Contains("all 1 test(s) passed", _workspace.Succeed("app", "test").Output);
    }

    [Fact]
    public void AnAnnotationBelowTheTestsIsNoTest()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\nannotations = [\"tests/annotations\"]\n");
        _workspace.Write("app/src/main.neb", "print(1)\n");
        _workspace.Write("app/tests/annotations/Tag.neb", Annotation);
        _workspace.Write("app/tests/annotations/util/text.neb", Helper);
        _workspace.Write("app/tests/main.neb", "import { test } from \"nebra:test\"\ntest(\"runs\", function() end)\n");

        Assert.Contains("all 1 test(s) passed", _workspace.Succeed("app", "test").Output);
    }

    [Fact]
    public void AHelperModuleTheProgramImportsIsBuilt()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\nsource = \".\"\nannotations = [\"annotations\"]\n");
        _workspace.Write("app/annotations/names.neb", "export function shout(name: string): string return name:upper() end\n");
        _workspace.Write("app/main.neb", "import { shout } from \"./annotations/names\"\nprint(shout(\"app\"))\n");

        _workspace.Succeed("app", "build");

        Assert.True(_workspace.Exists("app/out/annotations/names.lua"));
        Assert.Equal("APP\n", _workspace.Succeed("app", "run").Output);
    }

    [Fact]
    public void ADirectoryWithSourcesAndAnnotationsKeepsItsSources()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\nannotations = [\"src\"]\n");
        _workspace.Write("app/src/Tag.neb", "export local annotation = { target = \"Function\" }\nexport function apply(target: any): any return { target, ir.nilLiteral() and nil } end\n");
        _workspace.Write("app/src/main.neb", "print(1)\n");

        Assert.Contains("Build SUCCESS: 1 file(s)", _workspace.Succeed("app", "build").Output);
        Assert.True(_workspace.Exists("app/out/main.lua"));
    }

    [Fact]
    public void APackageThatOnlyBringsAnnotationsIsChecked()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\nsource = \".\"\nannotations = [\"annotations\"]\n");
        _workspace.Write("app/annotations/Tag.neb", Annotation);
        _workspace.Write("app/annotations/util/text.neb", Helper);
        _workspace.Succeed("app", "build");

        _workspace.Write("app/annotations/Tag.neb", Annotation + "\nlocal wrong: string = 1\n");

        Assert.Contains("E2001", _workspace.Fail("app", "build").Errors);
    }

    [Fact]
    public void APackageShippedAsLuaWithItsAnnotationsKeepsItsDeclarations()
    {
        _workspace.Write("lib/nebra.toml", "name = \"lib\"\nsource = \".\"\noutput = \".\"\nannotations = [\"annotations\"]\n");
        _workspace.Write("lib/annotations/Tag.neb", Annotation);
        _workspace.Write("lib/annotations/util/text.neb", Helper);
        _workspace.Write("lib/init.neb", "export function answer(): number return 42 end\n");
        _workspace.Succeed("lib", "build");
        File.Delete(_workspace.PathOf("lib/init.neb"));
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[dependencies]\nlib = \"file:../lib\"\n");
        _workspace.Write("app/src/main.neb", "import { answer } from \"lib\"\n@Tag\nfunction hello() print(answer() + 1) end\nhello()\n");
        _workspace.Succeed("app", "install");

        Assert.Equal("TAG\n43\n", _workspace.Succeed("app", "run").Output);
    }
}
