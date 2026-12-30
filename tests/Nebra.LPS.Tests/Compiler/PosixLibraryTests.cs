using Nebra.LPS.Tests.Harness;
using Nebra.Runtime;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>
/// The functions of <c>io</c> and <c>os</c> that the embedded Lua gets from Nebra on Linux and macOS.
/// The expected values are those of the Lua 5.4 interpreter.
/// </summary>
public sealed class PosixLibraryTests
{
    /// <summary>Runs a chunk that checks itself with <c>assert</c>. <c>same</c> compares two lists of values.</summary>
    private static void Check(string lua)
    {
        if (OperatingSystem.IsWindows()) return;

        using var runtime = new NebraRuntime();
        Assert.Null(runtime.LoadAndRun("""
            local function same(expected, ...)
                local texts = {}
                for index = 1, select("#", ...) do texts[index] = tostring((select(index, ...))) end
                local actual = table.concat(texts, " ")
                assert(actual == expected, "expected " .. expected .. ", got " .. actual)
            end

            """ + lua, "=check"));
    }

    [Theory]
    [InlineData("true", "true exit 0")]
    [InlineData("exit 3", "nil exit 3")]
    [InlineData("exit 255", "nil exit 255")]
    [InlineData("kill -9 $$", "nil signal 9")]
    [InlineData("kill -15 $$", "nil signal 15")]
    [InlineData("/no/such/program 2> /dev/null", "nil exit 127")]
    public void ACommandGivesHowItEnded(string command, string expected)
    {
        Check($"""
            same("{expected}", os.execute("{command}"))
            same("{expected}", io.popen("{command}"):close())
            same("{expected}", io.close(io.popen("{command}")))
            """);
    }

    [Fact]
    public void AShellIsAvailable()
    {
        Check("same(\"true\", os.execute())");
    }

    [Fact]
    public void TheOutputOfAProgramIsReadLikeAFile()
    {
        Check("""
            local file = io.popen("printf 'one\n2 rest\nlast'")
            assert(io.type(file) == "file")
            same("one 2  rest last nil", file:read("l", "n", "l", "a", "l"))
            same("true exit 0", file:close())
            assert(io.type(file) == "closed file" and tostring(file) == "file (closed)")
            local succeeded, message = pcall(file.read, file)
            assert(not succeeded and message:find("attempt to use a closed file", 1, true), message)

            local lines = {}
            for line in io.popen("echo a; echo b", "r"):lines() do lines[#lines + 1] = line end
            same("a b", table.unpack(lines))
            """);
    }

    [Fact]
    public void AProgramReadsWhatIsWrittenToIt()
    {
        Check("""
            local path = os.tmpname()
            local file = io.popen("sort > " .. path .. "; exit 5", "w")
            assert(file:write("b\n", 1, "\n") == file)
            same("nil exit 5", file:close())
            local sorted = io.open(path)
            same("1\nb\n", sorted:read("a"))
            sorted:close()
            assert(os.remove(path))
            """);
    }

    [Fact]
    public void ProgramsRunInCoroutinesAndInAnyNumber()
    {
        Check("""
            for number = 1, 200 do
                local file = coroutine.wrap(function() return io.popen("echo " .. number) end)()
                assert(file:read("n") == number)
                if number % 2 == 0 then file:close() end
            end
            collectgarbage()
            """);
    }

    [Fact]
    public void AProgramInAPipeEndsWithTheOneReadingIt()
    {
        Check("""
            same("y\n", io.popen("yes 2>&1 | head -n 1"):read("a"))
            same("nil exit 141", os.execute("bash -c 'yes 2>&1 | head -n 1 > /dev/null; exit ${PIPESTATUS[0]}' 2> /dev/null"))
            """);
    }

    [Theory]
    [InlineData("io.popen()", "bad argument #1 to 'popen' (string expected, got nil)")]
    [InlineData("io.popen({})", "bad argument #1 to 'popen' (string expected, got table)")]
    [InlineData("io.popen('true', 'rw')", "bad argument #2 to 'popen' (invalid mode)")]
    [InlineData("os.execute({})", "bad argument #1 to 'execute' (string expected, got table)")]
    [InlineData("os.exit('x')", "bad argument #1 to 'exit' (number expected, got string)")]
    [InlineData("os.exit(1.5)", "bad argument #1 to 'exit' (number has no integer representation)")]
    public void AWrongArgumentIsReportedWhereTheCallIs(string call, string expected)
    {
        Check($"""
            local _, message = pcall(function()
                {call} return nil
            end)
            assert(message == [[check:8: {expected}]], message)
            """);
    }

    [Fact]
    public void ANameForATemporaryFileBelongsToAFile()
    {
        Check("""
            local first, second = os.tmpname(), os.tmpname()
            assert(first ~= second and first:find("^/tmp/lua_"))
            assert(io.open(first)):close()
            assert(os.remove(first) and os.remove(second))
            """);
    }

    [Theory]
    [InlineData("io.popen(\"cat; echo ' done'\", \"w\"):write(\"text\")", "text done\n")]
    [InlineData("print(\"before\") os.execute(\"echo during\") print(\"after\")", "before\nduring\nafter\n")]
    [InlineData("io.write(\"before \") io.popen(\"echo during\", \"w\"):close() print(\"after\")", "before during\nafter\n")]
    public void TheOutputOfProgramsComesInOrder(string statement, string expected)
    {
        if (OperatingSystem.IsWindows()) return;

        using var project = new CommandLine(("nebra.toml", "name = \"sample\"\n[rules]\nstrict_nil = false\n"), ("src/main.neb", statement + "\n"));

        var (exitCode, output, error) = project.Run("run");

        Assert.Equal((0, ""), (exitCode, error));
        Assert.EndsWith(expected, output);
    }
}
