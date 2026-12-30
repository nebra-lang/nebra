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

    [Fact]
    public void AModuleKnowsItsOwnClassesInterfacesAndEnums()
    {
        const string declarations = "declare module \"m\"\n    shared: Item\n    favorite: Color\n    function pick(color: Color): Item\n    class Item\n        count: number\n    end\n    enum Color\n        Red\n        Green\n    end\nend\n";

        Assert.Empty(Errors(declarations, "import { shared, favorite, pick, Item, Color } from \"m\"\nlocal color: Color = Color.Red\nlocal item: Item = pick(color)\nprint(shared.count, item.count, favorite == color)\n"));
        Assert.Equal([(DiagnosticCode.ErrTypeMismatch, 2)], Errors(declarations, "import { shared } from \"m\"\nlocal count: string = shared.count\nprint(count)\n"));
    }

    [Fact]
    public void AModuleMayHaveTheNameOfAGlobal()
    {
        const string declarations = "declare socket: number\n\ndeclare module \"socket\"\n    function tcp(): string\nend\n\ndeclare module \"math\"\n    function twice(x: number): number\nend\n";

        Assert.Empty(Errors(declarations, "import { tcp } from \"socket\"\nimport { twice } from \"math\"\nlocal port: number = socket\nlocal name: string = tcp()\nprint(port, name, twice(math.pi))\n"));
        Assert.Equal([(DiagnosticCode.ErrUndeclaredSymbol, 1)], Errors("declare module \"only\"\n    x: number\nend\n", "print(only)\n"));
    }

    [Fact]
    public void SeveralBlocksMakeUpOneModule()
    {
        var build = ProjectBuild.Run(config => config.Globals = ["types"],
            ("types/a.d.neb", "declare module \"m\"\n    interface Options\n        name: string\n    end\n    first: Options\nend\n\ndeclare module \"m\"\n    second: Options\nend\n"),
            ("types/b.d.neb", "declare module \"m\"\n    interface Options\n        size: number\n    end\nend\n"),
            ("src/main.neb", "import { first, second, Options } from \"m\"\nlocal options: Options = { name = \"a\", size = 1 }\nprint(options, first.size, second.name)\n"));

        Assert.Empty(build.Errors);
    }

    [Fact]
    public void TypesOfOneNameInDifferentModulesAreSeparate()
    {
        const string declarations = "declare module \"a\"\n    class Item\n        count: number\n    end\n    item: Item\nend\n\ndeclare module \"b\"\n    class Item\n        name: string\n    end\n    item: Item\nend\n";

        Assert.Empty(Errors(declarations, "import { item } from \"a\"\nimport { item as other } from \"b\"\nlocal count: number = item.count\nlocal name: string = other.name\nprint(count, name)\n"));
        Assert.Equal([(DiagnosticCode.ErrTypeMismatch, 3)], Errors(declarations, "import { Item } from \"a\"\nimport { item } from \"b\"\nlocal wrong: Item = item\nprint(wrong)\n"));
    }

    [Fact]
    public void SyntaxErrorsInADeclarationFileAreReported()
    {
        const string broken = "declare a: number\ndeclare function f(x: number: number\ndeclare b: number\n";

        Assert.Contains((DiagnosticCode.ErrUnexpectedToken, 2), Errors(broken, "print(1)\n"));

        var imported = ProjectBuild.Run(null, ("lib/api.d.neb", broken), ("src/main.neb", "import { a, missing } from \"../lib/api\"\nprint(a, missing)\n"));
        Assert.Equal([DiagnosticCode.ErrUnexpectedToken], imported.Errors.Select(error => error.Code).Distinct());
    }

    [Theory]
    [InlineData("local a = 1\nexport { a }\n", 2)]
    [InlineData("local y = 1\nprint(y, y[0] + [5], 1)\n", 2)]
    [InlineData("import { a from 1\n", 1)]
    public void ABrokenModuleReportsItsSyntaxErrorOnceAndNothingAboutItsNames(string module, int line)
    {
        foreach (var importer in new[] { "import { f } from \"lib\"\nprint(f)\n", "import \"lib\"\n" })
        {
            var build = ProjectBuild.Run(null, ("src/lib.neb", module), ("src/main.neb", importer));

            Assert.NotEmpty(build.Errors);
            Assert.All(build.Errors, error => Assert.Equal((DiagnosticCode.ErrUnexpectedToken, line), (error.Code, error.Span.StartLn)));
            Assert.Equal(build.Errors.Count, build.Errors.DistinctBy(error => error.Span).Count());
        }
    }

    [Fact]
    public void AnExportListWithoutAModuleSaysWhereExportBelongs()
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", "local a = 1\nexport { a }\nprint(a)\n"));

        Assert.Contains("write `export` before its declaration", Assert.Single(build.Errors).Help);
    }

    [Fact]
    public void ATypeAliasIsExplained()
    {
        var build = Build("declare module \"m\"\n    type Id = string\n    id: string\nend\n", "import { id } from \"m\"\nlocal text: string = id\nprint(text)\n");

        var error = Assert.Single(build.Errors);
        Assert.Equal((DiagnosticCode.ErrUnexpectedToken, 2, "Nebra has no type aliases"), (error.Code, error.Span.StartLn, error.Message));
    }

    [Theory]
    [InlineData("local b = 5\n", "write `declare` with")]
    [InlineData("function g(): number\n    return 1\nend\n", "write `declare function`")]
    [InlineData("local function g(): number\n    return 1\nend\n", "write `declare function`")]
    [InlineData("class K\n    n: number = 1\nend\n", "write `declare class`")]
    [InlineData("enum E\n    A\nend\n", "write `declare enum`")]
    [InlineData("export function g(): number\n    return 1\nend\n", "write `declare function`")]
    [InlineData("extend string\n    function shout(): string\n        return self\n    end\nend\n", "in the `declare module`")]
    [InlineData("print(1)\n", "move it to a `.neb` file")]
    [InlineData("return 5\n", "move it to a `.neb` file")]
    [InlineData("interface I\n    function g(): number\n        return 1\n    end\nend\n", "leave the body out")]
    public void CodeInADeclarationFileIsReported(string code, string help)
    {
        var error = Assert.Single(Build(code, "print(1)\n").Errors);

        Assert.Equal(DiagnosticCode.ErrUnexpectedToken, error.Code);
        Assert.Contains(help, error.Help);
        Assert.Contains("declaration file", error.Message);
    }
}
