using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What declaration files may hold and how the code beside them sees it.</summary>
public sealed class DeclarationFileTests
{
    private static ProjectBuild Build(string declarations, string source)
    {
        return ProjectBuild.Run(config => config.Globals = ["types"], ("types/a.d.neb", declarations), ("src/main.neb", source));
    }

    private static List<(DiagnosticCode Code, int Line)> Errors(string declarations, string source)
    {
        return Build(declarations, source).Errors.Select(error => (error.Code, error.Span.StartLn)).Order().ToList();
    }

    [Fact]
    public void EveryOverloadOfADeclaredFunctionCounts()
    {
        const string declarations = "declare function f(x: number): number\ndeclare function f(x: string): string\n";

        Assert.Empty(Errors(declarations, "local a: string = f(\"a\")\nlocal b: number = f(1)\nprint(a, b)\n"));
        Assert.Equal([(DiagnosticCode.ErrTypeMismatch, 1)], Errors(declarations, "local a: string = f(1)\nprint(a)\n"));
    }

    [Fact]
    public void EveryOverloadOfAModulesFunctionCounts()
    {
        const string declarations = "declare module \"m\"\n    function f(x: number): number\n    function f(x: string): string\nend\n";

        Assert.Empty(Errors(declarations, "import { f } from \"m\"\nlocal a: string = f(\"a\")\nlocal b: number = f(1)\nprint(a, b)\n"));
        Assert.Equal([(DiagnosticCode.ErrTypeMismatch, 2)], Errors(declarations, "import { f } from \"m\"\nlocal a: string = f(1)\nprint(a)\n"));
    }

    [Fact]
    public void ANameTheDeclaredModuleDoesNotHaveIsReported()
    {
        const string declarations = "declare module \"m\"\n    count: number\nend\n";

        Assert.Equal([(DiagnosticCode.ErrSymbolNotFound, 1)], Errors(declarations, "import { count, missing } from \"m\"\nprint(count, missing)\n"));
    }
}
