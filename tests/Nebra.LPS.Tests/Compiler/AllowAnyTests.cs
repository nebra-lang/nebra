using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class AllowAnyTests
{
    private static List<DiagnosticCode> Errors(string source, params (string Name, string Source)[] others) =>
        ProjectBuild.Run(config => config.Rules.AllowAny = false, [("src/main.neb", source), ..others])
            .Errors.Select(error => error.Code).ToList();

    private static Config Load(string toml, string? extended = null)
    {
        var root = Directory.CreateTempSubdirectory("nebra-rules").FullName;
        File.WriteAllText(Path.Combine(root, "nebra.toml"), toml);
        if (extended != null) File.WriteAllText(Path.Combine(root, "base.toml"), extended);
        return Config.LoadFromFile(Path.Combine(root, "nebra.toml"))!;
    }

    [Theory]
    [InlineData("local value: any = 1\nprint(value)\n")]
    [InlineData("local values: any[] = {}\nprint(values)\n")]
    [InlineData("function show(value: any): nil\n    print(value)\nend\n\nshow(1)\n")]
    public void AnAnyAnnotationIsRejected(string source)
    {
        Assert.Equal([DiagnosticCode.ErrAnyNotAllowed], Errors(source));
        Assert.Empty(ProjectBuild.Run(null, ("src/main.neb", source)).Errors);
    }

    [Fact]
    public void ALocalInferredAsAnyIsRejected()
    {
        Assert.Equal([DiagnosticCode.ErrInferredAnyNotAllowed], Errors("local value = rawget({}, \"key\")\nprint(value)\n"));
        Assert.Empty(Errors("local value: string? = rawget({}, \"key\")\nprint(value)\n"));
        Assert.Empty(Errors("local count = 1\nlocal _ = rawget({}, \"key\")\nprint(count)\n"));
    }

    [Fact]
    public void AClassFieldWithoutATypeIsRejected()
    {
        Assert.Equal([DiagnosticCode.ErrInferredAnyNotAllowed, DiagnosticCode.ErrInferredAnyNotAllowed], Errors("class Box\n    value\n    static shared\nend\n"));
        Assert.Empty(Errors("class Box\n    value: string?\n    count = 1\n    names: string[] = {}\nend\n"));
        Assert.Empty(ProjectBuild.Run(null, ("src/main.neb", "class Box\n    value\nend\n")).Errors);
    }

    [Fact]
    public void DeclarationFilesMayUseAny()
    {
        Assert.Empty(Errors("import { decode } from \"./json\"\n\nlocal text: string = decode(\"x\")\nprint(text)\n",
            ("src/json.d.neb", "export declare function decode(text: string): any\n")));
    }

    [Fact]
    public void TheStrictPresetTurnsAnyOffUnlessTheProjectAllowsIt()
    {
        Assert.True(Load("name = \"a\"\n").Rules.AllowAny);
        Assert.False(Load("preset = \"strict\"\n").Rules.AllowAny);
        Assert.True(Load("preset = \"strict\"\n\n[rules]\nallow_any = true\n").Rules.AllowAny);
    }

    [Fact]
    public void TheRulesOfAProjectWinOverPresetAndExtendedFile()
    {
        var strict = Load("preset = \"strict\"\n\n[rules]\nstrict_nil = false\n");
        Assert.False(strict.Rules.StrictNil);
        Assert.True(strict.Rules.ImmutableDefault);
        Assert.Equal(ExhaustiveMatchLevel.Explicit, strict.Rules.ExhaustiveMatch);

        var extending = Load("extends = [\"base.toml\"]\n\n[rules]\nstrict_nil = false\n", "[rules]\nstrict_nil = true\nallow_any = false\n");
        Assert.False(extending.Rules.StrictNil);
        Assert.False(extending.Rules.AllowAny);
    }
}
