using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary><c>nebra build</c> and <c>nebra run</c> with the files to compile named on the command line.</summary>
public sealed class SingleFileTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void DirectoriesWithACommonPrefixAreToldApart()
    {
        _workspace.Write("app/src/one.neb", "print(1)");
        _workspace.Write("app/src2/two.neb", "print(2)");

        _workspace.Succeed("app", "build", "src/one.neb", "src2/two.neb");

        Assert.True(_workspace.Exists("app/out/src/one.lua"));
        Assert.True(_workspace.Exists("app/out/src2/two.lua"));
    }

    [Theory]
    [InlineData("file not found: src/missing.neb", "src/one.neb", "src/missing.neb")]
    [InlineData("unexpected argument 'foo.txt'", "src/one.neb", "foo.txt")]
    [InlineData("unexpected argument '--no-claen'", "--no-claen")]
    [InlineData("'types.d.neb' only declares types", "src/one.neb", "types.d.neb")]
    [InlineData("file not found: missing.toml", "missing.toml", "src/one.neb")]
    [InlineData("'folder.neb' is a directory, not a file", "folder.neb")]
    [InlineData("second configuration", "nebra.toml", "nebra.toml", "src/one.neb")]
    public void BuildRefusesArgumentsItCannotUse(string message, params string[] arguments)
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");
        _workspace.Write("app/src/one.neb", "print(1)");
        _workspace.Write("app/foo.txt", "");
        _workspace.Write("app/folder.neb/two.neb", "print(2)");
        _workspace.Write("app/types.d.neb", "declare x: number");

        var result = _workspace.Fail("app", ["build", .. arguments]);

        Assert.Contains(message, result.Errors);
        Assert.False(_workspace.Exists("app/out"));
    }

    [Fact]
    public void RunDoesNotFallBackToTheProjectForAMissingFile()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");
        _workspace.Write("app/src/main.neb", "print(\"project\")");

        var result = _workspace.Fail("app", "run", "src/missing.neb");

        Assert.Contains("file not found: src/missing.neb", result.Errors);
        Assert.DoesNotContain("project", result.Output);
    }

    [Theory]
    [InlineData("app", "src/first.neb")]
    [InlineData("app/src", "first.neb")]
    [InlineData(".", "app/src/first.neb")]
    [InlineData("app/src", "../nebra.toml", "first.neb")]
    public void TheProjectOfAFileConfiguresIt(string directory, params string[] arguments)
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\noutput = \"dist\"\nentry = \"main.neb\"\n[code]\nindex_base = 1\n");
        _workspace.Write("app/src/main.neb", "print(\"entry\")");
        _workspace.Write("app/src/first.neb", "local t = { 7, 8 }\nprint(t[1])");

        Assert.Equal("7", _workspace.Succeed(directory, ["run", .. arguments]).Output.Trim());
        _workspace.Succeed(directory, ["build", .. arguments]);

        Assert.True(_workspace.Exists("app/dist/first.lua"));
        Assert.False(_workspace.Exists("app/dist/main.lua"));
        Assert.False(_workspace.Exists("app/dist/app.d.neb"));
        Assert.False(_workspace.Exists("out"));
        Assert.False(_workspace.Exists("app/out"));
        Assert.False(_workspace.Exists("app/src/out"));
    }

    [Fact]
    public void AFileOfNoProjectIsCompiledWithTheDefaults()
    {
        _workspace.Write("app/nebra.toml", "output = \"dist\"\n[code]\nindex_base = 1\n");
        _workspace.Write("elsewhere/script.neb", "local t = { 7, 8 }\nprint(t[1])");

        Assert.Equal("8", _workspace.Succeed("app", "run", "../elsewhere/script.neb").Output.Trim());
        _workspace.Succeed("app", "build", "../elsewhere/script.neb");

        Assert.True(_workspace.Exists("app/out/script.lua"));
    }

    [Theory]
    [InlineData("nebra.toml")]
    [InlineData("other.toml")]
    public void ABrokenConfigurationIsNotReplacedByTheDefaults(string name)
    {
        _workspace.Write($"app/{name}", "target = \"9.9\"");
        _workspace.Write("app/src/one.neb", "print(1)");
        string[] files = name == "nebra.toml" ? ["src/one.neb"] : [name, "src/one.neb"];

        Assert.Contains("9.9", _workspace.Fail("app", ["build", .. files]).Errors);
        Assert.Contains("9.9", _workspace.Fail("app", ["run", .. files]).Errors);
        Assert.False(_workspace.Exists("app/out"));
    }

    [Fact]
    public void WhatAFileImportsIsCompiledWithIt()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");
        _workspace.Write("app/src/lib/text.neb", "export function shout(text: string): string\n    return text .. \"!\"\nend");
        _workspace.Write("app/src/tool.neb", "import { shout } from \"lib/text\"\nprint(shout(\"hi\"))");
        _workspace.Write("app/scripts/near.neb", "export local word = \"near\"");
        _workspace.Write("app/scripts/gen.neb", "import { shout } from \"lib/text\"\nimport { word } from \"near\"\nprint(shout(word))");
        _workspace.Write("loose/tools/x.neb", "import { word } from \"y\"\nprint(word)");
        _workspace.Write("loose/tools/y.neb", "export local word = \"loose\"");

        Assert.Equal("hi!", _workspace.Succeed("app", "run", "src/tool.neb").Output.Trim());
        Assert.Equal("near!", _workspace.Succeed("app", "run", "scripts/gen.neb").Output.Trim());
        Assert.Equal("loose", _workspace.Succeed("loose", "run", "tools/x.neb").Output.Trim());

        _workspace.Succeed("app", "build", "src/tool.neb");
        Assert.True(_workspace.Exists("app/out/lib/text.lua"));
    }

    [Fact]
    public void AProgramRunsWhereNebraWasStarted()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");
        _workspace.Write("app/src/main.neb", "print(io.open(\"input.txt\") ~= nil)");
        _workspace.Write("app/data/input.txt", "");

        Assert.Equal("true", _workspace.Succeed("app/data", "run").Output.Trim());
        Assert.Equal("true", _workspace.Succeed("app/data", "run", "../src/main.neb").Output.Trim());
    }
}
