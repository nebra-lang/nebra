using System.Text;
using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.IR;
using Nebra.Syntax;

namespace Nebra.LPS.Tests.Compiler;

public sealed class SourceEncodingTests
{
    [Fact]
    public void AByteThatIsNotUtf8StaysOneByte()
    {
        Assert.Equal("caf" + LuaString.Byte(0xE9) + " " + LuaString.Byte(0xFF), SourceEncoding.Decode([.. "caf"u8, 0xE9, (byte)' ', 0xFF]));
        Assert.Equal(LuaString.Byte(0xC3).ToString(), SourceEncoding.Decode([0xC3]));
        Assert.Equal("\\233", LuaString.Escape(SourceEncoding.Decode([0xE9])));
    }

    [Fact]
    public void AStringInAFileKeepsItsBytes()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("nebra-bytes").FullName, "main.neb");
        File.WriteAllBytes(path, [.. "print(#\""u8, 0xFF, 0xFE, .. "\", #\""u8, 0xE9, .. "\")\n"u8]);
        var compiler = new NebraCompiler { Config = new Config { ProjectRoot = Path.GetDirectoryName(path)!, Source = "." } };
        compiler.AddSource(path);
        compiler.Compile();

        var lua = compiler.Packages.Values.SelectMany(package => package.Files).First(file => file.Filename == path).GeneratedLua;
        Assert.Equal("print(#\"\\255\\254\", #\"\\233\")\n", lua);
    }

    [Fact]
    public void Utf8IsReadAsText()
    {
        Assert.Equal("grün 😀", SourceEncoding.Decode("grün 😀"u8));
    }

    [Fact]
    public void AByteOrderMarkIsNoPartOfTheText()
    {
        var path = Path.GetTempFileName();
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            File.WriteAllText(path, "print(\"ü\")", encoding);
            Assert.Equal("print(\"ü\")", SourceEncoding.Read(path));
        }
    }
}
