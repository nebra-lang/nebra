using Nebra.Configuration;
using Nebra.LPS.Tests.Compiler;

namespace Nebra.LPS.Tests.Tooling;

public sealed class StandardLibraryTests
{
    private static List<string> Errors(string source, Action<Config>? configure = null)
    {
        return ProjectBuild.Run(configure, ("src/main.neb", source)).Errors.Select(error => error.Message).ToList();
    }

    [Theory]
    [InlineData("", "_G _VERSION assert collectgarbage dofile error gcinfo getfenv getmetatable ipairs load loadfile loadstring newproxy next pairs pcall print rawequal rawget rawlen rawset require select setfenv setmetatable tonumber tostring type unpack warn xpcall")]
    [InlineData("bit.", "arshift band bnot bor bswap bxor lshift rol ror rshift tobit tohex")]
    [InlineData("bit32.", "arshift band bnot bor btest bxor extract lrotate lshift replace rrotate rshift")]
    [InlineData("coroutine.", "close create isyieldable resume running status wrap yield")]
    [InlineData("debug.", "debug getfenv gethook getinfo getlocal getmetatable getregistry getupvalue getuservalue setcstacklimit setfenv sethook setlocal setmetatable setupvalue setuservalue traceback upvalueid upvaluejoin")]
    [InlineData("ffi.", "C abi alignof arch cast cdef copy errno fill gc istype load metatype new offsetof os sizeof string typeof")]
    [InlineData("io.", "close flush input lines open output popen read stderr stdin stdout tmpfile type write")]
    [InlineData("jit.", "arch attach flush off on opt os status version version_num")]
    [InlineData("math.", "abs acos asin atan atan2 ceil cos cosh deg exp floor fmod frexp huge ldexp log log10 max maxinteger min mininteger mod modf pi pow rad random randomseed sin sinh sqrt tan tanh tointeger type ult")]
    [InlineData("os.", "clock date difftime execute exit getenv remove rename setlocale time tmpname")]
    [InlineData("package.", "config cpath loaded loaders loadlib path preload searchers searchpath seeall")]
    [InlineData("string.", "byte char dump find format gfind gmatch gsub len lower match pack packsize rep reverse sub unpack upper")]
    [InlineData("table.", "concat foreach foreachi getn insert maxn move pack remove sort unpack")]
    [InlineData("utf8.", "char charpattern codepoint codes len offset")]
    public void EveryNameOfTheReferenceManualsIsDeclared(string library, string names)
    {
        Assert.Empty(Errors(string.Join('\n', names.Split(' ').Select(name => $"print({library}{name})"))));
    }

    [Theory]
    [InlineData("debug.sethook()")]
    [InlineData("debug.sethook(print, \"\", 1000)")]
    [InlineData("debug.sethook(coroutine.create(print), print, \"crl\", 5)")]
    [InlineData("debug.setlocal(1, 2, \"value\")")]
    [InlineData("debug.setlocal(coroutine.create(print), 1, 2, \"value\")")]
    [InlineData("error()")]
    [InlineData("collectgarbage(\"incremental\", 100, 200, 10)")]
    [InlineData("collectgarbage(\"generational\", 20, 100)")]
    [InlineData("for word in string.gmatch(\"abc\", \"b\", 2) do print(word) end")]
    [InlineData("warn(\"a\", \"b\")")]
    [InlineData("local count: number? = utf8.len(\"abc\", 1, -1, true)")]
    [InlineData("local first, second = utf8.codepoint(\"ab\", 1, 2)\nprint(first + second)")]
    [InlineData("local first, second = string.byte(\"ab\", 1, 2)\nprint(first + second)")]
    [InlineData("local code: number = string.byte(\"a\") - 48")]
    [InlineData("local codes: number[] = { string.byte(\"ab\", 1, -1) }")]
    [InlineData("local x, y = math.randomseed(1)")]
    [InlineData("ffi.cdef(\"struct { $ x; }\", ffi.typeof(\"int\"))")]
    [InlineData("jit.opt.start(3, \"-loop\")")]
    public void CallsOfTheReferenceManualsAreAccepted(string call)
    {
        Assert.Empty(Errors(call));
    }

    [Theory]
    [InlineData("local removed: boolean = os.remove(\"a\")")]
    [InlineData("local renamed: boolean = os.rename(\"a\", \"b\")")]
    [InlineData("local closed: boolean = io.stdout:close()")]
    public void AFailureIsNil(string source)
    {
        Assert.Equal(["expected 'boolean', but got 'boolean | nil'"], Errors(source, config => config.Rules.StrictNil = true));
    }

    [Theory]
    [InlineData("bit.extract", "BitLib", "extract")]
    [InlineData("bit.lrotate", "BitLib", "lrotate")]
    [InlineData("bit32.tobit", "Bit32Lib", "tobit")]
    [InlineData("bit32.rol", "Bit32Lib", "rol")]
    public void TheBitLibrariesHaveTheirOwnFunctions(string function, string library, string name)
    {
        Assert.Equal([$"'{library}' has no member '{name}'"], Errors($"print({function})"));
    }

    [Theory]
    [InlineData("json", "local json = 5\nprint(json)")]
    [InlineData("http", "local http = 5\nprint(http)")]
    [InlineData("fs.readFile", "print(fs.exists(\"a\"))")]
    [InlineData("string.dump", "print(string.upper(\"a\"))")]
    [InlineData("bit.band", "print(bit32.band(1, 3))")]
    public void OnlyWhatIsDisabledIsGone(string disabled, string source)
    {
        Assert.Empty(Errors(source, config => config.Stdlib.Disabled.Add(disabled)));
    }

    [Theory]
    [InlineData("json", "print(json)", "cannot find 'json' in this scope")]
    [InlineData("fs.readFile", "print(fs.readFile(\"a\"))", "'FsLib' has no member 'readFile'")]
    [InlineData("string.dump", "print(string.dump(print))", "'StringLib' has no member 'dump'")]
    public void WhatIsDisabledCannotBeUsed(string disabled, string source, string error)
    {
        Assert.Equal([error], Errors(source, config => config.Stdlib.Disabled.Add(disabled)));
    }
}
