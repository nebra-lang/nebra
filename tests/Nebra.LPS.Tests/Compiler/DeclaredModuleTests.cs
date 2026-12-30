namespace Nebra.LPS.Tests.Compiler;

public sealed class DeclaredModuleTests
{
    private const string Declarations = "declare module \"lib\"\n    function g(): number\nend\n";

    [Theory]
    [InlineData("src/lib.neb")]
    [InlineData("src/lib/init.neb")]
    public void TheProjectsOwnFileWinsOverADeclaredModule(string file)
    {
        var build = ProjectBuild.Run(config => config.Globals = ["types/a.d.neb"], ("types/a.d.neb", Declarations),
            (file, "export function g(): string\n    return \"s\"\nend\n"),
            ("src/main.neb", "import { g } from \"lib\"\nlocal a: string = g()\nprint(a)\n"));

        Assert.Empty(build.Errors);
    }

    [Fact]
    public void ADeclaredModuleIsFoundWhenTheProjectHasNoSuchFile()
    {
        var build = ProjectBuild.Run(config => config.Globals = ["types/a.d.neb"], ("types/a.d.neb", Declarations),
            ("src/other/lib.neb", "export local x = 1\n"),
            ("src/main.neb", "import { g } from \"lib\"\nlocal a: number = g()\nprint(a)\n"));

        Assert.Empty(build.Errors);
    }
}
