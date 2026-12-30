using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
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
