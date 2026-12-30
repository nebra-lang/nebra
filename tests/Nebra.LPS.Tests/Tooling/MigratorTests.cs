using System.Text;

namespace Nebra.LPS.Tests.Tooling;

public sealed class MigratorTests
{
    private static string Rewrite(string text, string extension)
    {
        return Encoding.UTF8.GetString(MigratedText.Rewrite(Encoding.UTF8.GetBytes(text), extension).Content);
    }

    [Theory]
    [InlineData("print(sensor.lux, sensor.luxury)")]
    [InlineData("local FLUX_LIMIT, LUX_LIMIT = 3, 4")]
    [InlineData("lux:test() lux.lock() lux.toml = 1")]
    [InlineData("print(`{sensor.lux} lumen`)")]
    [InlineData("-- the deluxe lux runner is lux running at 5 lux")]
    [InlineData("print('sensor.luxury')")]
    [InlineData("local lux_modules, x__lux = 1, 2")]
    public void NamesOfTheUserStay(string program)
    {
        Assert.Equal(program, Rewrite(program, ".lux"));
    }

    [Theory]
    [InlineData("dofile('src/a.lux') -- see a.lux", "dofile('src/a.neb') -- see a.neb")]
    [InlineData("import { test } from \"lux:test\"", "import { test } from \"nebra:test\"")]
    [InlineData("os.getenv(\"LUX_HOME\")", "os.getenv(\"NEBRA_HOME\")")]
    [InlineData("print(__lux_reflect, __lux)", "print(__nebra_reflect, __nebra)")]
    [InlineData("local s = [==[ types.d.lux ]] ]==] .. sensor.lux", "local s = [==[ types.d.neb ]] ]==] .. sensor.lux")]
    [InlineData("print(`{read(\"a.lux\")} b.lux`)", "print(`{read(\"a.neb\")} b.neb`)")]
    [InlineData("--[[ don't\nlux build ]] x.lux = 'a.lux'", "--[[ don't\nnebra build ]] x.lux = 'a.neb'")]
    public void NamesOfTheToolchainChangeInAProgram(string program, string expected)
    {
        Assert.Equal(expected, Rewrite(program, ".lux"));
    }

    [Theory]
    [InlineData(".js", "// a.lux\nif (/\\.lux$/.test(f)) run(process.env.LUX_HOME, x.lux, `${x.lux}/b.lux`)", "// a.neb\nif (/\\.neb$/.test(f)) run(process.env.NEBRA_HOME, x.lux, `${x.lux}/b.neb`)")]
    [InlineData(".py", "# a.lux\nrun(x.lux, 'lux build', f\"{x.lux} b.lux\", \"\"\"c.lux\n\"\"\")", "# a.neb\nrun(x.lux, 'nebra build', f\"{x.lux} b.neb\", \"\"\"c.neb\n\"\"\")")]
    [InlineData(".sh", "./lux build \"$LUX_HOME\" && lux  test && rm -r lux_modules *.lux lux.lock", "./nebra build \"$NEBRA_HOME\" && nebra  test && rm -r nebra_modules *.neb nebra.lock")]
    [InlineData(".md", "Run `lux build` for \u201Emain.lux\u201C at 5 lux, not my-lux.toml", "Run `nebra build` for \u201Emain.neb\u201C at 5 lux, not my-lux.toml")]
    [InlineData(".gitattributes", "*.lux text", "*.neb text")]
    public void OtherFilesAreRewrittenByTheirOwnRules(string extension, string text, string expected)
    {
        Assert.Equal(expected, Rewrite(text, extension));
    }

    [Fact]
    public void BytesThatAreNotReplacedStay()
    {
        var (content, replacements) = MigratedText.Rewrite([0xEF, 0xBB, 0xBF, .. "'"u8, 0xE4, .. ".lux'\r\n"u8], ".lua");

        Assert.Equal([0xEF, 0xBB, 0xBF, .. "'"u8, 0xE4, .. ".neb'\r\n"u8], content);
        Assert.Equal(1, replacements);
    }

    [Theory]
    [InlineData("output = \"build/lua\" # generated")]
    [InlineData("output = 'build/lua/'")]
    [InlineData("\"output\" = \"./build/lua\"\n[assets]\noutput = \"other\"")]
    public void TheOutputIsLeftAlone(string configuration)
    {
        using var project = new CommandLineProject(("lux.toml", configuration), ("src/main.lux", "print(1)"), ("build/lua/main.lua", "return 'a.lux'"), ("out/tool.lua", "return 'a.lux'"));

        Assert.Equal(0, project.Run("migrate").ExitCode);

        Assert.Equal("return 'a.lux'", project.Read("build/lua/main.lua"));
        Assert.Equal("return 'a.neb'", project.Read("out/tool.lua"));
        Assert.True(project.Exists("nebra.toml") && project.Exists("src/main.neb") && !project.Exists("src/main.lux"));
        Assert.True(project.Exists(".nebra-migrate-backup/src/main.lux"));
    }

    [Fact]
    public void SourcesNextToTheirOutputAreMigrated()
    {
        using var project = new CommandLineProject(("lux.toml", "source = \"src\"\noutput = \"src\""), ("src/main.lux", "print(1)"));

        Assert.Equal(0, project.Run("migrate").ExitCode);

        Assert.True(project.Exists("src/main.neb"));
    }

    [Fact]
    public void LinksAreNotFollowed()
    {
        using var project = new CommandLineProject(("lux.toml", ""), ("src/main.lux", "print('a.lux')"));
        Directory.CreateSymbolicLink(project.PathOf("src/parent"), project.Root);
        File.CreateSymbolicLink(project.PathOf("other.lux"), project.PathOf("src/main.lux"));

        var result = project.Run("migrate");

        Assert.Equal((0, ""), (result.ExitCode, result.Errors));
        Assert.Contains("2 rename(s), 1 file(s) edited, 1 replacement(s).", result.Output);
        Assert.Contains("other.lux", result.Output);
        Assert.Equal("print('a.neb')", project.Read("src/main.neb"));
    }

    [Theory]
    [InlineData("nebra.lock", "Refusing to overwrite existing nebra.lock with lux.lock.\nNothing written.\n")]
    [InlineData("src/main.neb", "Refusing to overwrite existing src/main.neb with src/main.lux.\nNothing written.\n")]
    [InlineData(".nebra-migrate-backup/lux.toml", ".nebra-migrate-backup/ already exists. Remove it or pass --no-backup.\nNothing written.\n")]
    public void AnObstacleIsFoundBeforeTheFirstChange(string existing, string errors)
    {
        using var project = new CommandLineProject(("lux.toml", ""), ("lux.lock", ""), ("src/main.lux", "print('a.lux')"), (existing, "old"));

        var result = project.Run("migrate");

        Assert.Equal((1, errors), (result.ExitCode, result.Errors.Replace('\\', '/')));
        Assert.Equal("print('a.lux')", project.Read("src/main.lux"));
        Assert.Equal("old", project.Read(existing));
        Assert.True(project.Exists("lux.toml") && project.Exists("lux.lock"));
    }

    [Fact]
    public void ADryRunWritesNothing()
    {
        using var project = new CommandLineProject(("lux.toml", ""), ("src/main.lux", "print('a.lux')"));

        var result = project.Run("migrate", "--dry-run");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Nothing written (--dry-run).", result.Output);
        Assert.Equal("print('a.lux')", project.Read("src/main.lux"));
        Assert.False(Directory.Exists(project.PathOf(".nebra-migrate-backup")));
    }

    [Theory]
    [InlineData("--dryrun")]
    [InlineData("--dry-run", ".", "other")]
    public void UnexpectedArgumentsAreRefused(params string[] arguments)
    {
        using var project = new CommandLineProject(("lux.toml", ""));

        var result = project.Run(["migrate", .. arguments]);

        Assert.Equal((1, $"Unexpected argument '{arguments[^1]}'. Run 'nebra migrate --help'.\n"), (result.ExitCode, result.Errors));
        Assert.True(project.Exists("lux.toml"));
    }
}
