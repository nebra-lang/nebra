using Nebra.Compiler.Passes;
using Nebra.Diagnostics;
using Nebra.Doc;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The declaration file a project writes for the projects that use it.</summary>
public sealed class GeneratedDeclarationTests
{
    private static string Generate(string? name, params (string Name, string Source)[] files)
    {
        var build = ProjectBuild.Run(config =>
        {
            config.Name = name;
            if (files.Any(file => file.Name.StartsWith("types/", StringComparison.Ordinal))) config.Globals = ["types"];
        }, files);

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics.Select(diagnostic => diagnostic.Message));
        return (string)build.Compiler.Cache["GeneratedDeclarations"]!;
    }

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    [Theory]
    [InlineData("tools", "src/init.neb", "tools")]
    [InlineData("tools", "src/util/math.neb", "tools/util/math")]
    [InlineData("tools", "src/util/init.neb", "tools/util")]
    [InlineData("@org/tools", "src/init.neb", "@org/tools")]
    [InlineData("@org/tools", "src/util/math.neb", "@org/tools/util/math")]
    [InlineData(null, "src/util/math.neb", "util/math")]
    public void AModuleHasTheNameOtherProjectsImportItBy(string? package, string file, string module)
    {
        Assert.Equal(Lines($"declare module \"{module}\"", "    value: number", "end"), Generate(package, (file, "export local value = 1\n")));
    }

    [Theory]
    [InlineData("tools", "tools.d.neb")]
    [InlineData("@org/tools", "tools.d.neb")]
    [InlineData(null, "index.d.neb")]
    public void TheFileIsNamedAfterThePackage(string? package, string file)
    {
        Assert.Equal(file, DeclGenPass.FileNameOf(new Configuration.Config { Name = package }));
    }

    [Fact]
    public void ModulesOfTheSameNameInTwoLibrariesStaySeparate()
    {
        var build = ProjectBuild.Run(null,
            ("nebra_modules/first/first.d.neb", Generate("first", ("src/util.neb", "export class Item\n    count: number = 1\nend\nexport function make(): Item\n    return new Item()\nend\n"))),
            ("nebra_modules/second/second.d.neb", Generate("second", ("src/util.neb", "export class Item\n    name: string = \"\"\nend\nexport function make(): Item\n    return new Item()\nend\n"))),
            ("src/main.neb", "import { make } from \"first/util\"\nimport { make as other } from \"second/util\"\nlocal count: number = make().count\nlocal name: string = other().name\nprint(count, name, make().name)\n"));

        Assert.Equal(["type 'Item' has no field 'name'"], build.Errors.Select(error => error.Message));
    }

    [Fact]
    public void TypesOfOtherModulesAreImportedUnderANameOfTheirOwn()
    {
        var declarations = Generate("lib",
            ("src/a.neb", "export class Item\nend\nexport class Box<T>\n    value: T?\nend\n"),
            ("src/b.neb", "import { Item as First, Box } from \"a\"\n\nexport class Item\n    first: First? = nil\nend\n\nexport function pack(item: First): Box<Item>?\n    return nil\nend\n"));

        Assert.EndsWith(Lines(
            "declare module \"lib/b\"",
            "    import type { Box, Item as Item2 } from \"lib/a\"",
            "    @compiled(\"b\", \"qualified\")",
            "    class Item",
            "        first: Item2 | nil",
            "    end",
            "    function pack(item: Item2): Box<Item> | nil",
            "end"), declarations);
    }

    /// <summary>
    /// A subclass in another project cannot see the body of the base constructor, so the declaration
    /// says whether that constructor shows its instance and is there as an initializer.
    /// </summary>
    [Theory]
    [InlineData("self:setup()", "Base.__nebra_init(self)")]
    [InlineData("print(1)", "setmetatable(Base.new(), Derived)")]
    public void ASubclassOfALibraryClassKnowsHowToCreateIt(string body, string creation)
    {
        var declarations = Generate("lib", ("src/init.neb", $"export class Base\n    constructor()\n        {body}\n    end\n    function setup(): nil\n    end\nend\n"));
        var build = ProjectBuild.Run(null,
            ("nebra_modules/lib/lib.d.neb", declarations),
            ("src/main.neb", "import { Base } from \"lib\"\nclass Derived extends Base\n    size: number = 5\nend\nprint(new Derived())\n"));

        Assert.Empty(build.Errors);
        Assert.Contains(creation, build.Lua("src/main.neb"));
    }

    [Fact]
    public void AClassSharingItsNameIsTestedByTheIdentityOfItsModule()
    {
        var declarations = Generate("lib",
            ("src/a.neb", "export class Item\nend\n"),
            ("src/b.neb", "export class Item\nend\n"));
        var build = ProjectBuild.Run(null,
            ("nebra_modules/lib/lib.d.neb", declarations),
            ("src/main.neb", "import type { Item } from \"lib/a\"\nimport type { Item as Other } from \"lib/b\"\nlocal value: any = {}\nprint(value is Item, value is Other)\n"));

        Assert.Empty(build.Errors);
        Assert.Contains("@compiled(\"a\", \"qualified\")", declarations);
        Assert.Contains("\"Item\", \"a::Item\"", build.Lua("src/main.neb"));
        Assert.Contains("\"Item\", \"b::Item\"", build.Lua("src/main.neb"));
    }

    [Fact]
    public void ReExportsAreKept()
    {
        var declarations = Generate("lib",
            ("src/init.neb", "export { Item, make as create } from \"model/item\"\n"),
            ("src/model/item.neb", "export class Item\nend\nexport function make(): Item\n    return new Item()\nend\n"));

        Assert.StartsWith(Lines("declare module \"lib\"", "    export { Item, make as create } from \"lib/model/item\"", "end"), declarations);
    }

    [Fact]
    public void ATypeAModuleKeepsToItselfIsKnownButCannotBeImported()
    {
        var declarations = Generate("lib", ("src/init.neb", "class Hidden\n    count: number = 1\nend\n\nexport local hidden = new Hidden()\n"));

        Assert.Contains("    local class Hidden\n", declarations);
        var build = ProjectBuild.Run(null, ("nebra_modules/lib/lib.d.neb", declarations),
            ("src/main.neb", "import { hidden, Hidden } from \"lib\"\nlocal text: string = hidden.count\nprint(text)\n"));
        Assert.Equal([DiagnosticCode.ErrSymbolNotExported, DiagnosticCode.ErrTypeMismatch], build.Errors.Select(error => error.Code));
    }

    [Fact]
    public void WhatIsNotWrittenInTheSourceIsWrittenIntoTheDeclaration()
    {
        Assert.Equal(Lines(
                "declare module \"lib\"",
                "    count: number",
                "    names: string[]",
                "    function twice(value: number): number",
                "    async function later(): string",
                "    function isText(value: any): value is string",
                "    @compiled(\"init\")",
                "    enum Level",
                "        Low = 0",
                "        High = 5",
                "        Higher = 6",
                "        Text = \"text\"",
                "    end",
                "end"),
            Generate("lib", ("src/init.neb", Lines(
                "export local count = 1",
                "export local names = { \"a\" }",
                "export function twice(value: number)",
                "    return value * 2",
                "end",
                "export async function later()",
                "    return \"a\"",
                "end",
                "export function isText(value: any): value is string",
                "    return type(value) == \"string\"",
                "end",
                "export enum Level",
                "    Low",
                "    High = 5",
                "    Higher",
                "    Text = \"text\"",
                "end"))));
    }

    [Fact]
    public void AFunctionValueKeepsItsTypePredicate()
    {
        Assert.Equal(Lines(
                "declare module \"lib\"",
                "    function isNumber(value: any): value is number",
                "    function test(value: any): value is number",
                "end"),
            Generate("lib", ("src/init.neb", Lines(
                "export local isNumber = function(value: any): value is number return type(value) == \"number\" end",
                "export local test = isNumber"))));
    }

    [Fact]
    public void DocumentationAndAnnotationsAreKept()
    {
        Assert.Equal(Lines(
                "declare module \"lib\"",
                "    --- Opens the door.",
                "    ---@param width how far",
                "    ---@return whether it is open",
                "    ---@deprecated use push",
                "    @side(server)",
                "    function open(width: number = 1): boolean",
                "end"),
            Generate("lib", ("src/init.neb", Lines(
                "--- Opens the door.",
                "--- @param width how far",
                "--- @return whether it is open",
                "--- @deprecated use push",
                "@side(server)",
                "export function open(width: number = 1): boolean",
                "    return width > 0",
                "end"))));
    }

    [Fact]
    public void DocumentationReadsTheSameAfterItWasWritten()
    {
        var source = Lines(
            "--- Sums numbers.",
            "---",
            "--- It takes any number of them.",
            "--- And adds them up.",
            "---@generic T: number",
            "---@param first number The first one",
            "---@param second? string - The second one",
            "---@param rest the others",
            "---@return number sum The sum of all",
            "---@overload fun(first: number): number",
            "---@example",
            "--- print(sum(1, 2))",
            "---@see sum.other",
            "---@since 1.2",
            "---@nodiscard",
            "---@custom some text",
            "export function sum(first: number, second: string?, ...: number): number",
            "    return first",
            "end");
        var declarations = Generate("lib", ("src/init.neb", source));

        var written = DocCommentParser.ExtractAt(source, Array.FindIndex(source.Split('\n'), line => line.StartsWith("export function", StringComparison.Ordinal)) + 1);
        var read = DocCommentParser.ExtractAt(declarations, Array.FindIndex(declarations.Split('\n'), line => line.Contains("function sum", StringComparison.Ordinal)) + 1);
        Assert.NotNull(written);
        Assert.Equivalent(written, read, true);
    }

    [Fact]
    public void DeclarationsAnExportLeadsToAreWrittenAlong()
    {
        var declarations = Generate("lib",
            ("types/host.d.neb", "declare class Handle\n    id: number\nend\ndeclare class Unused\nend\ndeclare module \"engine\"\n    class Node\n    end\nend\n"),
            ("src/init.neb", "import { Node } from \"engine\"\n\nexport function use(handle: Handle, node: Node?): number\n    return handle.id\nend\n"));

        Assert.Contains("declare class Handle\n    id: number\nend\n", declarations);
        Assert.Contains("declare module \"engine\"\n    class Node\n    end\nend\n", declarations);
        Assert.DoesNotContain("Unused", declarations);
    }

    [Fact]
    public void ATypeOfAnotherPackageIsImportedFromThere()
    {
        var types = Generate("types", ("src/init.neb", "export class Item\n    count: number = 1\nend\n"));
        var library = Generate("lib", ("nebra_modules/types/types.d.neb", types),
            ("src/init.neb", "import { Item } from \"types\"\n\nexport function make(): Item\n    return new Item()\nend\n"));

        Assert.Equal(Lines("declare module \"lib\"", "    import type { Item } from \"types\"", "    function make(): Item", "end"), library);
        var build = ProjectBuild.Run(null, ("nebra_modules/types/types.d.neb", types), ("nebra_modules/lib/lib.d.neb", library),
            ("src/main.neb", "import { make } from \"lib\"\nimport { Item } from \"types\"\nlocal item: Item = make()\nlocal wrong: string = item.count\nprint(item, wrong)\n"));
        Assert.Equal([(DiagnosticCode.ErrTypeMismatch, 4)], build.Errors.Select(error => (error.Code, error.Span.StartLn)));
    }

    [Theory]
    [InlineData("out", "nebra_modules/lib/out/lib.d.neb")]
    [InlineData(".", "nebra_modules/lib/lib.d.neb")]
    public void DeclarationsBesideTheSourcesTheyComeFromAreNotRead(string output, string declarations)
    {
        var manifest = $"name = \"lib\"\nsource = \"src\"\noutput = \"{output}\"\n";
        const string main = "import { value } from \"lib\"\nlocal text: string = value\nprint(text)\n";
        const string outdated = "declare module \"lib\"\n    value: number\nend\n";

        Assert.Empty(ProjectBuild.Run(null, ("nebra_modules/lib/nebra.toml", manifest), (declarations, outdated),
            ("nebra_modules/lib/src/init.neb", "export local value = \"a\"\n"), ("src/main.neb", main)).Errors);
        Assert.Single(ProjectBuild.Run(null, ("nebra_modules/lib/nebra.toml", manifest), (declarations, outdated), ("src/main.neb", main)).Errors);
    }
}
