using Nebra.Configuration;
using Nebra.Doc;

namespace Nebra.LPS.Tests.Tooling;

/// <summary>What <c>nebra docs</c> finds in a module besides the declarations it marks with <c>export</c>.</summary>
public sealed class DocExportsTests
{
    private const string Library = """
        --- Helps.
        --- @param a The number
        export function helper(a: number): number return a end
        --- Over one.
        export function over(a: number): number return a end
        --- Over two.
        export function over(a: string): string return a end
        --- A class.
        export class Thing
            --- X.
            x: number = 1
        end
        export local first, second = 1, "b"

        """;

    [Fact]
    public void NamesPassedOnFromOtherModulesAreDocumented()
    {
        var site = Build(("util.neb", Library),
            ("lib.neb", "export { helper, over, Thing as Item, second } from \"util\"\n"),
            ("again.neb", "export { Item as Part } from \"lib\"\n"));

        Assert.Equal(["function helper(a: number): number", "function over(a: number): number", "function over(a: string): string", "class Item", "second: string"], Signatures(site, "lib"));
        var item = Module(site, "lib").Symbols.Single(symbol => symbol.Name == "Item");
        Assert.Equal(("A class.", "X."), (item.Doc?.Summary, item.Members.Single().Doc?.Summary));
        Assert.Equal(["class Part"], Signatures(site, "again"));
    }

    [Fact]
    public void TheMembersOfAReturnedTableAreDocumented()
    {
        var site = Build(("lib.neb", """
            local M = {
                --- The version.
                version = "1.0",
            }
            --- Goes.
            --- @param a The way
            function M.go(a: number): number return a end
            function M.inferred() return "text" end
            function M:turn() end
            --- Assigned.
            M.assigned = function(x: string) return x end
            M.flag = true
            M.flag = false
            local function hidden() end
            return M
            """));

        Assert.Equal(["M.version: string", "function M.go(a: number): number", "function M.inferred(): string", "function M:turn(): nil", "function M.assigned(x: string): string", "M.flag: boolean"], Signatures(site, "lib"));
        Assert.Equal(["The version.", "Goes.", null, null, "Assigned.", null], Module(site, "lib").Symbols.Select(symbol => symbol.Doc?.Summary));
    }

    [Theory]
    [InlineData("--- Goes.\nlocal function go(): number return 1 end\nclass Car end\nreturn { go = go, Car = Car, limit = 5 }\n", "function go(): number", "class Car", "limit: number")]
    [InlineData("class Player end\nreturn Player\n", "class Player")]
    [InlineData("local function only(): number return 1 end\nreturn only\n", "function only(): number")]
    [InlineData("local count = 1\nreturn count\n", "count: number")]
    public void AnyOtherReturnedValueIsDocumented(string source, params string[] expected)
    {
        Assert.Equal(expected, Signatures(Build(("lib.neb", source)), "lib"));
    }

    [Theory]
    [InlineData("return function(a: number): number return a end\n", "function lib(a: number): number")]
    [InlineData("return async function(...): string return \"a\" end\n", "async function lib(...: any): string")]
    [InlineData("return 5\n", "lib: number")]
    [InlineData("return { 1, 2 }\n", "lib: number[]")]
    [InlineData("class Car end\nreturn new Car()\n", "lib: Car")]
    [InlineData("local function make(): string return \"a\" end\nreturn make()\n", "lib: string")]
    [InlineData("local function make(): number return 1 end\nreturn (make), 2\n", "function make(): number")]
    [InlineData("local M = { limit = 5 }\nfunction M.go(): number return 1 end\nreturn setmetatable(M, { __call = function() return 1 end })\n", "M.limit: number", "function M.go(): number")]
    public void AValueWithoutANameGoesByTheNameOfItsModule(string source, params string[] expected)
    {
        Assert.Equal(expected, Signatures(Build(("lib.neb", source)), "lib"));
        Assert.Equal(expected, Signatures(Build(("lib/init.neb", source)), "lib/init"));
    }

    [Fact]
    public void TheCommentAboveAReturnBelongsToTheValue()
    {
        var site = Build(("half.neb", "--- Divides.\n\n--- Halves a number.\n--- @param a The number\nreturn function(a: number): number return a / 2 end\n"));

        Assert.Equal("Halves a number.", Module(site, "half").Symbols.Single().Doc?.Summary);
    }

    [Theory]
    [InlineData("print(1)\n")]
    [InlineData("print(1)\nreturn\n")]
    [InlineData("return nil\n")]
    public void AModuleThatGivesNothingHasNoPage(string source)
    {
        Assert.Empty(Build(("main.neb", source)).Modules);
    }

    [Fact]
    public void ADeclarationFileShowsWhatImportersSee()
    {
        var site = Build(new Config { TypesOnly = true }, ("lib.d.neb", """
            export declare function marked(): number
            """), ("modules.d.neb", """
            declare module "inner"
                function go(): number
            end
            declare module "outer"
                export { go as run } from "inner"
                local interface Hidden
                    x: number
                end
                function stop(): Hidden
            end
            """));

        Assert.Equal(["function marked(): number"], Signatures(site, "lib"));
        Assert.Equal(["function stop(): Hidden", "function run(): number"], Signatures(site, "outer"));
    }

    [Fact]
    public void NamesPassedOnFromADeclarationFileAreDocumented()
    {
        var site = Build(("native.d.neb", "--- Goes.\nexport declare function go(): number\n"), ("lib.neb", "export { go } from \"native\"\n"));

        Assert.Equal(["function go(): number"], Signatures(site, "lib"));
        Assert.Equal("Goes.", Module(site, "lib").Symbols.Single().Doc?.Summary);
    }

    [Fact]
    public void ACommentBelongsToTheFirstDeclarationOfItsLineOnly()
    {
        var site = Build(
            ("lib.neb", """
                --- A point.
                export interface Point x: number y: number end
                --- A level.
                export enum Level Low High end
                --- Goes.
                export function go() end export function stop() end
                """),
            ("list.neb", "--- The list.\nreturn { size = 1, other = 2 }\n"));

        Assert.Equal(["A point.", "A level.", "Goes.", null], Module(site, "lib").Symbols.Select(symbol => symbol.Doc?.Summary));
        Assert.All(Module(site, "lib").Symbols.SelectMany(symbol => symbol.Members), member => Assert.Null(member.Doc));
        Assert.All(Module(site, "list").Symbols, symbol => Assert.Null(symbol.Doc));
    }

    [Fact]
    public void ACommentOfAModuleIsNotThatOfAMemberInItsLine()
    {
        var site = Build(new Config { TypesOnly = true }, ("host.d.neb", "--- The module.\ndeclare module \"host\" function run(): nil end\n"));

        Assert.Null(Module(site, "host").Symbols.Single().Doc);
    }

    [Fact]
    public void AnAnnotationOfSeveralLinesKeepsTheComment()
    {
        var site = Build(("lib.neb", "--- A class.\n@side(\n    server,\n    shared\n)\nexport class Thing\n    --- X.\n    @side(\n        server\n    )\n    x: number = 1\nend\n"));

        var thing = Module(site, "lib").Symbols.Single();
        Assert.Equal(("A class.", "X."), (thing.Doc?.Summary, thing.Members.Single().Doc?.Summary));
    }

    private static DocSite Build(params (string Name, string Text)[] sources) => Build(new Config(), sources);

    private static DocSite Build(Config config, params (string Name, string Text)[] sources)
    {
        using var project = new CommandLineProject(sources.Select(source => ("src/" + source.Name, source.Text)).ToArray());
        config.ProjectRoot = project.Root;
        var site = DocSiteBuilder.Build(config, project.Root, out var diagnostics);
        Assert.True(site != null, string.Join('\n', diagnostics.Select(diagnostic => diagnostic.Message)));
        return site;
    }

    private static DocModule Module(DocSite site, string name) => site.Modules.Single(module => module.Name == name);

    private static IEnumerable<string> Signatures(DocSite site, string name) => Module(site, name).Symbols.Select(symbol => symbol.Signature);
}
