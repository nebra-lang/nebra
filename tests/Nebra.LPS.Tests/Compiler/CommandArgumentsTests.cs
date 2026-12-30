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
    public void AreErrors(string arguments, string message)
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"");

        var result = _workspace.Fail("app", arguments.Split(' '));

        Assert.Contains($"error: {message}", result.Errors);
        Assert.Contains("Usage: nebra ", result.Errors);
        Assert.False(_workspace.Exists("app/nebra.lock"));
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
