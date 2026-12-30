using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>A dependency ships the Lua it was built to; its sources only give the compiler types.</summary>
public sealed class PackageWithoutLuaTests
{
    private const string Library = "export function who(): string\n    return \"x\"\nend\n";

    private static string[] WarningsOf(string main, params (string Path, string Content)[] files)
    {
        var build = ProjectBuild.Run(null, [("src/main.neb", main), .. files]);
        return build.Compiler.Diagnostics.Diagnostics.Where(diagnostic => diagnostic.Code == DiagnosticCode.WrnPackageModuleWithoutLua).Select(diagnostic => diagnostic.ToString()).ToArray();
    }

    [Theory]
    [InlineData("lib", "nebra_modules/lib/init.neb", "init.lua")]
    [InlineData("lib/util", "nebra_modules/lib/util.neb", "util.lua")]
    [InlineData("@own/lib", "nebra_modules/@own/lib/init.neb", "init.lua")]
    public void AValueImportedFromAPackageWithoutLuaIsReported(string module, string file, string missing)
    {
        var warning = Assert.Single(WarningsOf($"import {{ who }} from \"{module}\"\nprint(who())\n", (file, Library)));

        Assert.Contains(missing, warning);
    }

    [Fact]
    public void AnImportOfTypesNeedsNoLua()
    {
        Assert.Empty(WarningsOf("import type { Who } from \"lib\"\nlocal who: Who? = nil\nprint(who)\n",
            ("nebra_modules/lib/init.neb", "export interface Who\n    name: string\nend\n")));
    }

    [Fact]
    public void ADeclaredModuleComesFromElsewhere()
    {
        Assert.Empty(WarningsOf("import { who } from \"lib/names\"\nprint(who())\n", ("nebra_modules/lib/names.d.neb", "export declare function who(): string\n")));
    }

    [Theory]
    [InlineData("nebra_modules/lib/init.lua")]
    [InlineData("nebra_modules/lib.lua")]
    public void ABuiltPackageIsFine(string lua)
    {
        Assert.Empty(WarningsOf("import { who } from \"lib\"\nprint(who())\n", ("nebra_modules/lib/init.neb", Library), (lua, "return {}\n")));
    }

    [Fact]
    public void ModulesOfTheProjectAreCompiledWithIt()
    {
        Assert.Empty(WarningsOf("import { who } from \"lib\"\nprint(who())\n", ("src/lib.neb", Library)));
    }
}
