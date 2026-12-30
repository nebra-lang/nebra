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

    [Fact]
    public void DeclaredMembersMayBeNamedLikeKeywords()
    {
        const string declarations = "declare class Request\n    match: string\n    new: boolean\n    static class: number\n    override: string\n    protected guard: string\n    local import: string\n    raw\n    get import2(): string\n    get enum(): string\n    protected function send(match: string, class: number = 1): string\n    function match2(case: number): string\nend\n"
            + "declare enum Token\n    class: number\n    import = 5\n    Other\nend\n"
            + "declare module \"kw\"\n    import: number\n    class: string\n    function match(export: string): string\nend\n"
            + "declare function wait(match: number, class: string)\n";

        Assert.Empty(Errors(declarations, "import * as kw from \"kw\"\n\nlocal function read(request: Request): string\n    local a: string = request.match\n    local b: boolean = request.new\n    local c: number = Request.class\n    local d: string = request.override .. request.enum .. request:match2(1)\n    local e: number = kw.import\n    local f: string = kw.class .. kw.match(\"a\")\n    wait(1, \"b\")\n    print(b, c, e, Token.class, Token.import)\n    return a .. d .. f\nend\n\nprint(read)\n"));
    }

    [Fact]
    public void AMemberOfADeclaredEnumStandsForItsValueWhenAllAreKnown()
    {
        const string source = "import { paint } from \"m\"\npaint(Red)\n";

        var known = Build("declare module \"m\"\n    enum Color\n        Red = 4 + 1\n        Name = \"name\"\n    end\n    function paint(color: Color)\nend\n", source);
        Assert.Empty(known.Errors);
        Assert.Contains("paint(5)", known.Lua("src/main.neb"));

        var unknown = Build("declare enum Color\n    Red\n    Green = 2\nend\ndeclare module \"m\"\n    function paint(color: Color)\nend\n", source);
        Assert.Empty(unknown.Errors);
        Assert.Contains("paint(Color.Red)", unknown.Lua("src/main.neb"));

        Assert.Equal([(DiagnosticCode.ErrEnumValueNotConstant, 2)], Errors("declare enum Color\n    Red = math.random()\nend\n", "print(Color)\n"));
    }

    [Theory]
    [InlineData("1 << 2 | 1", "5")]
    [InlineData("-(2 + 3) * 2 ^ 2", "-20.0")]
    [InlineData("\"a\" .. \"b\"", "\"ab\"")]
    public void ADeclaredEnumValueMayBeCalculatedAndIsFollowedByAnyName(string value, string expected)
    {
        var build = Build($"declare module \"m\"\n    enum Mode\n        first = {value}\n        is = 2\n        as = 3\n        instanceof = 4\n    end\n    function set(mode: Mode)\nend\n",
            "import { Mode, set } from \"m\"\nset(first)\nprint(Mode.is, Mode.as, Mode.instanceof)\n");

        Assert.Empty(build.Errors);
        Assert.Contains($"set({expected})", build.Lua("src/main.neb"));
    }

    [Theory]
    [InlineData("declare extend string\n    function shout(): string\nend\n", 1, "an extension is declared as part of a module")]
    [InlineData("declare function lib.f(x: number): string\n", 1, "a declared function has a single name")]
    [InlineData("declare module \"m\"\n    function a.b(): string\nend\n", 2, "a declared function has a single name")]
    [InlineData("declare module \"m\"\n    function a:b(): string\nend\n", 2, "a declared function has a single name")]
    public void DeclarationsThatBelongToNothingAreExplained(string declarations, int line, string message)
    {
        var error = Assert.Single(Build(declarations, "print(1)\n").Errors);

        Assert.Equal((DiagnosticCode.ErrUnexpectedToken, line, message), (error.Code, error.Span.StartLn, error.Message));
    }

    [Fact]
    public void AnExportedDeclarationIsImportedAndTheOthersStayInside()
    {
        const string module = "declare hidden: number\nexport declare function twice(x: number): number\nexport declare version: string\nexport declare class Point\n    x: number\nend\nexport declare enum Mode\n    Fast = 1\nend\nexport interface Options\n    x: number\nend\n";

        var used = ProjectBuild.Run(null, ("src/lib.d.neb", module),
            ("src/main.neb", "import { twice, version, Point, Mode, Options } from \"lib\"\nlocal options: Options = { x = twice(1) }\nlocal point: Point = new Point()\nlocal name: string = version\nprint(options.x, point.x, name, Mode.Fast)\n"));
        Assert.Empty(used.Errors);

        var hidden = ProjectBuild.Run(null, ("src/lib.d.neb", module), ("src/main.neb", "import { hidden } from \"lib\"\nprint(hidden)\n"));
        Assert.Equal([DiagnosticCode.ErrSymbolNotExported], hidden.Errors.Select(error => error.Code));
    }

    [Fact]
    public void ExportDeclareOutsideOfADeclarationFileIsExplained()
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", "export declare x: number\nprint(x)\n"));

        Assert.Equal("`export declare` belongs in a declaration file", Assert.Single(build.Errors).Message);
    }

    [Fact]
    public void AModuleMayImportFromOthersAndPassNamesOn()
    {
        const string declarations = "declare module \"api\"\n    export { Item as Thing, make } from \"api/items\"\n    export { helper } from \"api/items\"\n    import { Item } from \"api/items\"\n    first: Item\nend\n"
            + "declare module \"api/items\"\n    export { helper } from \"api/base\"\n    import type { Base } from \"api/base\"\n    class Item extends Base\n        count: number\n    end\n    function make(count: number): Item\n    function make(name: string): string\nend\n"
            + "declare module \"api/base\"\n    class Base\n        id: string\n    end\n    function helper(): Base\nend\n";

        Assert.Empty(Errors(declarations, "import { Thing, make, first, helper } from \"api\"\nlocal item: Thing = first\nlocal count: number = make(1).count + item.count\nlocal id: string = item.id .. make(\"a\") .. helper().id\nprint(count, id)\n"));
        Assert.Equal([(DiagnosticCode.ErrTypeMismatch, 2)], Errors(declarations, "import { helper } from \"api\"\nlocal id: number = helper().id\nprint(id)\n"));
        Assert.Equal([(DiagnosticCode.ErrSymbolNotExported, 1)], Errors(declarations, "import { Base } from \"api/items\"\nprint(Base)\n"));
        Assert.Equal([(DiagnosticCode.ErrSymbolNotFound, 2)], Errors("declare module \"a\"\n    import { nothing } from \"b\"\nend\ndeclare module \"b\"\n    x: number\nend\n", "print(1)\n"));
    }

    [Fact]
    public void TheOnlyModuleOfAnImportedFileMayHaveAnotherName()
    {
        var build = ProjectBuild.Run(null, ("vendor/json.d.neb", "declare module \"json\"\n    function decode(text: string): string\nend\n"),
            ("src/main.neb", "import { decode } from \"../vendor/json\"\nlocal text: string = decode(\"a\")\nprint(text)\n"));

        Assert.Empty(build.Errors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AutomaticImportsAreLoadedUnlessTheHostDoesThat(bool isEmitted)
    {
        var build = ProjectBuild.Run(config => { config.Code.AutoImports = ["shared"]; config.Code.AutoImportsEmit = isEmitted; },
            ("src/shared.neb", "export local size = 1\n"), ("src/main.neb", "print(shared.size)\n"));

        Assert.Empty(build.Errors);
        Assert.Equal(isEmitted, build.Lua("src/main.neb").Contains("require(\"shared\")"));
    }

    [Fact]
    public void AutomaticImportsDoNotReachDeclarationFiles()
    {
        var build = ProjectBuild.Run(config => { config.Globals = ["types"]; config.Code.AutoImports = ["shared"]; },
            ("types/a.d.neb", "declare a: number\n"), ("src/shared.neb", "export local size = 1\n"), ("src/main.neb", "print(a, shared.size)\n"));

        Assert.Empty(build.Errors);
        Assert.All(build.Compiler.AllPackages.SelectMany(package => package.Files).Where(file => file.IsDeclarationFile), file => Assert.Empty(file.Hir.Imports));
    }
}
