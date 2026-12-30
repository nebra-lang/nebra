using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Settings that only turn out to do nothing once the project is compiled.</summary>
public sealed class ConfigEffectTests
{
    private static List<string> Warnings(Action<Config> configure, params (string Name, string Source)[] files)
    {
        return ProjectBuild.Run(configure, [("src/main.neb", "print(1)\n"), .. files]).Compiler.Diagnostics.Diagnostics
            .Where(diagnostic => diagnostic.Code is DiagnosticCode.WrnGlobalsWithoutEffect or DiagnosticCode.WrnUnknownStdlibName)
            .Select(diagnostic => DiagnosticRenderer.Render(diagnostic))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public void RequiredSemicolonsEndEveryStatement()
    {
        const string source = "local count = 0\nwhile count < 1 do count = count + 1 end\ndo print(count) end\nfor _, value in ipairs({ 1 }) do print(value) end\n"
            + "repeat count = count + 1 until count > 5\nif count == 1 then print(1) else print(2) end\nlocal function f() end\nf()\n";
        var lua = ProjectBuild.Run(config => config.Code.Semicolons = Policy.Required, ("src/main.neb", source)).Lua("src/main.neb");

        var open = lua.Split('\n').Where(line => line.Length > 0 && !line.EndsWith(';')).Select(line => line.Trim());
        Assert.All(open, line => Assert.Matches("(do|then|else|repeat|\\))$", line));
        Assert.DoesNotContain("end\n", lua);
    }

    [Fact]
    public void GlobalsThatDeclareNothingAreReported()
    {
        var warnings = Warnings(config => config.Globals = ["types", "single.d.neb", "nope", "engine.neb"],
            ("types/engine.d.neb", "declare engine: string\n"), ("single.d.neb", "declare single: string\n"), ("engine.neb", "print(1)\n"));

        Assert.Collection(warnings,
            source => Assert.Contains("'engine.neb' in 'globals' of nebra.toml is no '.d.neb' file", source),
            missing => Assert.Contains("'nope' in 'globals' of nebra.toml does not exist", missing));
        Assert.DoesNotContain(warnings, warning => warning.Contains("-->"));
    }

    [Fact]
    public void GlobalsThatCannotBeReadAreReported()
    {
        var readable = ProjectBuild.Run(config => config.Globals = ["types"], ("types/engine.d.neb", "declare engine: string\n"), ("src/main.neb", "print(1)\n"));
        if (readable.WithUnreadable("types/engine.d.neb") is not { } build) return;

        var warning = Assert.Single(build.Compiler.Diagnostics.Diagnostics);
        Assert.Equal(DiagnosticCode.WrnGlobalsWithoutEffect, warning.Code);
        Assert.Contains("'types/engine.d.neb' in 'globals' of nebra.toml cannot be read", warning.Message);
    }

    [Fact]
    public void OnlyNamesTheStandardLibraryDoesNotHaveAreReported()
    {
        var warnings = Warnings(config => config.Stdlib.Disabled = ["io", "print", "string.dump", "math.pi", "json", "nothere", "string.nothere"]);

        Assert.Collection(warnings,
            global => Assert.Contains("'nothere'", global),
            member => Assert.Contains("'string.nothere'", member));
    }
}
