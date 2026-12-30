using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>No file a build writes replaces another one of it, or one the project is built from.</summary>
public sealed class OutputClashTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("docs/index.md")]
    [InlineData("docs/modules/main.md")]
    [InlineData("docs/html/index.html")]
    [InlineData("docs/html/assets/style.css")]
    [InlineData("main.lua")]
    [InlineData("main.lua.map")]
    [InlineData("app.d.neb")]
    public void AnAssetCannotReplaceWhatIsGenerated(string target)
    {
        Write($"source_maps = true\ngenerate_docs = true\n[assets]\n\"mine\" = \"{target}\"\n");
        _workspace.Write("app/mine", "mine");

        var result = _workspace.Fail("app", "build");

        Assert.Contains($"error: asset 'mine' would replace '{target}', which the build writes itself", result.Errors);
        Assert.False(_workspace.Exists("app/out"));
    }

    [Fact]
    public void AnAssetCanBeNextToTheDocumentation()
    {
        Write("generate_docs = true\n[assets]\n\"mine\" = \"docs/guide.md\"\n");
        _workspace.Write("app/mine", "mine");

        _workspace.Succeed("app", "build");

        Assert.Equal("mine", _workspace.Read("app/out/docs/guide.md"));
        Assert.True(_workspace.Exists("app/out/docs/index.md"));
    }

    [Fact]
    public void PagesOfDeletedModulesAreRemoved()
    {
        Write("generate_docs = true\n");
        _workspace.Write("app/src/other.neb", "export local y = 1");
        _workspace.Succeed("app", "build");
        Assert.True(_workspace.Exists("app/out/docs/html/modules/other.html"));

        File.Delete(_workspace.PathOf("app/src/other.neb"));
        var result = _workspace.Succeed("app", "build");

        Assert.Equal("", result.Errors);
        Assert.False(_workspace.Exists("app/out/docs/html/modules/other.html"));
        Assert.False(_workspace.Exists("app/out/docs/modules/other.md"));
        Assert.True(_workspace.Exists("app/out/docs/modules/main.md"));
    }

    [Theory]
    [InlineData("nebra.toml")]
    [InlineData("nebra.lock")]
    [InlineData("src/main.neb")]
    [InlineData("nebra_modules/lib/init.lua")]
    [InlineData(".nebra/output.json")]
    public void AnAssetCannotReplaceWhatTheProjectIsBuiltFrom(string target)
    {
        Write($"output = \".\"\n[assets]\n\"template\" = \"{target}\"\n");
        _workspace.Write("app/template", "template");
        var before = _workspace.Exists($"app/{target}") ? _workspace.Read($"app/{target}") : null;

        var result = _workspace.Fail("app", "build");

        Assert.Contains($"error: asset 'template' would replace '{target}', which the project is built from", result.Errors);
        Assert.Equal(before, _workspace.Exists($"app/{target}") ? _workspace.Read($"app/{target}") : null);
    }

    [Fact]
    public void AnAssetCannotReplaceAnother()
    {
        Write("output = \".\"\n[assets]\n\"first\" = \"second\"\n\"second\" = \"third\"\n");
        _workspace.Write("app/first", "1");
        _workspace.Write("app/second", "2");

        Assert.Contains("error: asset 'first' would replace 'second', which is an asset itself", _workspace.Fail("app", "build").Errors);
        Assert.Equal("2", _workspace.Read("app/second"));
    }

    [Fact]
    public void TheLuaOfASourceDoesNotReplaceAnAssetOfItsName()
    {
        Write("source = \".\"\noutput = \".\"\n[assets]\n\"src/main.lua\" = \"src/main.lua\"\n");
        _workspace.Write("app/src/main.lua", "mine");

        Assert.Contains("error: asset 'src/main.lua' is a file the build writes itself", _workspace.Fail("app", "build").Errors);
        Assert.Equal("mine", _workspace.Read("app/src/main.lua"));
    }

    [Fact]
    public void CopiedTemplatesAreNoSources()
    {
        Write("source = \".\"\noutput = \".\"\n[assets]\n\"templates\" = \"copies\"\n");
        _workspace.Write("app/templates/one.neb", "export local one = 1");

        var first = _workspace.Succeed("app", "build").Output;
        _workspace.Write("app/templates/one.neb", "export local one = 2");
        var second = _workspace.Succeed("app", "build").Output;

        Assert.Equal(first, second);
        Assert.Equal("export local one = 2", _workspace.Read("app/copies/one.neb"));
    }

    [Theory]
    [InlineData("source = \".\"\noutput = \".\"\n")]
    [InlineData("output = \".\"\nglobals = [\"app.d.neb\"]\n")]
    public void HandwrittenDeclarationsAreNotReplacedByGeneratedOnes(string settings)
    {
        Write(settings);
        const string declarations = "declare function hostCall(): number\n";
        _workspace.Write("app/app.d.neb", declarations);
        _workspace.Write("app/src/main.neb", "export local x = hostCall()");

        var result = _workspace.Fail("app", "build");

        Assert.Contains("error: the declarations generated for the project would replace 'app.d.neb', which is written by hand", result.Errors);
        Assert.DoesNotContain("E1002", result.Errors);
        Assert.Equal(declarations, _workspace.Read("app/app.d.neb"));
    }

    [Fact]
    public void GeneratedDeclarationsAreReplacedWithoutARecordOfThem()
    {
        Write("source = \".\"\noutput = \".\"\n");
        _workspace.Succeed("app", "build");
        Directory.Delete(_workspace.PathOf("app/.nebra"), recursive: true);
        _workspace.Write("app/src/main.neb", "export local renamed = 1");

        _workspace.Succeed("app", "build");

        Assert.Contains("renamed", _workspace.Read("app/app.d.neb"));
    }

    [Fact]
    public void ADirectoryInTheWayOfAFileIsNamed()
    {
        Write("");
        _workspace.Write("app/src/x.neb", "export local x = 1");
        _workspace.Write("app/src/x.lua/inner.neb", "export local y = 1");

        Assert.Contains("error: 'x.lua/inner.lua' cannot be written, as 'x.lua' is a file in the output", _workspace.Fail("app", "build").Errors);
        Assert.False(_workspace.Exists("app/out"));
    }

    [Fact]
    public void APackageOfAnnotationsNeedsNoDocumentation()
    {
        Write("generate_docs = true\nannotations = [\"src/annotations\"]\n");
        File.Move(_workspace.PathOf("app/src/main.neb"), _workspace.PathOf("app/src/unused.txt"));
        _workspace.Write("app/src/annotations/memo.neb", "export annotation function memo(target)\nend\n");

        Assert.Contains("0 file(s)", _workspace.Succeed("app", "build").Output);
    }

    [Fact]
    public void ABinaryDoesNotReplaceASource()
    {
        Write("entry = \"main\"\n");

        var result = _workspace.Fail("app", "compile", "--out", "src/main.neb");

        Assert.Contains("error: cannot write the binary to 'src/main.neb', which the project is built from", result.Errors);
        Assert.Equal("export local x = 1", _workspace.Read("app/src/main.neb"));
    }

    [Theory]
    [InlineData("\"extra.lua\" = \"extra.lua\"", "asset 'extra.lua' not found")]
    [InlineData("\"src/main.neb\" = \"../copy.neb\"", "the target '../copy.neb' of asset 'src/main.neb' is outside of the output directory")]
    public void ABinaryNeedsEveryAsset(string asset, string message)
    {
        Write($"[assets]\n{asset}\n");

        foreach (var command in (string[])["build", "compile"])
        {
            var result = _workspace.Fail("app", command);

            Assert.Contains($"error: {message}", result.Errors);
            Assert.DoesNotContain("[2/5]", result.Output);
        }

        Assert.False(_workspace.Exists(OperatingSystem.IsWindows() ? "app/app.exe" : "app/app"));
    }

    private void Write(string settings)
    {
        _workspace.Write("app/nebra.toml", $"name = \"app\"\n{settings}");
        _workspace.Write("app/src/main.neb", "export local x = 1");
    }
}
