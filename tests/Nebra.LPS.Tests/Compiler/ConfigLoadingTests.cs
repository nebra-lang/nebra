using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class ConfigLoadingTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("nebra-config").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string content)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private Config Load(string manifest)
    {
        Write("nebra.toml", manifest);
        return ConfigLoader.LoadProject(Path.Combine(_root, "nebra.toml"), out _);
    }

    private IReadOnlyList<string> WarningsOf(string manifest)
    {
        Write("nebra.toml", manifest);
        ConfigLoader.LoadProject(Path.Combine(_root, "nebra.toml"), out var warnings);
        return warnings;
    }

    private ConfigException Failure(string manifest)
    {
        return Assert.Throws<ConfigException>(() => Load(manifest));
    }

    [Theory]
    [InlineData("minfy = true", "(1,1): unknown key 'minfy' is ignored. Did you mean 'minify'?")]
    [InlineData("name = \"a\"\n\n[code]\nindexbase = 1", "(4,1): unknown key 'indexbase' in [code] is ignored. Did you mean 'index_base'?")]
    [InlineData("[mangle]\nenable = true", "(2,1): unknown key 'enable' in [mangle] is ignored. Did you mean 'enabled'?")]
    [InlineData("[rulez]\nstrict_nil = true\nallow_any = false", "(1,2): unknown section 'rulez' is ignored. Did you mean 'rules'?")]
    [InlineData("[dev-dependencies]\na = \"b\"", "(1,2): unknown section 'dev-dependencies' is ignored. Did you mean 'dev_dependencies'?")]
    [InlineData("[code]\nstrict_nil = true", "(2,1): unknown key 'strict_nil' in [code] is ignored. 'strict_nil' belongs in [rules]")]
    [InlineData("[rules]\nminify = true", "(2,1): unknown key 'minify' in [rules] is ignored. 'minify' belongs above the first section")]
    [InlineData("code = { nothing_like_it = 1 }", "(1,10): unknown key 'nothing_like_it' in [code] is ignored")]
    [InlineData("[dependencies]\na = { git = \"b\", tagg = \"v1\" }", "(2,18): unknown key 'tagg' of the dependency 'a' is ignored. Did you mean 'tag'?")]
    [InlineData("[sides]\n\"src/**\" = []", "(2,1): \"src/**\" names no side, so its files are not restricted")]
    public void AKeyWithoutEffectIsReported(string manifest, string warning)
    {
        Assert.Equal("nebra.toml" + warning, Assert.Single(WarningsOf(manifest + "\n")));
    }

    [Theory]
    [InlineData("name = [\"a\"]", "(1,8): 'name' has to be a string, but it is a list")]
    [InlineData("version = 1.0", "(1,11): 'version' has to be a string, but it is a number with a fraction")]
    [InlineData("target = [\"5.4\"]", "(1,10): 'target' has to be a string, but it is a list")]
    [InlineData("code = 5", "(1,8): 'code' has to be a table, but it is a whole number")]
    [InlineData("[[rules]]\nstrict_nil = true", "(1,3): 'rules' has to be a table, but it is a list")]
    [InlineData("\n[target]\na = 1", "(2,2): 'target' has to be a string, but it is a table")]
    [InlineData("target.a = 1", "(1,1): 'target' has to be a string, but it is a table")]
    [InlineData("[rules.strict_nil]\na = 1", "(1,2): 'rules.strict_nil' has to be true or false, but it is a table")]
    [InlineData("name = \"a\"\n[[globals]]\na = 1", "(2,3): every entry of 'globals' has to be a string, but one is a table")]
    [InlineData("code = { index_base = \"x\" }", "(1,23): 'code.index_base' has to be a whole number, but it is a string")]
    [InlineData("name = \"ä[\"\n[rules]\nstrict_nil = 1", "(3,14): 'rules.strict_nil' has to be true or false, but it is a whole number")]
    [InlineData("[sides]\n\"a b\" = \"x\"", "(2,9): 'sides.\"a b\"' has to be a list, but it is a string")]
    [InlineData("[code]\nlibs = [\"a\",\n  2]", "(3,3): every entry of 'code.libs' has to be a string, but one is a whole number")]
    [InlineData("[annotations]\nx = 1", "(1,2): 'annotations' has to be a list, but it is a table")]
    public void AValueOfTheWrongTypeNamesItsSetting(string manifest, string message)
    {
        Assert.EndsWith(message, Failure(manifest + "\n").Message);
    }

    [Fact]
    public void KnownKeysAreNotReported()
    {
        Assert.Empty(WarningsOf("""
            name = "a"
            source_maps = true
            code.index_base = 1
            [rules]
            allow_any = false
            [sides]
            "src/**" = ["client", "Shared"]
            [assets]
            "a.png" = "b.png"
            [dependencies]
            a = { git = "b", rev = "c", subdir = "d" }
            [dependencies.b]
            path = "../b"
            """));
    }

    [Theory]
    [InlineData("preset = \"striict\"", "(1,1): invalid preset 'striict'. Expected: relaxed, strict")]
    [InlineData("[code]\nimport_path = \"absolute\"", "(2,1): invalid import_path 'absolute'. Expected: root, package, relative")]
    [InlineData("[code]\nindex_base = 2", "(2,1): invalid index_base '2'. Expected: 0, 1")]
    [InlineData("[code]\nindex_base = -1", "(2,1): invalid index_base '-1'. Expected: 0, 1")]
    [InlineData("[code]\nconcat_operator = \"foo\"", "(2,1): 'foo' cannot join strings. Expected one of: + - * / // % ^ ..")]
    [InlineData("[code]\nconcat_operator = \"&\"", "(2,1): '&' cannot join strings. Expected one of: + - * / // % ^ ..")]
    [InlineData("[sides]\n\"src/**\" = [\"client\", \"cleint\"]", "(2,1): unknown side 'cleint' for \"src/**\". Expected: client, server, shared, all")]
    [InlineData("[code]\nauto_imports = [\"a/Util\", \"Shared\", \"b/Util/init\"]", "(2,1): 'a/Util' and 'b/Util/init' are both known as 'Util', and a file can only have one of them")]
    [InlineData("runtime_global = \"My-Orm.x\"", "(1,1): 'My-Orm.x' is no name Lua can read a global by. Expected a name such as \"MyLibrary\", or several joined by dots")]
    [InlineData("runtime_global = \"My.end\"", "(1,1): 'My.end' is no name Lua can read a global by. Expected a name such as \"MyLibrary\", or several joined by dots")]
    [InlineData("name = \"a\"\nruntime_export = \"foo(%name)\"", "(2,1): runtime_export needs a '%value' where the exports belong, such as \"Package.Export(%name, %value)\"")]
    public void AValueThatMakesNoSenseIsAnError(string manifest, string error)
    {
        Assert.Equal(error, Failure(manifest + "\n").Message);
    }

    [Theory]
    [InlineData("code", "import_statement", "require(%s", "is no Lua expression, such as \"require(%s)\": ')' expected")]
    [InlineData("code", "import_statement", "local x = require(%s)", "is no Lua expression, such as \"require(%s)\": unexpected symbol near 'local'")]
    [InlineData("code", "import_statement", "require(%s) or", "is no Lua expression, such as \"require(%s)\": unexpected symbol near <eof>")]
    [InlineData("code", "import_statement", "require(%s), 1", "is no Lua expression, such as \"require(%s)\": ")]
    [InlineData("code", "import_statement", "load(%s))(", "is no Lua expression, such as \"require(%s)\": ")]
    [InlineData("code", "import_statement", "require(\"%s\")", "is no Lua expression, such as \"require(%s)\": ")]
    [InlineData("", "runtime_export", "Package.Export(%name, %value", "is no Lua statement, such as \"Package.Export(%name, %value)\": ')' expected")]
    [InlineData("", "runtime_export", "return %value", "is no Lua statement, such as \"Package.Export(%name, %value)\": ")]
    [InlineData("", "runtime_export", "%value", "is no Lua statement, such as \"Package.Export(%name, %value)\": ")]
    public void LuaThatDoesNotLoadIsAnError(string section, string key, string lua, string error)
    {
        Assert.StartsWith($"(2,1): {key} {error}", Failure($"{(section.Length > 0 ? $"[{section}]" : "name = \"a\"")}\n{key} = '{lua}'\n").Message);
    }

    [Theory]
    [InlineData("[code]\nimport_statement = '_G[\"Package\"].Require(%s)'")]
    [InlineData("[code]\nimport_statement = 'MODULES[%s]'")]
    [InlineData("[code]\nimport_statement = 'load_module(%s) or nil'")]
    [InlineData("[code]\nimport_statement = 'require %s'")]
    [InlineData("[code]\nimport_statement = 'require((%s):gsub(\"/\", \".\"), nil)'")]
    [InlineData("[code]\nimport_statement = '(function(path) return require(path) end)(%s)'")]
    [InlineData("[code]\nimport_statement = 'Package.Require(%s)'\nimport_extension = '.lua'")]
    [InlineData("runtime_export = '_G[%name] = %value -- for all'")]
    [InlineData("runtime_export = 'if Package then Package.Export(%name, %value) end;'")]
    [InlineData("runtime_global = '_G.MyLibrary'")]
    public void LuaThatLoadsIsFine(string manifest)
    {
        Assert.Empty(WarningsOf(manifest + "\n"));
    }

    [Theory]
    [InlineData("_G")]
    [InlineData("_ENV")]
    [InlineData("_ENV.Library")]
    public void TheTableOfAllGlobalsIsNoGlobalOfAPackage(string name)
    {
        Assert.StartsWith($"(1,1): '{name}' is the table of all globals", Failure($"runtime_global = \"{name}\"\n").Message);
    }

    [Theory]
    [InlineData("runtime_global = \"string\"", "(1,1): the package replaces the library 'string' of Lua, which other code needs")]
    [InlineData("[code]\nimport_statement = \"Package.Require(%s)\"\nimport_extension = \"lua\"", "(3,1): import_extension is added as it is, so the module 'main' is loaded as 'mainlua'. Did you mean '.lua'?")]
    [InlineData("[code]\nimport_extension = \".lua\"", "(2,1): with import_extension the module 'main' is loaded as 'main.lua', which the 'require' of Lua does not find. It is for hosts with an import_statement of their own")]
    public void AValueThatHardlyWorksIsAWarning(string manifest, string warning)
    {
        Assert.Equal("nebra.toml" + warning, Assert.Single(WarningsOf(manifest + "\n")));
    }

    [Fact]
    public void TheExtensionIsJudgedWithTheStatementOfAnotherFile()
    {
        Write("host.toml", "[code]\nimport_statement = \"Package.Require(%s)\"\n");

        Assert.Empty(WarningsOf("extends = [\"host.toml\"]\n[code]\nimport_extension = \".lua\"\n"));
    }

    [Theory]
    [InlineData("target = \"9\"")]
    [InlineData("[install]\nlinker = \"magic\"")]
    [InlineData("[code]\nsemicolons = \"sometimes\"")]
    [InlineData("[code]\nsemicolons = \"\"")]
    [InlineData("[code]\nsemicolons = 5")]
    [InlineData("[rules]\nexhaustive_match = \"maybe\"")]
    [InlineData("[rules]\nexhaustive_match = true")]
    [InlineData("[reflection]\nmode = \"some\"")]
    [InlineData("[reflection]\nmode = [\"all\"]")]
    public void AWrongValueIsReportedAtItsPlace(string setting)
    {
        var lines = setting.Split('\n');

        var message = Failure($"name = \"a\"\n{setting}\nversion = \"1\"\n").Message;

        Assert.StartsWith($"({lines.Length + 1},{lines[^1].IndexOf('=') + 3}): ", message);
    }

    [Theory]
    [InlineData("target = \"9\"\n")]
    [InlineData("target = \n")]
    [InlineData("minify = \"yes\"\n")]
    public void AFileThatCannotBeReadIsAnErrorAlsoWhenItIsExtended(string manifest)
    {
        Assert.EndsWith("nebra.toml", Failure(manifest).File);

        Write("base.toml", manifest);
        Assert.EndsWith("base.toml", Failure("extends = [\"base.toml\"]\n").File);
    }

    [Fact]
    public void AMissingFileToExtendIsAnError()
    {
        Assert.Equal("(2,1): the file 'nope.toml' to extend does not exist", Failure("name = \"a\"\nextends = [\"nope.toml\"]\n").Message);
    }

    [Fact]
    public void ACircleIsReportedWithItsFiles()
    {
        Write("shared/a.toml", "extends = [\"b.toml\"]\n");
        Write("shared/b.toml", "extends = [\"a.toml\"]\n");

        var message = Failure("extends = [\"shared/a.toml\"]\n").Message;

        Assert.Contains(string.Join(" -> ", Path.Combine("shared", "a.toml"), Path.Combine("shared", "b.toml"), Path.Combine("shared", "a.toml")), message);
    }

    [Fact]
    public void AFileExtendedTwiceIsMergedOnce()
    {
        Write("common.toml", "globals = [\"types\"]\n[scripts]\npre_build = [\"echo common\"]\n");
        Write("a.toml", "extends = [\"common.toml\"]\n");
        Write("b.toml", "extends = [\"common.toml\"]\n");

        var config = Load("extends = [\"a.toml\", \"b.toml\"]\n");

        Assert.Equal(["types"], config.Globals);
        Assert.Equal(["echo common"], config.Scripts.PreBuild);
    }

    [Fact]
    public void EverySettingOfTheProjectWinsAlsoWhenItIsTheDefault()
    {
        Write("base.toml", """
            version = "9.9.9"
            target = "5.1"
            source = "code"
            output = "build"
            minify = true
            generate_declarations = false
            [code]
            index_base = 1
            alt_boolean_operators = false
            [stdlib]
            enabled = false
            [reflection]
            mode = "none"
            """);
        var config = Load("""
            extends = ["base.toml"]
            target = "5.4"
            source = "src"
            output = "out"
            minify = false
            generate_declarations = true
            [code]
            index_base = 0
            alt_boolean_operators = true
            [stdlib]
            enabled = true
            [reflection]
            mode = "all"
            """);

        Assert.Equal((LuaVersion.Lua54, "src", "out", false, true), (config.Target, config.Source, config.Output, config.Minify, config.GenerateDeclarations));
        Assert.Equal((0, true, true, ReflectionMode.All), (config.Code.IndexBase, config.Code.AltBooleanOperators, config.Stdlib.Enabled, config.Reflection.Mode));
        Assert.Equal("9.9.9", config.Version);
    }

    [Fact]
    public void WhatTheProjectLeavesOpenComesFromTheFirstFileThatHasIt()
    {
        Write("a.toml", "target = \"5.1\"\n[code]\nalt_boolean_operators = false\n");
        Write("b.toml", "target = \"5.2\"\nminify = true\n[code]\nindex_base = 1\n");

        var config = Load("extends = [\"a.toml\", \"b.toml\"]\nname = \"a\"\n");

        Assert.Equal((LuaVersion.Lua51, true, 1, false), (config.Target, config.Minify, config.Code.IndexBase, config.Code.AltBooleanOperators));
        Assert.Equal(["a.toml", "b.toml"], config.Extends);
    }

    [Fact]
    public void ListsAreJoinedAndTablesFilledEntryByEntry()
    {
        Write("base.toml", """
            globals = ["shared", "types"]
            [scripts]
            pre_build = ["echo base"]
            [code]
            auto_imports = ["Shared/Index"]
            [test]
            dirs = ["checks"]
            [sides]
            "src/a/**" = ["client", "shared"]
            "src/b/**" = ["server"]
            [dependencies]
            a = { git = "github:own/a", tag = "v1" }
            b = "github:own/b"
            """);
        var config = Load("""
            extends = ["base.toml"]
            globals = ["types", "own"]
            [scripts]
            pre_build = ["echo base", "echo own"]
            [code]
            auto_imports = ["Own"]
            [sides]
            "src/a/**" = ["client"]
            [dependencies]
            a = { git = "github:own/other" }
            """);

        Assert.Equal(["shared", "types", "own"], config.Globals);
        Assert.Equal(["echo base", "echo base", "echo own"], config.Scripts.PreBuild);
        Assert.Equal(["Shared/Index", "Own"], config.Code.AutoImports);
        Assert.Equal(["checks"], config.Test.Dirs);
        Assert.Equal(["client"], config.Sides["src/a/**"]);
        Assert.Equal(["server"], config.Sides["src/b/**"]);
        Assert.Equal("github:own/other", PackageManager.PackageSpec.FromValue(config.Dependencies["a"]).Raw);
        Assert.Equal("github:own/b", config.Dependencies["b"]);
    }

    [Fact]
    public void ThePresetOfTheProjectReplacesTheOneItExtends()
    {
        Write("base.toml", "preset = \"strict\"\n");

        Assert.True(Load("extends = [\"base.toml\"]\n").Rules.StrictNil);
        Assert.False(Load("extends = [\"base.toml\"]\npreset = \"relaxed\"\n").Rules.StrictNil);
    }

    [Fact]
    public void AnExtendedFileCanBringItsOwnFiles()
    {
        Write("shared/base.toml", """
            globals = ["types", "local"]
            annotations = ["annotations"]
            [code]
            libs = ["lib"]
            [assets]
            "icon.png" = "icon.png"
            [dependencies]
            helper = "file:../helper"
            """);
        Write("shared/types/engine.d.neb", "declare engineVersion: number\n");
        Write("shared/annotations/tag.neb", "");
        Write("shared/lib/x.neb", "");
        Write("shared/icon.png", "");
        Write("shared/local/x.d.neb", "");
        Write("local/x.d.neb", "");
        Directory.CreateDirectory(Path.Combine(_root, "helper"));

        var config = Load("extends = [\"shared/base.toml\"]\n");

        Assert.Equal(["shared/types", "local"], config.Globals);
        Assert.Equal(["shared/annotations"], config.Annotations);
        Assert.Equal(["shared/lib"], config.Code.Libs);
        Assert.Equal("shared/icon.png", Assert.Single(config.Assets).Key);
        Assert.Equal("file:helper", config.Dependencies["helper"]);
    }

    [Fact]
    public void ThePackageOfSomeoneElseIsReadWithoutComplaints()
    {
        Write("nebra.toml", "extends = [\"../shared/base.toml\"]\nname = \"lib\"\nunknown = 1\n[code]\nimport_path = \"later\"\n");

        Assert.Equal("lib", ConfigLoader.LoadPackage(Path.Combine(_root, "nebra.toml")).Name);
    }

    [Fact]
    public void ACloneHasEverySettingAndItsOwnLists()
    {
        var config = Load("version = \"1.2.3\"\nglobals = [\"types\"]\n[assets]\n\"a.png\" = \"b.png\"\n");
        config.ReplMode = true;

        var clone = config.Clone();
        clone.Globals.Add("more");
        clone.Assets.Clear();

        Assert.Equal(("1.2.3", true, config.ProjectRoot), (clone.Version, clone.ReplMode, clone.ProjectRoot));
        Assert.Equal(["types"], config.Globals);
        Assert.Single(config.Assets);
    }
}
