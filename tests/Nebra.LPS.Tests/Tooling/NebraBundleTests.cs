using System.Runtime.InteropServices;
using System.Text;
using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Runtime;

namespace Nebra.LPS.Tests.Tooling;

public sealed class NebraBundleTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("nebra-bundle").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static BundledFile File(string path, string source, params int[] lines) =>
        new(path, Encoding.UTF8.GetBytes(source), lines.Length > 0 ? "src/" + Path.GetFileNameWithoutExtension(path) + ".neb" : "", lines);

    /// <summary>Runs a program from its stored form and returns its exit code and its error.</summary>
    private static (int ExitCode, string Error) Run(BundledFile[] files, params string[] arguments) => RunPackage("", files, arguments);

    private static (int ExitCode, string Error) RunPackage(string package, BundledFile[] files, params string[] arguments)
    {
        using var stored = new MemoryStream();
        new NebraBundle("app", "out/main.lua", ["out", "nebra_modules"], files, package).Save(stored);
        stored.Position = 0;
        var errors = new StringWriter();
        var exitCode = NebraBundle.Load(stored).Run(arguments, errors);
        return (exitCode, errors.ToString().TrimEnd());
    }

    [Theory]
    [InlineData("lib", "root")]
    [InlineData("mylib", "mylib")]
    [InlineData("sub/lib", "sub/lib")]
    [InlineData("sub.lib", "sub/lib")]
    [InlineData("sub_lib", "sub_lib")]
    [InlineData("./lib", "root")]
    [InlineData("animals", "animals")]
    [InlineData("@s/pkg", "scoped")]
    [InlineData("dep.inner.x", "inner")]
    [InlineData("both", "project")]
    public void AModuleIsFoundUnderEveryNameNebraRunKnows(string name, string expected)
    {
        var result = Run(
        [
            File("out/main.lua", $"assert(require('{name}') == '{expected}', require('{name}'))"),
            File("out/mylib.lua", "return 'mylib'"),
            File("out/lib.lua", "return 'root'"),
            File("out/sub/lib.lua", "return 'sub/lib'"),
            File("out/sub_lib.lua", "return 'sub_lib'"),
            File("out/animals/init.lua", "return 'animals'"),
            File("out/both/init.lua", "return 'project'"),
            File("nebra_modules/both.lua", "return 'package'"),
            File("nebra_modules/@s/pkg/init.lua", "return 'scoped'"),
            File("nebra_modules/dep/inner/x.lua", "return 'inner'"),
        ]);

        Assert.Equal((0, ""), result);
    }

    [Fact]
    public void ALibraryFindsItsOwnModulesBelowItsName()
    {
        var result = RunPackage("@own/lib",
        [
            File("out/main.lua", "assert(require('@own/lib') == 'root')\nassert(require('@own/lib/part/a') == 'a')\nassert(require('dep') == 'dep')"),
            File("out/init.lua", "return 'root'"),
            File("out/part/a.lua", "return 'a'"),
            File("nebra_modules/dep.lua", "return 'dep'"),
        ]);

        Assert.Equal((0, ""), result);
    }

    [Fact]
    public void AModuleIsLoadedOnce()
    {
        Assert.Equal((0, ""), Run([File("out/main.lua", "count = 0 require('a') require('a') assert(count == 1)"), File("out/a.lua", "count = count + 1")]));
    }

    [Fact]
    public void AMissingModuleIsAnError()
    {
        var (exitCode, error) = Run([File("out/main.lua", "require('nothing')")]);

        Assert.Equal(1, exitCode);
        Assert.StartsWith("app: out/main.lua:1: module 'nothing' not found:", error);
    }

    [Fact]
    public void ArgumentsArriveAsTheyWereGiven()
    {
        const string check = "assert(#arg == 2 and arg[0] == 'app' and arg[1] == 'a\\n\"b\\\\' and arg[2] == 'ä')";

        Assert.Equal((0, ""), Run([File("out/main.lua", check)], "a\n\"b\\", "ä"));
        Assert.Equal((0, ""), Run([File("out/main.lua", "assert(#arg == 0)")]));
    }

    [Fact]
    public void AnErrorNamesTheSource()
    {
        var error = Run([File("out/main.lua", "require('lib')", 4), File("out/mylib.lua", "", 1), File("out/lib.lua", "local a = 1\nerror('boom')", 3, 7)]).Error;

        Assert.Equal("app: src/lib.neb:7: boom", error);
    }

    [Fact]
    public void AFileMayBeginWithAShebangAndHoldAnyBytes()
    {
        var latin = new BundledFile("out/latin.lua", [.. "\uFEFF#!/usr/bin/lua\nreturn '"u8, 0xE4, .. "'"u8], "", []);

        Assert.Equal((0, ""), Run([File("out/main.lua", "#!/usr/bin/lua\nassert(require('latin') == '\\xe4')"), latin]));
    }

    [Theory]
    [InlineData("linux", "arch-x64", Architecture.X64, "linux-x64")]
    [InlineData("linux", "linux-arm64", Architecture.Arm64, "linux-arm64")]
    [InlineData("linux", "linux-musl-x64", Architecture.X64, "linux-musl-x64")]
    [InlineData("linux", "alpine.3.22-x64", Architecture.X64, "linux-musl-x64")]
    [InlineData("osx", "osx-arm64", Architecture.Arm64, "osx-arm64")]
    [InlineData("win", "win-x64", Architecture.X64, "win-x64")]
    public void TheTargetIsOneThatDotnetIsPublishedFor(string system, string reported, Architecture architecture, string expected)
    {
        Assert.Equal(expected, BinaryBuilder.PortableTarget(system, reported, architecture));
    }

    [Theory]
    [InlineData(null, "index.lua")]
    [InlineData("server/start", "server/start.lua")]
    [InlineData("server/start.neb", "server/start.lua")]
    [InlineData("server/start.lua", "server/start.lua")]
    [InlineData("other", null)]
    public void TheEntryIsTheOneOfNebraRun(string? configured, string? expected)
    {
        var builder = new BinaryBuilder(_root);
        Write("out/index.lua");
        Write("out/init.lua");
        Write("out/server/start.lua");

        Assert.Equal(expected, builder.FindEntry(new Config { Entry = configured }));
    }

    [Fact]
    public void EveryLuaFileOfTheOutputAndThePackagesIsCollected()
    {
        Write("out/main.lua");
        Write("out/sub/lib.lua");
        Write("out/sub_lib.lua");
        Write("out/readme.txt");
        Write("installed/@s/pkg/init.lua");
        Write("installed/dep/inner/x.lua");

        var files = new BinaryBuilder(_root).CollectFiles(Path.Combine(_root, "installed"), path => path.EndsWith("main.lua") ? ("src/main.neb", [1]) : null);

        Assert.Equal(["nebra_modules/@s/pkg/init.lua", "nebra_modules/dep/inner/x.lua", "out/main.lua", "out/sub/lib.lua", "out/sub_lib.lua"], files.Select(file => file.Path));
        Assert.Equal("src/main.neb", files.Single(file => file.SourceName.Length > 0).SourceName);
    }

    [Theory]
    [InlineData("existing")]
    [InlineData("missing/")]
    public void TheBinaryCannotReplaceADirectory(string path)
    {
        using var project = new CommandLineProject(("src/main.neb", "print(1)\n"), ("existing/file.txt", ""));

        var result = project.Run("compile", "--out", path);

        Assert.Equal((1, $"error: --out needs the path of a file, but '{path}' is a directory.\n"), (result.ExitCode, result.Errors));
    }

    private void Write(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, "return 1");
    }
}
