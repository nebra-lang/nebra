using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Nebra.Configuration;
using Nebra.Runtime;
using Nebra.Runtime.Bindings;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The libraries <c>nebra run</c> offers to scripts, called from Lua as a script does.</summary>
public sealed class RuntimeLibraryTests
{
    private readonly string _root = Directory.CreateTempSubdirectory("nebra-runtime-library").FullName;

    /// <summary>Prompts get an empty answer instead of waiting for the input of the test host.</summary>
    public RuntimeLibraryTests() => Console.SetIn(new StringReader(""));

    private string PathOf(string name) => Path.Combine(_root, name).Replace('\\', '/');

    /// <summary>Runs a chunk that checks itself with <c>assert</c>, with the directory of the test in <c>root</c>.</summary>
    private void Check(string lua)
    {
        using var runtime = new NebraRuntime();
        Assert.Null(runtime.LoadAndRun($"local root = [[{_root}]]\n{lua}", "=check"));
    }

    [Theory]
    [InlineData("json.decode, '{'")]
    [InlineData("fs.readFile, '/does/not/exist'")]
    [InlineData("http.get, 'not a url'")]
    [InlineData("console.select, 'which', {}")]
    [InlineData("project.runShell, 'true', '/does/not/exist'")]
    [InlineData("json.decode")]
    public void ALibraryFunctionCanFailAnyNumberOfTimes(string call)
    {
        Check($"""
            for _ = 1, 2000 do
                local succeeded, message = pcall({call})
                assert(not succeeded and type(message) == "string", message)
            end
            """);
    }

    [Fact]
    public void AFailureIsCaughtInCoroutinesAndNestedCallbacks()
    {
        Check("""
            local function fail() json.decode("{") end
            for _ = 1, 500 do
                local thread = coroutine.create(function()
                    assert(not pcall(fail))
                    coroutine.yield()
                    fail()
                end)
                assert(coroutine.resume(thread))
                assert(not coroutine.resume(thread))

                assert(not pcall(table.sort, { 3, 1, 2 }, function() fail() end))
                assert(not pcall(string.gsub, "abc", ".", function()
                    assert(not pcall(fail))
                    fail()
                end))
                assert(not pcall(function() return setmetatable({}, { __index = fail }).field end))

                local _, trace = xpcall(fail, function(message)
                    assert(not pcall(fail))
                    return debug.traceback(message)
                end)
                assert(trace:find("stack traceback", 1, true))
            end
            """);
    }

    [Fact]
    public void AFunctionCalledInACoroutineReturnsItsResultThere()
    {
        Check("""
            local text = coroutine.wrap(function() return json.encode({ 1, 2 }), json.encode("x") end)
            local first, second = text()
            assert(first == "[1,2]" and second == '"x"')

            local bar = coroutine.wrap(function() return console.spinner("working") end)()
            bar:stop(true, "done")
            """);
    }

    [Fact]
    public void AnErrorNamesThePositionOfTheCall()
    {
        Check("""
            local succeeded, message = pcall(function()
                local value = json.decode("[1,")
                return value
            end)
            assert(message:find("^check:3: invalid JSON in line 1, column 3:"), message)
            """);
    }

    [Theory]
    [InlineData("fs.readFile", "bad argument #1 to 'readFile' (string expected, got no value)")]
    [InlineData("fs.readFile, {}", "bad argument #1 to 'readFile' (string expected, got table)")]
    [InlineData("http.get, 'http://localhost', 'x'", "bad argument #2 to 'get' (table expected, got string)")]
    [InlineData("console.select, 'which', { a = 1 }", "bad argument #2 to 'select' (list expected, got table)")]
    [InlineData("console.select, 'which', { 'a', { 'b' } }", "option 2 has to be a text, a number or a boolean, but it is a table")]
    [InlineData("console.multiselect, 'which', { 'a', print }", "option 2 has to be a text, a number or a boolean, but it is a function or something else without a text")]
    [InlineData("json.encode, { ['\\xfe'] = 1, ['\\xff'] = 2 }", "bad argument #1 to 'encode' (the table has a key that is not valid UTF-8)")]
    [InlineData("json.pretty, { { a = { ['a\\xff'] = 1 } } }", "bad argument #1 to 'pretty' (the table has a key that is not valid UTF-8)")]
    [InlineData("json.encode, { [1] = 'a', ['1'] = 'b' }", "bad argument #1 to 'encode' (the table has two keys that are written '1', a text and another value)")]
    [InlineData("console.progress, 'x'", "bad argument #1 to 'progress' (number expected, got string)")]
    public void AWrongArgumentIsNamed(string call, string expected)
    {
        Check($"local _, message = pcall({call})\nassert(message == [[{expected}]], message)");
    }

    [Fact]
    public void AMethodNeedsAnObjectOfItsClass()
    {
        Check("""
            local spinner, bar = console.spinner("a"), console.progress(2)
            for _, self in ipairs({ bar, io.stdout, {} }) do
                local succeeded, message = pcall(spinner.stop, self)
                assert(message == "'stop' has to be called with ':' on a Spinner", message)
            end
            """);
    }

    [Fact]
    public void AFileOfIoIsNoObjectOfTheRuntime()
    {
        Check("assert(json.encode({ file = io.stdout }) == '{\"file\":null}')");
    }

    [Fact]
    public void NilStandsForAnOmittedArgument()
    {
        Check("""
            assert(json.encode({ a = 1 }, nil) == '{"a":1}')
            fs.writeFile(root .. "/list/a.txt", "a")
            assert(#fs.listFiles(root .. "/list", nil) == 1)
            assert(console.confirm("sure?", nil) == false)
            assert(console.select("which", { "a", "b" }, nil) == "a")
            local spinner, bar = console.spinner("a"), console.progress(2, nil)
            spinner:stop(nil, "bad")
            bar:increment(nil)
            """);
    }

    [Theory]
    [InlineData("tree", "tree/sub")]
    [InlineData("tree", "tree/sub/new/deep")]
    [InlineData("tree", "tree")]
    [InlineData("tree/", "other/../tree")]
    [InlineData("tree/sub/..", "tree/x")]
    [InlineData("tree", "link/x")]
    [InlineData("link", "tree/x")]
    [InlineData("tree", "holder")]
    public void ADirectoryIsNotCopiedIntoItself(string source, string destination)
    {
        if (OperatingSystem.IsWindows()) return;

        WriteTree();
        Directory.CreateSymbolicLink(PathOf("link"), "tree");
        Directory.CreateDirectory(PathOf("holder"));
        Directory.CreateSymbolicLink(PathOf("holder/sub"), "../tree/sub");
        var before = Listing();

        Check($"""
            local succeeded, message = pcall(fs.copy, root .. "/{source}", root .. "/{destination}")
            assert(not succeeded and message:find("cannot be copied into itself", 1, true), message)
            """);

        Assert.Equal(before, Listing());
    }

    [Theory]
    [InlineData("tree", "tree/sub/x")]
    [InlineData("tree", "tree/../tree/x")]
    [InlineData("tree", "link/x")]
    [InlineData("tree", "tree")]
    public void ADirectoryIsNotMovedIntoItself(string source, string destination)
    {
        if (OperatingSystem.IsWindows()) return;

        WriteTree();
        Directory.CreateSymbolicLink(PathOf("link"), "tree");
        var before = Listing();

        Check($"""
            local succeeded, message = pcall(fs.move, root .. "/{source}", root .. "/{destination}")
            assert(not succeeded and message:find("cannot be moved into itself", 1, true), message)
            """);

        Assert.Equal(before, Listing());
    }

    [Fact]
    public void ADirectoryIsCopiedNextToAndOutOfItself()
    {
        if (OperatingSystem.IsWindows()) return;

        WriteTree();
        Directory.CreateSymbolicLink(PathOf("tree/sub/up"), "..");
        Directory.CreateSymbolicLink(PathOf("tree/again"), "sub");

        Check("""
            fs.copy(root .. "/tree", root .. "/tree2")
            fs.copy(root .. "/tree/sub", root .. "/tree")
            fs.copy(root .. "/tree2", root .. "/tree2/../new/tree")
            """);

        Assert.Equal("a", File.ReadAllText(PathOf("tree2/a.txt")));
        Assert.Equal("b", File.ReadAllText(PathOf("tree2/again/b.txt")));
        Assert.Equal("..", new FileInfo(PathOf("tree2/sub/up")).LinkTarget);
        Assert.Equal("b", File.ReadAllText(PathOf("tree/b.txt")));
        Assert.Equal("b", File.ReadAllText(PathOf("new/tree/sub/b.txt")));
    }

    [Fact]
    public void AFileIsNotReplacedByALinkToItself()
    {
        if (OperatingSystem.IsWindows()) return;

        WriteTree();
        File.CreateSymbolicLink(PathOf("a"), "tree/a.txt");

        Check("""
            local file, link = root .. "/tree/a.txt", root .. "/a"
            for _, paths in ipairs({ { file, link }, { link, file }, { file, file } }) do
                local succeeded, message = pcall(fs.copy, paths[1], paths[2])
                assert(not succeeded and message:find("are the same file", 1, true), message)
            end
            assert(not pcall(fs.move, link, file))
            fs.move(file, file)
            fs.move(link, root .. "/tree/link")
            """);

        Assert.Equal("a", File.ReadAllText(PathOf("tree/a.txt")));
        Assert.Equal("tree/a.txt", new FileInfo(PathOf("tree/link")).LinkTarget);
    }

    private void WriteTree()
    {
        Directory.CreateDirectory(PathOf("tree/sub"));
        Directory.CreateDirectory(PathOf("other"));
        File.WriteAllText(PathOf("tree/a.txt"), "a");
        File.WriteAllText(PathOf("tree/sub/b.txt"), "b");
    }

    private string[] Listing() => Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    [Theory]
    [InlineData("fs.readFile, at('tree')", "'tree' is a directory")]
    [InlineData("fs.readFile, at('tree/a.txt/')", "'tree/a.txt/' ends like the path of a directory, not of a file")]
    [InlineData("fs.readFile, ''", "the path is empty")]
    [InlineData("fs.writeFile, at('tree'), 'x'", "'tree' is a directory")]
    [InlineData("fs.writeFile, at('new/'), 'x'", "'new/' ends like the path of a directory, not of a file")]
    [InlineData("fs.writeFile, at('tree/a.txt/b'), 'x'", "'tree/a.txt' is a file, not a directory")]
    [InlineData("fs.appendFile, at('other/'), 'x'", "'other/' is a directory")]
    [InlineData("fs.mkdir, at('tree/a.txt')", "'tree/a.txt' is a file, not a directory")]
    [InlineData("fs.mkdir, at('tree/a.txt/b/c')", "'tree/a.txt' is a file, not a directory")]
    [InlineData("fs.mkdir, ''", "the path is empty")]
    [InlineData("fs.copy, at('missing'), at('new/deep/x')", "'missing' does not exist")]
    [InlineData("fs.copy, at('tree/a.txt'), at('other')", "'other' is a directory")]
    [InlineData("fs.copy, at('tree/a.txt'), at('new/')", "'new/' ends like the path of a directory, not of a file")]
    [InlineData("fs.copy, at('tree'), ''", "the path is empty")]
    [InlineData("fs.move, at('tree'), at('new/deep')", "the directory 'new' does not exist")]
    [InlineData("fs.move, at('tree/'), at('new/deep/')", "the directory 'new' does not exist")]
    [InlineData("fs.move, at('tree/a.txt'), at('new/deep')", "the directory 'new' does not exist")]
    [InlineData("fs.move, at('missing'), at('new/deep')", "'missing' does not exist")]
    [InlineData("fs.move, at('tree'), at('tree/a.txt/b')", "'tree/a.txt' is a file, not a directory")]
    [InlineData("fs.move, at('tree/a.txt'), at('other/')", "'other/' is a directory")]
    [InlineData("fs.move, at('tree/a.txt/'), at('other/x')", "'tree/a.txt/' ends like the path of a directory, not of a file")]
    [InlineData("fs.move, '', 'x'", "the path is empty")]
    [InlineData("project.writeConfig, at('tree'), {}", "'tree' is a directory")]
    [InlineData("http.download, 'http://127.0.0.1:1/x', at('tree')", "'tree' is a directory")]
    public void AWrongPathIsNamed(string call, string message)
    {
        if (OperatingSystem.IsWindows()) return;

        WriteTree();
        var before = Listing();

        Check($"""
            local function at(path) return root .. "/" .. path end
            local succeeded, message = pcall({call})
            message = tostring(message):gsub(root:gsub("%p", "%%%0") .. "/", "")
            assert(not succeeded and message == "{message}", message)
            """);

        Assert.Equal(before, Listing());
    }

    [Fact]
    public void ThePartsOfAPathDoNotDependOnASlashAtItsEnd()
    {
        Check("""
            local parts = {
                ["a/b"] = { "b", "a", "" }, ["a/b/"] = { "b", "a", "" }, ["a/b//"] = { "b", "a", "" }, ["a/b.txt/"] = { "b.txt", "a", ".txt" },
                ["a"] = { "a", "", "" }, ["a/"] = { "a", "", "" }, ["/a/"] = { "a", "/", "" }, ["/"] = { "", "", "" }, [""] = { "", "", "" },
            }
            for path, expected in pairs(parts) do
                local found = { fs.basename(path), fs.dirname(path):gsub("\\", "/"), fs.extname(path) }
                assert(found[1] == expected[1] and found[2] == expected[2], path .. ": " .. found[1] .. ", " .. found[2])
                assert(fs.extname(path) == expected[3], path .. ": " .. fs.extname(path))
            end
            """);
    }

    [Fact]
    public void ALinkToNothingIsRemoved()
    {
        if (OperatingSystem.IsWindows()) return;

        WriteTree();
        File.CreateSymbolicLink(PathOf("broken"), "missing");
        Directory.CreateSymbolicLink(PathOf("link"), "tree");

        Check("fs.remove(root .. '/broken') fs.remove(root .. '/link') fs.remove(root .. '/missing')");

        Assert.Null(new FileInfo(PathOf("broken")).LinkTarget);
        Assert.False(Directory.Exists(PathOf("link")));
        Assert.True(File.Exists(PathOf("tree/sub/b.txt")));
    }

    [Fact]
    public void AnEmptyTableIsAnEmptyList()
    {
        Check("""
            assert(#console.multiselect("which", { "a", "b" }, {}) == 0)
            project.writeGitignore(root .. "/.gitignore", {})
            assert(fs.exists(root .. "/.gitignore"))
            """);
    }

    [Fact]
    public void ATableContainingItselfIsAnError()
    {
        Check("""
            local parent = { children = {} }
            parent.children[1] = { parent = parent }
            local succeeded, message = pcall(json.encode, parent)
            assert(message == "bad argument #1 to 'encode' (the table contains itself)", message)
            assert(not pcall(http.post, "http://localhost", { json = parent }))
            assert(not pcall(project.writeConfig, root .. "/nebra.toml", parent))

            local shared = { 1 }
            assert(json.encode({ shared, shared }) == "[[1],[1]]")
            """);
    }

    [Fact]
    public void AResultOfAnAnnotationThatContainsItselfIsAnError()
    {
        using var runtime = NebraRuntime.CreateSandboxed();
        Assert.Null(runtime.LoadAndRun("function apply() local node = {} node.self = node return node end", "apply"));

        Assert.Null(runtime.CallGlobalFunction("apply", [], out var error));
        Assert.Equal("the table contains itself", error);
    }

    [Fact]
    public void TextKeepsEveryCharacter()
    {
        Check("""
            assert(json.encode("ä€") == '"ä€"')
            assert(json.decode(json.encode("😀")) == "😀")
            assert(json.decode('"\\u00e4€"') == "ä€")
            assert(json.decode('{"ä":1}')["ä"] == 1)

            local path = root .. "/ü/ä.txt"
            fs.writeFile(path, "ä€")
            fs.appendFile(path, "ß")
            assert(fs.readFile(path) == "ä€ß")
            assert(fs.basename(fs.listFiles(root .. "/ü")[1]) == "ä.txt")
            """);

        Assert.Equal("ä€ß", File.ReadAllText(PathOf("ü/ä.txt")));
    }

    [Fact]
    public void AFileThatIsNoTextIsReadAndWrittenUnchanged()
    {
        Check("""
            local all = {}
            for byte = 0, 255 do all[#all + 1] = string.char(byte) end
            local bytes = table.concat(all)
            fs.writeFile(root .. "/all.bin", bytes)
            assert(fs.readFile(root .. "/all.bin") == bytes)
            local succeeded, message = pcall(json.encode, { bytes })
            assert(message == "a string that is not valid UTF-8 has no JSON form", message)
            """);

        Assert.Equal(Enumerable.Range(0, 256).Select(value => (byte)value), File.ReadAllBytes(PathOf("all.bin")));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    public void AByteOrderMarkIsNotPartOfTheText(string encoding)
    {
        File.WriteAllText(PathOf("marked.json"), "{\"a\":\"ä\"}", System.Text.Encoding.GetEncoding(encoding));

        Check("assert(json.decode(fs.readFile(root .. '/marked.json')).a == 'ä')");
    }

    [Fact]
    public void IntegersKeepTheirPrecision()
    {
        Check("""
            assert(json.encode({ 9007199254740993, math.maxinteger, 1.5 }) == "[9007199254740993,9223372036854775807,1.5]")
            assert(json.decode("9007199254740993") == 9007199254740993)
            """);
    }

    [Fact]
    public void DeepTablesAreEncodedAndDecoded()
    {
        Check("""
            local text = string.rep("[", 1500) .. "1" .. string.rep("]", 1500)
            assert(json.encode(json.decode(text)) == text)

            local succeeded, message = pcall(json.decode, string.rep("[", 1000000) .. string.rep("]", 1000000))
            assert(message:find("maximum configured depth", 1, true), message)
            local deep = {}
            for _ = 1, 1000000 do deep = { deep } end
            succeeded, message = pcall(json.encode, deep)
            assert(message == "bad argument #1 to 'encode' (the value is nested too deeply)", message)
            """);
    }

    [Theory]
    [InlineData("0/0", "NaN has no JSON form")]
    [InlineData("-math.huge", "an infinite number has no JSON form")]
    public void ANumberWithoutJsonFormIsAnError(string value, string expected)
    {
        Check($"local _, message = pcall(json.encode, {{ {value} }})\nassert(message == [[{expected}]], message)");
    }

    [Fact]
    public void KeysThatAreNoStringsBecomeText()
    {
        Check("""
            assert(json.encode({ [true] = 1 }) == '{"true":1}')
            assert(json.encode({ [1.5] = 1 }) == '{"1.5":1}')
            assert(json.encode({ [4294967297] = 1 }) == '{"4294967297":1}')
            assert(json.encode({ print, 1 }) == '[null,1]')
            """);
    }

    [Fact]
    public void AGitignoreIsWrittenIntoADirectory()
    {
        Directory.CreateDirectory(PathOf("sub"));

        Check("""
            project.writeGitignore(root .. "/sub", { "*.tmp" })
            project.writeGitignore(root .. "/new/")
            """);

        Assert.Contains("*.tmp", File.ReadAllLines(PathOf("sub/.gitignore")));
        Assert.True(File.Exists(PathOf("new/.gitignore")));
    }

    [Fact]
    public void AConfigurationIsValidToml()
    {
        Check("""project.writeConfig(root .. "/nebra.toml", { name = "ä \"x\"", ["schlüssel"] = 1.5, code = { index_base = 1 } })""");

        var lines = File.ReadAllLines(PathOf("nebra.toml"));
        Assert.Contains("name = \"ä \\\"x\\\"\"", lines);
        Assert.Contains("\"schlüssel\" = 1.5", lines);
        Assert.Contains("[code]", lines);
    }

    [Theory]
    [InlineData("\"a\\xffb\"", "line 1, column 3: the text is not valid UTF-8 here")]
    [InlineData("{\\n  \"\\xe4\": 1}", "line 2, column 4: the text is not valid UTF-8 here")]
    [InlineData("\"\\xc3", "line 1, column 2: the text is not valid UTF-8 here")]
    [InlineData("[\"a\",\\n\"\\\\ud800\"]", "line 2, column 1: an escape in this text")]
    [InlineData("{\"\\\\udc00\": 1}", "line 1, column 2: an escape in this text")]
    [InlineData("[1,\\n", "line 2, column 1")]
    public void TextThatIsNoJsonIsAnErrorWithItsPlace(string json, string message)
    {
        Check($"""
            local succeeded, message = pcall(json.decode, '{json}')
            assert(not succeeded and message:find([[invalid JSON in {message}]], 1, true), message)
            """);
    }

    /// <summary>Every setting that is a list, as <c>section.key</c> or <c>key</c>.</summary>
    private static IEnumerable<string> ListSettings()
    {
        static string KeyOf(PropertyInfo property) => JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name);

        foreach (var property in typeof(Config).GetProperties().Where(property => property.SetMethod != null))
        {
            if (property.PropertyType == typeof(List<string>)) yield return KeyOf(property);
            if (!property.PropertyType.Name.EndsWith("Section", StringComparison.Ordinal)) continue;

            foreach (var setting in property.PropertyType.GetProperties().Where(setting => setting.PropertyType == typeof(List<string>)))
                yield return $"{KeyOf(property)}.{KeyOf(setting)}";
        }
    }

    [Fact]
    public void EveryListOfAConfigurationMayBeEmpty()
    {
        var settings = ListSettings().Append("sides.src/client").ToList();
        Assert.Contains("globals", settings);
        Assert.Contains("test.dirs", settings);

        foreach (var setting in settings)
        {
            var parts = setting.Split('.', 2);
            var table = parts.Length == 1 ? $"{setting} = {{}}" : $"{parts[0]} = {{ [\"{parts[1]}\"] = {{}} }}";
            Check($"project.writeConfig(root .. \"/nebra.toml\", {{ {table} }})");

            var lines = File.ReadAllLines(PathOf("nebra.toml"));
            Assert.True(lines[^1].EndsWith(" = []", StringComparison.Ordinal), $"{setting}: {string.Join('\n', lines)}");
            Assert.NotNull(Config.LoadFromFile(PathOf("nebra.toml")));
        }
    }

    [Fact]
    public void AConfigurationIsWrittenAsItIsRead()
    {
        Check("""
            project.writeConfig(root .. "/nebra.toml", {
                name = "a\0b\27\"\\\n", target = 5.3, version = 2, minify = true, globals = { "types" }, code = { index_base = 1, libs = {} },
                assets = {}, sides = { ["src/client"] = { "client" }, ["src/x"] = {} }, test = { quiet = true, patterns = { "_t.neb" } },
                dependencies = { lib = { git = "https://example.com/lib", tag = "v1" }, other = "github:own/other" },
            })
            """);

        var config = Config.LoadFromFile(PathOf("nebra.toml"))!;

        Assert.Equal(("a\0b\e\"\\\n", LuaVersion.Lua53, "2", true), (config.Name, config.Target, config.Version, config.Minify));
        Assert.Equal((1, true), (config.Code.IndexBase, config.Test.Quiet));
        Assert.Equal(["types"], config.Globals);
        Assert.Empty(config.Code.Libs);
        Assert.Equal(["_t.neb"], config.Test.Patterns);
        Assert.Equal(["client"], config.Sides["src/client"]);
        Assert.Equal(["lib", "other"], config.Dependencies.Keys);
        Assert.Equal(["name = \"a\\u0000b\\u001B\\\"\\\\\\n\"", "version = \"2\"", "target = \"5.3\"", "globals = [\"types\"]", "minify = true", "", "[assets]"],
            File.ReadAllLines(PathOf("nebra.toml")).Take(7));
    }

    [Fact]
    public void AShellCommandArrivesAsWritten()
    {
        if (OperatingSystem.IsWindows()) return;

        Check("""
            assert(project.runShell([[printf '%s' "q\"r" 'a\b' "$HOME" > out.txt]], root) == 0)
            assert(fs.readFile(root .. "/out.txt") == [[q"ra\b]] .. os.getenv("HOME"))
            assert(project.runShell("exit 3") == 3)
            """);
    }

    [Fact]
    public void ACommitMessageIsNotRunByTheShell()
    {
        const string message = "add $(touch hacked) `touch hacked` \"quoted\"";
        Check($"""
            local file = io.open(root .. "/a.txt", "w") file:close()
            assert(project.gitInit(root))
            project.runShell("git config user.name test && git config user.email test@example.com && git config commit.gpgsign false", root)
            assert(project.gitInit(root, true, [[{message}]]))
            """);

        Assert.False(File.Exists(PathOf("hacked")));
        Assert.Equal(message, File.ReadAllText(PathOf(".git/COMMIT_EDITMSG")).Trim());
    }

    [Fact]
    public void AnErrorObjectWithoutATextIsNamedByItsType()
    {
        using var runtime = new NebraRuntime();

        Assert.Equal("(error object is a table value)", runtime.LoadAndRun("error({ code = 1 })", "main"));
        Assert.Equal("(error object is a E value)", runtime.LoadAndRun("error(setmetatable({ message = 1 }, { __name = 'E' }))", "main"));
        Assert.Equal("(error object is a nil value)", runtime.LoadAndRun("error()", "main"));
        Assert.Equal("(error object is a function value)", runtime.LoadAndRun("error(print)", "main"));
        Assert.Equal("5", runtime.LoadAndRun("error(5)", "main"));
        Assert.Equal("shown", runtime.LoadAndRun("error(setmetatable({}, { __tostring = function() return 'shown' end }))", "main"));
    }

    [Fact]
    public void AnErrorObjectIsShownByItsMessage()
    {
        using var runtime = new NebraRuntime();

        Assert.Equal("E: boom", runtime.LoadAndRun("error(setmetatable({ message = 'boom' }, { __name = 'E' }))", "main"));
        Assert.Equal("boom", runtime.LoadAndRun("error({ message = 'boom' })", "main"));
        Assert.Equal("an error of type table whose text cannot be read", runtime.LoadAndRun("error(setmetatable({}, { __tostring = function() error('x') end }))", "main"));
    }

    [Fact]
    public void ArgumentsReachTheScriptUnchanged()
    {
        string[] arguments = ["a\nb", "ä €", "\"quoted\" \\n", ""];
        using var runtime = new NebraRuntime();
        runtime.SetArguments(arguments);

        Assert.Null(runtime.LoadAndRun("assert(#arg == 4 and arg[1] == 'a\\nb' and arg[2] == 'ä €' and arg[3] == '\"quoted\" \\\\n' and arg[4] == '')", "main"));
    }

    [Fact]
    public void AScriptWithoutArgumentsHasAnEmptyList()
    {
        using var runtime = new NebraRuntime();
        runtime.SetArguments([]);

        Assert.Null(runtime.LoadAndRun("assert(#arg == 0)", "main"));
    }

    [Fact]
    public void ValuesDoNotDependOnTheLanguageOfTheMachine()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Check("""
                assert(json.encode({ 1.5 }) == "[1.5]")
                assert(console.select("which", { 1.5, true }, 1) == "1.5")
                assert(console.select("which", { 1.5, true }, 2) == "true")
                """);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    /// <summary>A program compiled ahead of time holds only what is known to be used, which reflection does not show.</summary>
    [Fact]
    public void TheMembersOfALibraryAreKeptWhenAProgramIsTrimmed()
    {
        var type = typeof(NebraClass).GetMethods().Single(method => method is { Name: nameof(NebraClass.FromReflection), IsGenericMethod: true }).GetGenericArguments()[0];

        var kept = type.GetCustomAttribute<DynamicallyAccessedMembersAttribute>()?.MemberTypes;

        Assert.Equal(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicConstructors, kept);
    }
}
