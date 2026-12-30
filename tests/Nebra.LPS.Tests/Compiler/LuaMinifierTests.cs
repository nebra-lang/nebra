using Nebra.Compiler.Codegen;
using Nebra.Configuration;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What <c>minify</c> takes out of the generated Lua, and what it has to leave.</summary>
public sealed class LuaMinifierTests
{
    [Theory]
    [InlineData("f( x , { a = 1 , 2 } )", "f(x,{a=1,2})")]
    [InlineData("return a , b + c * 2", "return a,b+c*2")]
    [InlineData("return \"a  b\" -- text", "return\"a  b\"")]
    [InlineData("local a --[[ one\ntwo ]] = 'it''s --' .. [[ long  -- text ]]", "local a='it''s --'..[[ long  -- text ]]")]
    [InlineData("local x <const> = 1", "local x<const> =1")]
    [InlineData("local x <const> , y <close> = 1 , 2", "local x<const>,y<close> =1,2")]
    [InlineData("return not a and # b or - c", "return not a and#b or-c")]
    [InlineData("goto done ; :: done :: f ( )", "goto done;::done::f()")]
    [InlineData("function a . b : c ( ... ) return ... , 1 end", "function a.b:c(...)return...,1 end")]
    [InlineData("return a . b , a : c ( )", "return a.b,a:c()")]
    public void WhiteSpaceAndCommentsAreTakenOut(string lua, string expected) => Assert.Equal(expected + "\n", Minified(lua));

    [Theory]
    [InlineData("return 1 .. x", "return 1 ..x")]
    [InlineData("return 1 .. 2", "return 1 ..2")]
    [InlineData("return x .. 1", "return x..1")]
    [InlineData("return x .. .5", "return x.. .5")]
    [InlineData("return ... .. x", "return... ..x")]
    [InlineData("return 1. .. x", "return 1. ..x")]
    [InlineData("return 1 or 2.5 and 0x1p4", "return 1 or 2.5 and 0x1p4")]
    [InlineData("return 0xe + 1 , 0xe - 1", "return 0xe +1,0xe -1")]
    [InlineData("return 1e+5 + 1e-5 , 1 - 1", "return 1e+5+1e-5,1-1")]
    [InlineData("return a - -1", "return a- -1")]
    [InlineData("return a - - - b", "return a- - -b")]
    [InlineData("return - ( - a )", "return-(-a)")]
    [InlineData("return a [ [[k]] ] [ [==[k]==] ]", "return a[ [[k]]][ [==[k]==]]")]
    [InlineData("return a [ b [ 1 ] ]", "return a[b[1]]")]
    [InlineData("return a ~ ~ b , a ~= b , a // b", "return a~~b,a~=b,a//b")]
    [InlineData("return a < b , a << b , a >= b , a == b", "return a<b,a<<b,a>=b,a==b")]
    [InlineData("return a != b", "return a!=b")]
    [InlineData("local größe = größe or x", "local größe=größe or x")]
    public void WhatLuaReadsByASpaceKeepsIt(string lua, string expected) => Assert.Equal(expected + "\n", Minified(lua));

    [Fact]
    public void EveryStatementKeepsItsLine()
    {
        var (lua, lines) = LuaMinifier.Minify("local a = 1\n\n  -- text\n  a = f(a)\n  ;(a)()\n  if a then\n    a()\n  end\n", [1, 1, 0, 2, 2, 3, 4, 5, 5]);

        Assert.Equal("local a=1\na=f(a)\n;(a)()\nif a then\na()\nend\n", lua);
        Assert.Equal([1, 2, 2, 3, 4, 5, 5], lines);
    }

    [Fact]
    public void AStatementTakesTheLinesOfItsSource()
    {
        const string Lua = "local a = {\n  1,\n  function()\n    return b\n  end,\n}\nlocal c <const>\nf()\n";

        Assert.Equal("local a={1,function()\nreturn b\nend,}\nlocal c<const>\nf()\n", LuaMinifier.Minify(Lua, [1, 1, 1, 1, 1, 1, 1, 1, 1]).Lua);

        var (lua, lines) = LuaMinifier.Minify(Lua, [1, 1, 2, 3, 4, 5, 6, 7, 7]);

        Assert.Equal("local a={1,\nfunction()\nreturn b\nend,\n}\nlocal c<const>\nf()\n", lua);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 7], lines);
    }

    [Fact]
    public void TextOverSeveralLinesIsNotTouched()
    {
        var (lua, lines) = LuaMinifier.Minify("local a = [[\n  one  \n\n  -- two ]] .. 'x\\\n  y'\nlocal b\n", [1, 2, 3, 4, 5, 6, 6]);

        Assert.Equal("local a=[[\n  one  \n\n  -- two ]]..'x\\\n  y'\nlocal b\n", lua);
        Assert.Equal([1, 2, 3, 4, 5, 6, 6], lines);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n\n")]
    [InlineData("-- only text\n")]
    public void NothingStaysNothing(string lua) => Assert.Equal("", Minified(lua));

    [Theory]
    [InlineData(LuaVersion.Lua51)]
    [InlineData(LuaVersion.Lua52)]
    [InlineData(LuaVersion.Lua53)]
    [InlineData(LuaVersion.Lua54)]
    [InlineData(LuaVersion.LuaJIT)]
    public void TheSettingTakesThemOutOfEverythingTheCompilerWrites(LuaVersion target)
    {
        const string Source = """
            local function add(first: number, second: number): number
                try if first > 1 then return first + second * 2 end finally print("a  b") end
                return 0
            end
            class Point
                x: number = 1
                function __tostring(): string return "Point { `x` }" end
            end
            enum Side Left Right end
            print(add(2, 3), { a = 1, 2 }, new Point(), Side.Left, "text" .. 5)
            for index, value in ipairs({ 1, 2, 3 }) do print(index - -1, value) end
            """;

        var plain = Compiled(false);
        var minified = Compiled(true);

        Assert.Equal(Texts(plain), Texts(minified));
        Assert.DoesNotContain(minified.Split('\n')[..^1], line => line.Trim().Length == 0 || char.IsWhiteSpace(line[0]) || line.StartsWith("--"));
        Assert.Contains("{a=1,2}", minified);
        Assert.Contains("\"a  b\"", minified);

        string Compiled(bool minify)
        {
            var build = ProjectBuild.Run(config => (config.Target, config.Minify) = (target, minify), ("src/main.neb", Source));
            Assert.Empty(build.Errors);
            return build.Lua("src/main.neb");
        }
    }

    private static List<string> Texts(string lua) => LuaToken.In(lua).Select(token => lua.Substring(token.Start, token.Length)).ToList();

    private static string Minified(string lua) => LuaMinifier.Minify(lua, new int[lua.Split('\n').Length]).Lua;
}
