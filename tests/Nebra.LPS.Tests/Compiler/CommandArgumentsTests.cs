using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Arguments of the package commands that they do not understand.</summary>
public sealed class CommandArgumentsTests : IDisposable
{
    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("install --no-dve", "unknown flag '--no-dve'")]
    [InlineData("install lib", "unexpected argument 'lib'")]
    [InlineData("add github:own/lib --dve", "unknown flag '--dve'")]
    [InlineData("add", "not enough arguments")]
    [InlineData("remove one two", "unexpected argument 'two'")]
    [InlineData("pm update --offline", "unknown flag '--offline'")]
    [InlineData("pm prune --all", "unknown flag '--all'")]
    [InlineData("create --skip-setpu gh:own/template", "unknown flag '--skip-setpu'")]
    [InlineData("publish --scpoe my-org", "unknown flag '--scpoe'")]
    [InlineData("publish --scope", "--scope needs a value")]
    [InlineData("publish --scope --description text", "--scope needs a value")]
    [InlineData("unpublish --description text", "unknown flag '--description'")]
    [InlineData("scope add-owner my-org", "not enough arguments")]
    [InlineData("scope grant my-org someone", "unknown subcommand 'grant'")]
    [InlineData("install --allow-scripts=", "--allow-scripts= needs a value, or leave out the '='")]
    [InlineData("install --allow-scripts=,", "--allow-scripts= needs a value, or leave out the '='")]
    [InlineData("compile file.neb", "unexpected argument 'file.neb'")]
    [InlineData("compile --aut", "unknown flag '--aut'")]
    [InlineData("compile --out", "--out needs a value")]
    [InlineData("compile --name --aot", "--name needs a value")]
    [InlineData("build -- file.neb", "unexpected argument '--'")]
    [InlineData("help build test", "unexpected argument 'test'")]
    public void AreErrors(string arguments, string message)
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");

        var result = _workspace.Fail("app", arguments.Split(' '));

        Assert.Contains($"error: {message}", result.Errors);
        Assert.Contains("Usage: nebra ", result.Errors);
        Assert.False(_workspace.Exists("app/nebra.lock"));
    }

    [Theory]
    [InlineData("build", "''")]
    [InlineData("build --no-clean", "''")]
    [InlineData("run", "''")]
    [InlineData("run", "' '")]
    [InlineData("test", "''")]
    [InlineData("test src/main.neb", "''")]
    [InlineData("docs --out", "''")]
    [InlineData("docs --out", "' '")]
    [InlineData("watch --debounce", "''")]
    [InlineData("compile --out", "''")]
    [InlineData("compile --name", "''")]
    [InlineData("compile --target", "''")]
    [InlineData("migrate", "''")]
    [InlineData("migrate --dry-run", "''")]
    [InlineData("use", "''")]
    [InlineData("create", "''")]
    [InlineData("create ./src", "''")]
    [InlineData("add", "''")]
    [InlineData("remove", "''")]
    [InlineData("install", "''")]
    [InlineData("pm", "''")]
    [InlineData("pm update", "''")]
    [InlineData("pm prune", "''")]
    [InlineData("scope add-owner", "''")]
    [InlineData("publish --scope", "''")]
    [InlineData("unpublish --scope", "''")]
    public void AnEmptyArgumentIsAnError(string arguments, string empty)
    {
        var words = arguments.Split(' ');
        _workspace.Write("app/nebra.toml", "name = \"app\"");
        _workspace.Write("app/src/main.neb", "print(1)");

        var result = _workspace.Fail("app", [.. words, empty.Trim('\'')]);

        var place = words.Length > 1 ? $" after '{words[^1]}'" : "";
        Assert.Equal($"error: 'nebra {words[0]}' got an empty argument{place}. Run 'nebra {words[0]} --help' for what it takes.\n", result.Errors);
        Assert.Equal(["nebra.toml", "src"], Directory.GetFileSystemEntries(_workspace.PathOf("app")).Select(Path.GetFileName).Order());
    }

    [Theory]
    [InlineData("add", "file:")]
    [InlineData("create", "file:")]
    [InlineData("create", "file: ")]
    public void APathOfNothingIsAnError(string command, string specifier)
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");
        Directory.CreateDirectory(_workspace.PathOf("app/src"));

        Assert.Contains($"error: '{specifier}' needs the path of a directory", _workspace.Fail("app/src", command, specifier).Errors);
    }

    [Theory]
    [InlineData("--debounce")]
    [InlineData("--debounce", "soon")]
    [InlineData("--debounce", "-1")]
    public void TheDelayOfTheWatcherIsANumber(params string[] arguments)
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");

        Assert.Contains("error: --debounce needs a number of milliseconds", _workspace.Fail("app", ["watch", .. arguments]).Errors);
    }

    [Fact]
    public void TheFilterOfTestsMayBeASpace()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");
        _workspace.Write("app/tests/a_test.neb", """
            import { test } from "nebra:test"
            test("two words", function() end)
            test("word", function() error("not chosen") end)
            """);

        Assert.Contains("two words", _workspace.Succeed("app", "test", " ").Output);
    }

    [Theory]
    [InlineData("install")]
    [InlineData("add github:own/lib")]
    [InlineData("remove lib")]
    [InlineData("pm update")]
    public void AnInvalidConfigurationIsNotReportedAsMissing(string arguments)
    {
        _workspace.Write("app/nebra.toml", "[install]\nlinker = \"foo\"\n");
        Directory.CreateDirectory(_workspace.PathOf("empty"));

        var invalid = _workspace.Fail("app", arguments.Split(' '));
        Assert.Contains("invalid linker 'foo'", invalid.Errors);
        Assert.DoesNotContain("not found", invalid.Errors);

        Assert.Contains("nebra.toml not found", _workspace.Fail("empty", arguments.Split(' ')).Errors);
    }
}
