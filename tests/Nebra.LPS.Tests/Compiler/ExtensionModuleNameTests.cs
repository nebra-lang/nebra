using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The path a message gives for the module of an extension, which has to work in an import.</summary>
public sealed class ExtensionModuleNameTests
{
    private const string Words = "export extend string\n    function words(): number return 1 end\nend\n";

    [Theory]
    [InlineData("nebra_modules/lib/src/text/trim.neb", "source = \"src\"\n", "lib/text/trim")]
    [InlineData("nebra_modules/lib/text/trim.neb", "source = \".\"\n", "lib/text/trim")]
    [InlineData("nebra_modules/lib/src/text/init.neb", "source = \"src\"\n", "lib/text")]
    [InlineData("nebra_modules/lib/src/init.neb", "source = \"src\"\n", "lib")]
    [InlineData("shared/text/trim.neb", "", "text/trim")]
    [InlineData("src/text/trim.neb", "", "text/trim")]
    public void IsTheOneAnImportTakes(string file, string manifest, string module)
    {
        const string use = "print((\"a b\"):words())\n";

        var error = Assert.Single(Build(use).Errors);
        Assert.Equal((DiagnosticCode.ErrExtensionNotImported, $"the extension 'words' of 'string' is declared in '{module}', which this file does not import"), (error.Code, error.Message));
        Assert.Empty(Build($"import \"{module}\"\n{use}").Errors);

        ProjectBuild Build(string main) => ProjectBuild.Run(config => config.Code.Libs = ["shared"],
            ("nebra_modules/lib/nebra.toml", "name = \"lib\"\nversion = \"1.0.0\"\n" + manifest), (file, Words),
            ("src/other.neb", $"import \"{module}\"\n"), ("src/main.neb", main));
    }
}
