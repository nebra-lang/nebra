using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What <c>nebra build</c> puts into the output directory besides the Lua of the usual sources.</summary>
public sealed class BuildOutputTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public BuildOutputTests() => _workspace.Write("app/src/main.neb", "export local x = 1");

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("@my-org/core", "core.d.neb")]
    [InlineData("core", "core.d.neb")]
    [InlineData("../core", "core.d.neb")]
    [InlineData("core/", "core.d.neb")]
    [InlineData("my:core?", "my-core-.d.neb")]
    public void DeclarationsAreNamedLikeThePackage(string name, string file)
    {
        _workspace.Write("app/nebra.toml", $"name = \"{name}\"");

        _workspace.Succeed("app", "build");

        Assert.True(_workspace.Exists($"app/out/{file}"));
        Assert.False(_workspace.Exists("app/core.d.neb"));
    }

    [Fact]
    public void DirectoriesNamedLikeBuildOutputHoldSources()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");
        _workspace.Write("app/src/bin/tool.neb", "export function b(): number\n    return 5\nend");
        _workspace.Write("app/src/.hidden/part.neb", "export local h = 6");
        _workspace.Write("app/src/main.neb", "import { b } from \"./bin/tool\"\nimport { h } from \".hidden/part\"\nprint(b(), h)");
        _workspace.Write("app/src/obj/loaded.neb", "print(1)");
        _workspace.Write("app/src/native/native.csproj", "<Project />");
        _workspace.Write("app/src/native/bin/copy.neb", "print(1)");

        _workspace.Succeed("app", "build");

        Assert.True(_workspace.Exists("app/out/bin/tool.lua"));
        Assert.True(_workspace.Exists("app/out/obj/loaded.lua"));
        Assert.False(_workspace.Exists("app/out/native/bin/copy.lua"));
        Assert.True(_workspace.Exists("app/out/.hidden/part.lua"));
    }

    [Fact]
    public void ScriptsRunBeforeAndAfterABuild()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[scripts]\npre_build = [\"echo first\"]\npost_build = [\"echo last\", \"exit 3\"]\n");

        var (_, output, _) = _workspace.Fail("app", "build");

        Assert.True(output.IndexOf("\nfirst", StringComparison.Ordinal) < output.IndexOf("Build SUCCESS", StringComparison.Ordinal));
        Assert.True(output.IndexOf("Build SUCCESS", StringComparison.Ordinal) < output.IndexOf("\nlast", StringComparison.Ordinal));
        Assert.True(_workspace.Exists("app/out/main.lua"));
    }

    [Fact]
    public void InstalledPackagesStayOutOfTheOutputOfAFlatProject()
    {
        _workspace.Write("lib/nebra.toml", "name = \"lib\"");
        _workspace.Write("lib/init.neb", "export local x = 1");
        _workspace.Write("lib/init.lua", "return { x = 1 }");
        _workspace.Write("app/nebra.toml", "name = \"app\"\nsource = \".\"\n[dependencies]\nlib = \"file:../lib\"\n");
        File.Delete(_workspace.PathOf("app/src/main.neb"));
        _workspace.Write("app/main.neb", "import { x } from \"lib\"\nprint(x)");
        _workspace.Succeed("app", "install");

        _workspace.Succeed("app", "build");

        Assert.True(_workspace.Exists("app/out/main.lua"));
        Assert.False(_workspace.Exists("app/out/nebra_modules"));
    }

    [Fact]
    public void AssetsAreCopiedIntoDirectoriesAndUnderNewNames()
    {
        _workspace.Write("app/nebra.toml", """
            name = "app"
            [assets]
            "a.txt" = "folder/"
            "b.txt" = "folder/renamed.txt"
            "c.txt" = "."
            "ui" = "web"
            "." = "all"
            """);
        foreach (var file in new[] { "a.txt", "b.txt", "c.txt", "ui/index.html", "ui/js/app.js" }) _workspace.Write($"app/{file}", file);
        File.SetAttributes(_workspace.PathOf("app/a.txt"), FileAttributes.ReadOnly);

        _workspace.Succeed("app", "build");
        _workspace.Succeed("app", "build", "--no-clean");

        Assert.Equal("a.txt", _workspace.Read("app/out/folder/a.txt"));
        Assert.Equal("b.txt", _workspace.Read("app/out/folder/renamed.txt"));
        Assert.Equal("c.txt", _workspace.Read("app/out/c.txt"));
        Assert.Equal("ui/js/app.js", _workspace.Read("app/out/web/js/app.js"));
        Assert.Equal("ui/index.html", _workspace.Read("app/out/all/ui/index.html"));
        Assert.False(_workspace.Exists("app/out/all/out"));
        File.SetAttributes(_workspace.PathOf("app/a.txt"), FileAttributes.Normal);
        File.SetAttributes(_workspace.PathOf("app/out/folder/a.txt"), FileAttributes.Normal);
        File.SetAttributes(_workspace.PathOf("app/out/all/a.txt"), FileAttributes.Normal);
    }

    [Theory]
    [InlineData("nope.neb")]
    [InlineData("nope")]
    [InlineData("game/main.lua")]
    public void AnEntryThatDoesNotExistIsReportedByTheBuild(string entry)
    {
        _workspace.Write("app/nebra.toml", $"name = \"app\"\nentry = \"{entry}\"\n");

        Assert.Equal($"warning: nebra.toml(2,1): the entry '{entry}' does not exist in 'src'", _workspace.Succeed("app", "build").Errors.Trim());
    }

    [Theory]
    [InlineData("main", "")]
    [InlineData("main.neb", "")]
    [InlineData("main.lua", "")]
    [InlineData("start.lua", "[assets]\n\"boot.lua\" = \"start.lua\"\n")]
    public void AnEntryAmongTheOutputIsFine(string entry, string assets)
    {
        _workspace.Write("app/boot.lua", "print(1)\n");
        _workspace.Write("app/nebra.toml", $"name = \"app\"\nentry = \"{entry}\"\n{assets}");

        Assert.Empty(_workspace.Succeed("app", "build").Errors);
    }

    [Theory]
    [InlineData("", "./")]
    [InlineData(".", "./")]
    [InlineData("build/", "build/")]
    [InlineData("build/lua", "build/lua/")]
    public void TheBuildSaysWhereTheOutputIs(string output, string shown)
    {
        _workspace.Write("app/nebra.toml", $"name = \"app\"\noutput = \"{output}\"\n");

        Assert.Contains($"compiled to '{shown}'.", _workspace.Succeed("app", "build").Output);
        Assert.Contains($"compiled to '{shown}'.", _workspace.Succeed("app", "build", "src/main.neb").Output);
        Assert.True(_workspace.Exists($"app/{shown}main.lua"));
    }

    /// <summary>What an earlier build left in the output is cleaned before the assets are copied.</summary>
    [Theory]
    [InlineData("\"a.txt\" = \"d\"", "\"ui\" = \"d\"", "d/index.html")]
    [InlineData("\"ui\" = \"d\"", "\"a.txt\" = \"d\"", "d")]
    [InlineData("\"a.txt\" = \"d/x\"", "\"a.txt\" = \"d/x/\"", "d/x/a.txt")]
    public void AnAssetCanTakeThePlaceOfOneOfAnEarlierBuild(string before, string after, string copied)
    {
        _workspace.Write("app/a.txt", "a");
        _workspace.Write("app/ui/index.html", "");
        _workspace.Write("app/nebra.toml", $"name = \"app\"\n[assets]\n{before}\n");
        _workspace.Succeed("app", "build");
        _workspace.Write("app/nebra.toml", $"name = \"app\"\n[assets]\n{after}\n");

        Assert.Contains("warning: ", _workspace.Succeed("app", "run").Errors);
        Assert.Contains("Build FAILED.", _workspace.Fail("app", "build", "--no-clean").Errors);
        Assert.Empty(_workspace.Succeed("app", "build").Errors);
        Assert.True(_workspace.Exists("app/out/" + copied));
        Assert.Empty(_workspace.Succeed("app", "run").Errors);
    }

    [Theory]
    [InlineData("\"a.txt\" = \"d.txt\"\n\"b.txt\" = \"d.txt\"", "the assets 'a.txt' and 'b.txt' both write 'd.txt'")]
    [InlineData("\"ui\" = \"web\"\n\"a.txt\" = \"web/index.html\"", "the assets 'ui' and 'a.txt' both write 'web/index.html'")]
    [InlineData("\"ui\" = \"\"\n\"other/index.html\" = \".\"", "the assets 'ui' and 'other/index.html' both write 'index.html'")]
    [InlineData("\"a.txt\" = \"main.lua\"", "asset 'a.txt' would replace 'main.lua', which the build writes itself")]
    [InlineData("\"a.txt\" = \"main.lua.map\"", "asset 'a.txt' would replace 'main.lua.map', which the build writes itself")]
    [InlineData("\"a.txt\" = \"app.d.neb\"", "asset 'a.txt' would replace 'app.d.neb', which the build writes itself")]
    [InlineData("\"lua\" = \"game\"", "asset 'lua' would replace 'game/level.lua', which the build writes itself")]
    [InlineData("\"a.txt\" = \"game\"", "the target 'game' of asset 'a.txt' is a directory; end it with a slash to put the file into it")]
    [InlineData("\"ui\" = \"main.lua\"", "asset 'ui' needs the directory 'main.lua' in the output, which is a file there")]
    [InlineData("\"a.txt\" = \"d\"\n\"b.txt\" = \"d/b.txt\"", "asset 'b.txt' needs the directory 'd' in the output, which is a file there")]
    [InlineData("\"deep\" = \"\"", "asset 'deep' writes the file 'game', which is a directory in the output")]
    public void AnAssetThatClashesWithAnotherOutputFailsTheBuild(string assets, string message)
    {
        _workspace.Write("app/nebra.toml", $"name = \"app\"\nsource_maps = true\n[assets]\n{assets}\n");
        _workspace.Write("app/src/game/level.neb", "print(1)\n");
        foreach (var file in new[] { "a.txt", "b.txt", "ui/index.html", "other/index.html", "lua/level.lua", "deep/game" }) _workspace.Write($"app/{file}", file);
        _workspace.Write("app/out/earlier.lua", "");

        Assert.Contains($"error: {message}\n", _workspace.Fail("app", "build").Errors.ReplaceLineEndings("\n"));
        Assert.True(_workspace.Exists("app/out/earlier.lua"));
        Assert.False(_workspace.Exists("app/out/main.lua"));

        Assert.Contains($"warning: {message}\n", _workspace.Succeed("app", "run").Errors.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("a.txt", _workspace.Read("app/out/main.lua"));
    }

    [Fact]
    public void DirectoriesOfAssetsCanShareOneTarget()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[assets]\n\"ui\" = \"web\"\n\"other\" = \"web\"\n\"a.txt\" = \"web/\"\n");
        foreach (var file in new[] { "a.txt", "ui/js/one.js", "other/js/two.js" }) _workspace.Write($"app/{file}", file);

        Assert.Empty(_workspace.Succeed("app", "build").Errors);

        foreach (var file in new[] { "a.txt", "js/one.js", "js/two.js" }) Assert.True(_workspace.Exists("app/out/web/" + file));
    }

    [Theory]
    [InlineData("nope.txt", "nope.txt", "asset 'nope.txt' not found")]
    [InlineData("a.txt", "../escape.txt", "outside of the output directory")]
    [InlineData("ui", "../out2", "outside of the output directory")]
    public void AnAssetThatCannotBeCopiedFailsTheBuild(string asset, string target, string message)
    {
        _workspace.Write("app/nebra.toml", $"name = \"app\"\n[assets]\n\"{asset}\" = \"{target}\"\n");
        _workspace.Write("app/a.txt", "");
        _workspace.Write("app/ui/index.html", "");
        _workspace.Write("app/out/earlier.lua", "");

        Assert.Contains(message, _workspace.Fail("app", "build").Errors);
        Assert.Contains(message, _workspace.Fail("app", "build", "src/main.neb").Errors);
        Assert.False(_workspace.Exists("app/out/main.lua"));
        Assert.True(_workspace.Exists("app/out/earlier.lua"));

        Assert.Contains($"warning: ", _workspace.Succeed("app", "run").Errors);
        Assert.False(_workspace.Exists("app/escape.txt"));
        Assert.False(_workspace.Exists("app/out2"));
    }
}
