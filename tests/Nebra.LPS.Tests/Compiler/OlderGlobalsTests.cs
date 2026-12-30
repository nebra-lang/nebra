using Nebra.Configuration;
using Nebra.Configuration.Converter;
using Nebra.LPS.Tests.Programs;
using Nebra.LPS.Tests.Tooling;
using Nebra.Runtime;
using Nebra.Runtime.Bindings;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The globals of older versions of Lua, which the embedded one has for a program compiled for them.</summary>
public sealed class OlderGlobalsTests : IDisposable
{
    private const string Show = """
        local function show(...)
            local values = { ... }
            for index = 1, select("#", ...) do
                local value = values[index]
                values[index] = type(value) == "number" and string.format("%.12g", value) or tostring(value)
            end
            print(table.concat(values, " ", 1, select("#", ...)))
        end
        local function fails(call, ...)
            local succeeded, message = pcall(call, ...)
            print(succeeded, (tostring(message):gsub("^.-:%d+: ", ""):gsub("no value", "nil"):gsub("to '[^']*'", "to it")))
        end

        """;

    private const string Mathematics = """
        show(math.pow(2, 10), math.pow("3", 2), math.atan2(1, -1), math.atan2(-1, 0), math.sinh(1), math.cosh(1), math.tanh(0.5))
        show(math.sinh(1e-10), math.tanh(800), math.tanh(-800))
        show(math.ldexp(0.5, 11), math.ldexp(0.5, 1024), math.ldexp(3, -1), math.ldexp(1, 5000))
        for _, value in ipairs({ 0, 1, 8, 0.1, -10.5, 1e300, 5e-324, 1 / 0, -1 / 0 }) do show(math.frexp(value)) end
        fails(math.pow, 2)
        fails(math.sinh, {})
        fails(math.frexp, true)
        """;

    private const string Lists = """
        show(unpack({ 1, 2, 3 }))
        show(unpack({ 1, 2, 3 }, 2))
        show(unpack({ 1, nil, 3 }, 1, 3))
        show(select("#", unpack({}, 1, 3)))
        show(loadstring("return ...", "name")(5))
        show(select("#", loadstring("return +")), (loadstring("return +")))
        show(table.getn({ 1, 2 }), table.maxn({ 1, 2, [10] = 1, [12.5] = 1, x = 1 }), table.maxn({}))
        show(table.foreach({ 5, 6 }, function(key, value) show(key, value) if key == 2 then return "end" end end))
        show(table.foreachi({ 5, 6, 7, x = 1 }, function(key, value) show(key, value) if value == 6 then return key end end))
        show(select("#", table.foreach({}, print)))
        show(math.log10(1000), math.log10(2), type(gcinfo()), type(package.loaders), package.loaders[1] ~= nil)
        fails(math.log10)
        """;

    private const string RemovedInJit = """
        show(math.mod(7, 3), math.mod(-7, 3))
        for word in string.gfind("a b", "%a") do show(word) end
        """;

    private const string Bits = """
        assert(require("bit") == bit)
        show(bit.tobit(0xffffffff), bit.tobit(0x80000000), bit.tobit(2.5), bit.tobit(3.5), bit.tobit(-1.4), bit.tobit(2 ^ 40 + 5), bit.tobit("0x10"))
        show(bit.tohex(255), bit.tohex(-1), bit.tohex(0xabcdef, 4), bit.tohex(0xabcdef, -6), "[" .. bit.tohex(5, 0) .. "]")
        show(bit.bnot(0), bit.bnot(0x12345678), bit.band(0x12345678, 0xff), bit.band(-1, -2, 7), bit.band(5))
        show(bit.bor(1, 2, 4), bit.bor(0x80000000, 1), bit.bxor(5, 1), bit.bxor(-1, 1, 1))
        for _, count in ipairs({ 0, 1, 4, 31, 32, 33, -1 }) do
            for _, value in ipairs({ 1, 0x87654321, -256 }) do
                show(count, bit.lshift(value, count), bit.rshift(value, count), bit.arshift(value, count), bit.rol(value, count), bit.ror(value, count))
            end
        end
        show(bit.bswap(0x12345678), bit.bswap(0x78563412), bit.bswap(0xff))
        fails(bit.band, 1, nil)
        fails(bit.band, 1, {})
        fails(bit.lshift, 1, "a")
        """;

    private const string Bits32 = """
        assert(require("bit32") == bit32)
        show(bit32.band(), bit32.bor(), bit32.bxor(), bit32.btest())
        show(bit32.band(0xff, 0x3c), bit32.band(-1), bit32.bor(1, 2, 0x80000000), bit32.bxor(5, 1, -1), bit32.btest(5, 2), bit32.btest(5, 4), bit32.bnot(0), bit32.bnot(5))
        for _, count in ipairs({ 0, 1, 4, 31, 32, 33, 70, -1, -4, -31, -32, -70 }) do
            for _, value in ipairs({ 1, 0x87654321, -256 }) do
                show(count, bit32.lshift(value, count), bit32.rshift(value, count), bit32.arshift(value, count), bit32.lrotate(value, count), bit32.rrotate(value, count))
            end
        end
        show(bit32.extract(0x12345678, 4), bit32.extract(0x12345678, 4, 8), bit32.extract(-1, 0, 32), bit32.extract(0x80000000, 31))
        show(bit32.replace(0, 5, 4, 8), bit32.replace(-1, 0, 4, 8), bit32.replace(1, -1, 0, 32), bit32.replace(0, 3, 31))
        fails(bit32.band, 1, {})
        fails(bit32.extract, 1, 32)
        fails(bit32.extract, 1, -1)
        fails(bit32.extract, 1, 1, 0)
        fails(bit32.replace, 1, 1, 30, 3)
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("nebra-older-globals").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(LuaVersion.Lua51, Mathematics)]
    [InlineData(LuaVersion.Lua52, Mathematics)]
    [InlineData(LuaVersion.LuaJIT, Mathematics)]
    [InlineData(LuaVersion.Lua51, Lists)]
    [InlineData(LuaVersion.LuaJIT, Lists)]
    [InlineData(LuaVersion.Lua51, RemovedInJit)]
    [InlineData(LuaVersion.LuaJIT, Bits)]
    [InlineData(LuaVersion.Lua52, Bits32)]
    public void DoWhatTheyDoInThatVersion(LuaVersion version, string source)
    {
        File.WriteAllText(Path.Combine(_root, "main.lua"), Show + source);
        var printed = Embedded(version, Show + source);

        Assert.DoesNotContain("error:", printed);
        if (LuaInterpreter.Run(version, _root) is { } expected) Assert.Equal(expected, printed);
    }

    [Theory]
    [InlineData(LuaVersion.Lua51, "unpack loadstring gcinfo", "bit bit32 setfenv getfenv module newproxy jit")]
    [InlineData(LuaVersion.LuaJIT, "unpack loadstring gcinfo bit", "bit32 setfenv getfenv module newproxy jit")]
    [InlineData(LuaVersion.Lua52, "bit32", "bit unpack loadstring")]
    [InlineData(LuaVersion.Lua53, "", "bit bit32 unpack loadstring")]
    [InlineData(LuaVersion.Lua54, "", "bit bit32 unpack loadstring")]
    public void AreThereForTheirVersionOnly(LuaVersion version, string present, string absent)
    {
        var printed = Embedded(version, string.Join('\n', $"{present} {absent}".Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(name => $"if {name} ~= nil then print('{name}') end")));

        Assert.Equal(present.Split(' ', StringSplitOptions.RemoveEmptyEntries), printed.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData("5.1", "print(math.floor(math.pow(2, 3)))", "expect(table.getn({ 1 })):toBe(1)", "8")]
    [InlineData("jit", "local mut five = 5\nprint(five & 3, five << 31)", "local mut five = 5\n    expect(five ~ 1):toBe(4)", "1\t-2147483648")]
    public void AreThereWhenACommandRunsTheProgram(string target, string source, string test, string expected)
    {
        using var project = new CommandLineProject(
            ("nebra.toml", $"name = \"older\"\ntarget = \"{target}\"\n"),
            ("src/main.neb", source + "\nprint(unpack({ 1, 2 }))\n"),
            ("src/main.test.neb", $"import {{ test, expect }} from \"nebra:test\"\ntest(\"older\", function()\n    {test}\nend)\n"));

        Assert.Equal(new CommandResult(0, $"{expected}\n1\t2\n", ""), project.Run("run"));
        Assert.Contains("all 1 test(s) passed", project.Run("test").Output);
    }

    [Fact]
    public void AreThereInABinary()
    {
        using var stored = new MemoryStream();
        new NebraBundle("app", "out/main.lua", ["out"], [new BundledFile("out/main.lua", "assert(unpack({ 1 }) == 1 and bit.band(5, 3) == 1)"u8.ToArray(), "", [])], target: "jit").Save(stored);
        stored.Position = 0;

        var errors = new StringWriter();
        Assert.Equal((0, ""), (NebraBundle.Load(stored).Run([], errors), errors.ToString()));
    }

    private static string Embedded(LuaVersion version, string source)
    {
        var printed = new StringWriter { NewLine = "\n" };
        using var runtime = new NebraRuntime();
        runtime.AddGlobalsOf(LuaVersionConverter.NameOf(version));
        runtime.SetGlobal("writeLine", new Action<string>(printed.WriteLine));
        var error = runtime.LoadAndRun("""
            print = function(...)
                local values = table.pack(...)
                for index = 1, values.n do values[index] = tostring(values[index]) end
                writeLine(table.concat(values, "\t"))
            end

            """ + source, "=main.lua");
        return error == null ? printed.ToString() : $"{printed}error: {error}\n";
    }
}
