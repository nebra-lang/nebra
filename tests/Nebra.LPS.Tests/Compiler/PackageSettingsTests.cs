using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The sources of an installed package follow the settings of its author, not those of the project.</summary>
public sealed class PackageSettingsTests
{
    private const string Main = "import { value } from \"lib\"\nlocal checked: number = value()\nprint(checked)\n";

    private static ProjectBuild Build(Action<Config> configure, string library, string manifest = "name = \"lib\"\n") => ProjectBuild.Run(configure,
        ("nebra_modules/lib/nebra.toml", manifest),
        ("nebra_modules/lib/init.neb", library),
        ("nebra_modules/lib/init.lua", "return {}\n"),
        ("src/main.neb", Main));

    public static TheoryData<string, string> CodeTheProjectForbidsItself() => new()
    {
        { "alt_boolean_operators", "export function value(): number\n    if 1 != 2 && !false then return 1 end\n    return 2\nend\n" },
        { "string_interpolation", "export function value(): number\n    print(`{1}`)\n    return 2\nend\n" },
        { "strict_nil", "export function value(): number\n    local found: number? = tonumber(\"1\")\n    return found + 1\nend\n" },
        { "immutable_default", "export function value(): number\n    local count = 1\n    count = 2\n    return count\nend\n" },
        { "allow_any", "export function value(input): number\n    local anything: any = input\n    return 2\nend\n" },
        { "target", "export function value(): number\n    return 5 & 4\nend\n" },
    };

    [Theory]
    [MemberData(nameof(CodeTheProjectForbidsItself))]
    public void WhatTheProjectForbidsItselfIsAllowedInAPackage(string setting, string library)
    {
        var build = Build(Forbid(setting), library);

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
    }

    [Theory]
    [MemberData(nameof(CodeTheProjectForbidsItself))]
    public void TheSameCodeInTheProjectIsReported(string setting, string library)
    {
        var build = ProjectBuild.Run(Forbid(setting), ("src/main.neb", library));

        Assert.NotEmpty(build.Errors);
    }

    private static Action<Config> Forbid(string setting) => config =>
    {
        switch (setting)
        {
            case "alt_boolean_operators": config.Code.AltBooleanOperators = false; break;
            case "string_interpolation": config.Code.StringInterpolation = false; break;
            case "strict_nil": config.Rules.StrictNil = true; break;
            case "immutable_default": config.Rules.ImmutableDefault = true; break;
            case "allow_any": config.Rules.AllowAny = false; break;
            case "target": config.Target = LuaVersion.Lua51; break;
        }
    };

    [Fact]
    public void AMistakeInTheBodyOfAFunctionOfAPackageDoesNotBreakTheBuild()
    {
        var build = Build(_ => { }, "export function value(): number\n    local text: string = 5\n    return missing\nend\n");

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
        Assert.NotEmpty(build.Lua("src/main.neb"));
    }

    [Fact]
    public void TheResultOfAFunctionWithoutAnAnnotationIsStillKnown()
    {
        var build = Build(_ => { }, "export function value()\n    return \"text\"\nend\n");

        Assert.Equal([DiagnosticCode.ErrTypeMismatch], build.Errors.Select(error => error.Code));
    }

    [Theory]
    [InlineData("export function value(: number\nend\n")]
    [InlineData("import { other } from \"nowhere\"\n\nexport function value(): number\n    return other\nend\n")]
    public void WhatKeepsAPackageFromGivingItsTypesIsReportedWhereItIs(string library)
    {
        var build = Build(_ => { }, library);

        Assert.Contains(build.Errors, error => error.Span.File!.Replace('\\', '/').EndsWith("nebra_modules/lib/init.neb", StringComparison.Ordinal));
    }

    [Fact]
    public void TheAutomaticImportsOfTheProjectAreNotAddedToAPackage()
    {
        var build = ProjectBuild.Run(config => config.Code.AutoImports = ["Shared"],
            ("nebra_modules/lib/init.neb", "export function value(): number\n    return 1\nend\n"),
            ("nebra_modules/lib/init.lua", "return {}\n"),
            ("src/Shared.neb", "export local size = 1\n"),
            ("src/main.neb", Main + "print(Shared.size)\n"));

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
    }

    [Fact]
    public void ADirectoryImportInAPackageLooksInThePackage()
    {
        var build = ProjectBuild.Run(null,
            ("nebra_modules/lib/nebra.toml", "name = \"lib\"\nsource = \"src\"\n"),
            ("nebra_modules/lib/src/init.neb", "import \"parts/*\"\n\nexport function value(): number\n    return 1\nend\n"),
            ("nebra_modules/lib/src/parts/one.neb", "export local size = missing\n"),
            ("nebra_modules/lib/init.lua", "return {}\n"),
            ("src/parts/two.neb", "export local size = 1\n"),
            ("src/main.neb", Main));

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
    }

    /// <summary>The body is copied into the class, where it has to mean what it did for its author.</summary>
    [Fact]
    public void ADefaultMethodOfAPackageCountsTheWayItsAuthorDoes()
    {
        const string body = "(items: string[]): string\n        return items[1]\n    end\n";
        var build = ProjectBuild.Run(config => config.Code.IndexBase = 0,
            ("nebra_modules/lib/nebra.toml", "name = \"lib\"\n[code]\nindex_base = 1\n"),
            ("nebra_modules/lib/init.neb", $"export interface Lister\n    method first{body}end\n"),
            ("nebra_modules/lib/init.lua", "return {}\n"),
            ("src/main.neb", $"import {{ Lister }} from \"lib\"\n\nclass List implements Lister\n    function second{body}end\nprint(new List():first({{ \"a\", \"b\" }}))\n"));

        Assert.Empty(build.Errors);
        Assert.Contains("function List:first(items)\n\treturn items[1]", build.Lua("src/main.neb"));
        Assert.Contains("function List:second(items)\n\treturn items[2]", build.Lua("src/main.neb"));
    }

    [Fact]
    public async Task TheEditorReadsAPackageTheSameWay()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", "name = \"app\"\ntarget = \"5.1\"\n[rules]\nstrict_nil = true\n[code]\nalt_boolean_operators = false\n"),
            ("nebra_modules/lib/nebra.toml", "name = \"lib\"\n"),
            ("nebra_modules/lib/init.neb", "export function value(): number\n    local found: number? = nil\n    if found != nil && true then return 5 & 4 end\n    return found + 1\nend\n"),
            ("nebra_modules/lib/init.lua", "return {}\n"),
            ("src/main.neb", Main));

        Assert.Empty(await session.OpenAsync("src/main.neb"));
    }
}
