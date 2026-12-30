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

    [Fact]
    public void AValueHoldingAClassIsATable()
    {
        var declarations = Generate("lib", ("src/kinds.neb", "export class Pool<T>\n    kind = Pool\nend\nclass Plain\nend\nexport local kinds = { pool = Pool, plain = Plain }\nexport local Kept = Pool\nexport function kindOf() return Pool end\nexport function either(first: boolean) return first and Pool or Plain end\n"));

        Assert.EndsWith(Lines(
            "    class Pool<T>",
            "        kind: table",
            "    end",
            "    kinds: { pool: table, plain: table }",
            "    Kept: table",
            "    function kindOf(): table",
            "    function either(first: boolean): table",
            "end"), declarations);

        var build = ProjectBuild.Run(null,
            ("nebra_modules/lib/lib.d.neb", declarations),
            ("src/main.neb", "import { kinds, Kept, kindOf, Pool } from \"lib/kinds\"\nprint(kinds.pool.limit, Kept == Pool, kindOf().limit, new Pool().kind == Pool)\n"));

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics.Select(diagnostic => diagnostic.Message));
    }

    private const string LibraryWithMarkers = "@track\nexport class Player\n    @track\n    function name(): string return \"p\" end\nend\n@track\nexport function spawn(): Player return new Player() end\n@track\n@side(client)\nexport local limit = 1\n";

    private const string MarkingAnnotation = "export local annotation = { targets = { \"Class\", \"Function\", \"Variable\", \"ClassMethod\" } }\n\nexport function apply(target: any): any\n    target.annotations[#target.annotations + 1] = ir.annotation(\"seen\", {})\n    return target\nend\n";

    private static string GenerateWithMarkers()
    {
        var library = ProjectBuild.Run(config =>
        {
            config.Name = "lib";
            config.Annotations = ["annotations"];
        }, ("annotations/track.neb", MarkingAnnotation), ("src/model/player.neb", LibraryWithMarkers), ("src/util.neb", "export function clamp(value: number): number return value end\n"));

        Assert.Empty(library.Compiler.Diagnostics.Diagnostics.Select(diagnostic => diagnostic.Message));
        return (string)library.Compiler.Cache["GeneratedDeclarations"]!;
    }

    /// <summary>The marker is an entry for the reflection of the library, and its name is unknown to other projects or means something else there.</summary>
    [Fact]
    public void AMarkerAnAnnotationLeftBehindIsNoPartOfTheDeclaration()
    {
        Assert.StartsWith(Lines(
            "declare module \"lib/model/player\"",
            "    @compiled(\"model/player\")",
            "    class Player",
            "        function name(): string",
            "    end",
            "    function spawn(): Player",
            "    @side(client)",
            "    limit: number",
            "end"), GenerateWithMarkers());
    }

    [Theory]
    [InlineData("types/lib.d.neb")]
    [InlineData("nebra_modules/lib/lib.d.neb")]
    public void TheIdsOfALibraryAreKnownWhereverItsDeclarationIs(string place)
    {
        var build = ProjectBuild.Run(config => config.Globals = place.StartsWith("types/", StringComparison.Ordinal) ? ["types/"] : [],
            (place, GenerateWithMarkers()),
            ("src/main.neb", "import \"lib/model/player\"\nprint(reflect.get(\"model/player::Player\"), reflect.get(\"model/player::spawn\"), reflect.get(\"util::clamp\"))\nprint(reflect.get(\"model/other::Player\"))\n"));

        var warning = Assert.Single(build.Compiler.Diagnostics.Diagnostics);
        Assert.Equal((DiagnosticCode.WarnUnknownReflectionId, 3), (warning.Code, warning.Span.StartLn));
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

    [Fact]
    public void ParametersWithoutATypeTakeAnything()
    {
        var declarations = Generate("lib", ("src/init.neb",
            "export function log(text: string, ...): nil\n    print(text, ...)\nend\nexport interface Sink\n    method write(...)\nend\nexport class Log\n    constructor(...)\n    end\n    async function flush(...): nil\n    end\nend\nexport local count = function(...) return select(\"#\", ...) end\nexport extend string\n    function fill(...): string\n        return self:format(...)\n    end\nend\n"));

        Assert.Equal(Lines(
            "declare module \"lib\"",
            "    function log(text: string, ...: any): nil",
            "    @compiled(\"init\")",
            "    interface Sink",
            "        method write(...: any): nil",
            "    end",
            "    @compiled(\"init\")",
            "    class Log",
            "        constructor(...: any)",
            "        async function flush(...: any): nil",
            "    end",
            "    function count(...: any): number",
            "    extend string",
            "        function fill(...: any): string",
            "    end",
            "end"), declarations);
    }

    [Fact]
    public void AnAliasOfAnOverloadedFunctionHasAllOverloads()
    {
        var declarations = Generate("lib", ("src/init.neb", "function convert(x: number): string return tostring(x) end\nfunction convert(x: string): number return #x end\nexport local alias = convert\n"));

        Assert.Equal(Lines("declare module \"lib\"", "    function alias(x: number): string", "    function alias(x: string): number", "end"), declarations);
    }

    private const string Base = "export class Shape\n    size: number = 1\nend\nclass Secret extends Shape\n    s: number = 4\nend\nexport function secret(): Secret\n    return new Secret()\nend\nexport function weigh(value: Secret): number\n    return value.s\nend\n";

    /// <summary>A type another package does not export, in all four ways the two packages can be installed.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ATypeAnotherPackageKeepsToItselfIsWrittenAlong(bool isBaseDeclared, bool isMiddleDeclared)
    {
        const string middle = "import { secret } from \"base\"\nexport local hold = secret()\nexport local all = { secret() }\n";
        (string, string) From(string package, bool isDeclared, string source, params (string, string)[] installed) => isDeclared
            ? ($"nebra_modules/{package}/{package}.d.neb", Generate(package, [.. installed, ("src/init.neb", source)]))
            : ($"nebra_modules/{package}/init.neb", source);

        var first = From("base", isBaseDeclared, Base);
        var second = From("middle", isMiddleDeclared, middle, first, ("nebra_modules/base/init.lua", ""));
        if (isMiddleDeclared)
        {
            Assert.Equal(Lines("declare module \"middle\"", "    import type { Shape } from \"base\"", "    hold: Secret", "    all: Secret[]",
                "    @compiled(\"init\", origin = \"base\")", "    local class Secret extends Shape", "        s: number", "    end", "end"), second.Item2);
        }

        var build = ProjectBuild.Run(null, first, ("nebra_modules/base/init.lua", ""), ("nebra_modules/middle/init.lua", ""), second,
            ("src/main.neb", "import { hold, all } from \"middle\"\nimport { Shape, secret, weigh } from \"base\"\nlocal mut own = secret()\nown = hold\nprint(hold is Shape, weigh(hold), weigh(all[0]), own.s)\nlocal wrong: string = hold.s\n"));

        Assert.Equal([(DiagnosticCode.ErrTypeMismatch, 6)], build.Errors.Select(error => (error.Code, error.Span.StartLn)));
    }

    [Fact]
    public void ATypeOfAnotherPackageIsPassedOnWithTheModuleItIsFrom()
    {
        var first = ("nebra_modules/base/base.d.neb", Generate("base", ("src/init.neb", Base)));
        var second = ("nebra_modules/middle/middle.d.neb", Generate("middle", first, ("src/init.neb", "import { secret } from \"base\"\nexport local hold = secret()\n")));
        var third = Generate("top", first, second, ("src/init.neb", "import { hold } from \"middle\"\nexport function get() return hold end\n"));

        Assert.Contains("@compiled(\"init\", origin = \"base\")\n    local class Secret extends Shape", third);
        Assert.Contains("import type { Shape } from \"base\"", third);
        Assert.Empty(ProjectBuild.Run(null, first, second, ("nebra_modules/top/top.d.neb", third),
            ("src/main.neb", "import { hold } from \"middle\"\nimport { get } from \"top\"\nimport { weigh } from \"base\"\nlocal mut value = hold\nvalue = get()\nprint(weigh(value), weigh(get()))\n")).Errors);
    }

    [Theory]
    [InlineData("class Box\n    v: number = 1\nend\nreturn Box\n", "Box", "local class Box", "print(new Value().v, Value.w)", 1)]
    [InlineData("local function twice(x: number): number\n    return x * 2\nend\nreturn twice\n", "twice", "function twice(x: number): number", "Value(\"a\")", 1)]
    [InlineData("return function(x: number): number return x end\n", "value", "function value(x: number): number", "Value(\"a\")", 1)]
    [InlineData("return { size = 1, name = \"a\" }\n", "value", "value: { size: number, name: string }", "local a: string = Value.size", 1)]
    [InlineData("enum Color\n    Red\nend\nreturn Color\n", "Color", "local enum Color", "local a: string = Value.Red", 1)]
    [InlineData("local count: number = 3\nreturn count\n", "count", "count: number", "local a: string = Value", 1)]
    [InlineData("local M = {}\nfunction M.run(): nil\nend\nreturn M\n", "M", "M: table", "Value.run()\nValue.other()", 0)]
    public void AModuleThatReturnsAValueKeepsItsType(string source, string member, string declared, string use, int errors)
    {
        var declarations = Generate("lib", ("src/init.neb", source));
        Assert.StartsWith($"@compiled(returns = \"{member}\")\ndeclare module \"lib\"\n", declarations);
        Assert.Contains("    " + declared, declarations);

        foreach (var kind in (string[])["Value", "* as Value"])
        {
            var main = ("src/main.neb", $"import {kind} from \"lib\"\n{use}\n");
            var fromSources = ProjectBuild.Run(null, ("nebra_modules/lib/init.neb", source), ("nebra_modules/lib/init.lua", ""), main);
            var fromDeclarations = ProjectBuild.Run(null, ("nebra_modules/lib/lib.d.neb", declarations), main);

            Assert.Equal(errors, fromSources.Errors.Count);
            Assert.Equal(fromSources.Errors.Select(error => error.Message), fromDeclarations.Errors.Select(error => error.Message));
            Assert.Equal(fromSources.Lua("src/main.neb"), fromDeclarations.Lua("src/main.neb"));
        }

        var named = ProjectBuild.Run(null, ("nebra_modules/lib/lib.d.neb", declarations), ("src/main.neb", $"import {{ {member} }} from \"lib\"\nprint({member})\n"));
        Assert.Equal(DiagnosticCode.ErrSymbolNotExported, Assert.Single(named.Errors).Code);
    }

    /// <summary>A default import of a declared module knows its members, without taking them for everything there is.</summary>
    [Theory]
    [InlineData("local size: string = lib.size", DiagnosticCode.ErrTypeMismatch)]
    [InlineData("lib.scale(\"a\")", DiagnosticCode.ErrTypeMismatch)]
    [InlineData("lib.scale(1).size()", null)]
    [InlineData("local box = lib.Box.new(1)\nlocal text: string = box.width", DiagnosticCode.ErrTypeMismatch)]
    [InlineData("lib(1)\nprint(lib.other, lib.other.more, #lib)\nlocal own: string = lib", null)]
    [InlineData("local held = lib\nprint(held.other)", null)]
    public void ADefaultImportOfADeclaredModuleKnowsItsMembers(string use, DiagnosticCode? code)
    {
        const string library = "declare module \"lib\"\n    size: number\n    function scale(by: number): any\n    class Box\n        width: number\n        constructor(width: number)\n    end\nend\n";
        var build = ProjectBuild.Run(null, ("nebra_modules/lib/lib.d.neb", library), ("src/main.neb", $"import lib from \"lib\"\n{use}\n"));

        Assert.Equal(code is { } expected ? [expected] : Array.Empty<DiagnosticCode>(), build.Errors.Select(error => error.Code));
        Assert.Equal(DiagnosticCode.ErrSymbolNotFound,
            Assert.Single(ProjectBuild.Run(null, ("nebra_modules/lib/lib.d.neb", library), ("src/main.neb", "import * as lib from \"lib\"\nprint(lib.other)\n")).Errors).Code);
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
