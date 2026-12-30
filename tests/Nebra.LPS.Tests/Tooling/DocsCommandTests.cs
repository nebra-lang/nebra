using System.Text.RegularExpressions;
using Nebra.LPS.Tests.Compiler;

namespace Nebra.LPS.Tests.Tooling;

public sealed class DocsCommandTests
{
    private const string Shapes = """
        --- Shapes and boxes.

        --- A point.
        export class Point
            --- The x.
            x: number = 0
            local secret: number = 1
            function area(): number return 1 end
            function inferred() return "text" end
            static function make(): Point return new Point() end
            get double(): number return 2 end
            operator +(other: Point): Point return self end
        end
        --- A box.
        --- @field v T The value
        export class Box<T> extends Point
            v: T
            constructor(v: T) self.v = v end
        end
        export interface Shape
            --- The area.
            method area(): number
        end
        --- Adds.
        --- @param a The first
        --- @param b number The second,
        ---   which goes on
        --- @return The sum
        --- @throws When a is nil
        --- @custom something else
        export function add(a: number, b: number): number return a + b end
        export function log(text: string, ...): nil print(text, ...) end
        --- @generic T the thing
        export function sub<T>(a: number, x: T): T return x end
        --- Text helpers.
        export extend string
            --- Shouts.
            function shout(): string return string.upper(self) end
        end
        """;

    [Fact]
    public void ThePagesOfDeclaredModulesStayInTheirDirectory()
    {
        using var project = new CommandLineProject(
            ("nebra.toml", "name = \"demo\"\ntypes_only = true\n"),
            ("src/host.d.neb", "declare module \"../../../outside\"\n    function f(): nil\nend\ndeclare module \"host:io\"\n    function g(): nil\nend\n"));

        var result = project.Run("docs");

        Assert.Equal((0, ""), (result.ExitCode, result.Errors));
        Assert.False(project.Exists("outside.md"));
        Assert.False(project.Exists("../outside.html"));
        Assert.True(project.Exists("docs/modules/_/_/_/outside.md"));
        Assert.True(project.Exists("docs/html/modules/host-io.html"));
        Assert.Contains("(modules/host-io.md)", project.Read("docs/index.md"));
        Assert.Contains("href=\"modules/_/_/_/outside.html\"", project.Read("docs/html/index.html"));
        Assert.Contains("href=\"../../../../assets/style.css\"", project.Read("docs/html/modules/_/_/_/outside.html"));
    }

    [Fact]
    public void ThePagesShowDeclarationsAsTheyAreWritten()
    {
        using var project = new CommandLineProject(("nebra.toml", "name = \"demo\"\nminify = true\n[mangle]\nenabled = true\nmangle_top_level = true\n"), ("src/lib/shapes.neb", Shapes));

        var result = project.Run("docs");

        Assert.Equal((0, ""), (result.ExitCode, result.Errors));
        Assert.Contains("- [`lib/shapes`](modules/lib/shapes.md) - Shapes and boxes.", project.Read("docs/index.md"));
        var page = project.Read("docs/modules/lib/shapes.md");
        foreach (var signature in new[]
                 {
                     "function log(text: string, ...: any): nil", "function area(): number", "function inferred(): string", "static function make(): Point", "get double(): number",
                     "operator +(other: Point): Point", "class Box<T>", "constructor(v: T)", "method area(): number",
                     "function sub<T>(a: number, x: T): T", "extend string", "function shout(): string",
                 })
        {
            Assert.Contains($"```nebra\n{signature}\n```", page);
        }

        Assert.Contains("- `a` (`number`) - The first\n- `b` (`number`) - The second,\n  which goes on\n", page);
        Assert.Contains("**Returns:**\n- `number` - The sum", page);
        Assert.Contains("**Throws:**\n- When a is nil", page);
        Assert.Contains("**@custom** something else", page);
        Assert.Contains("- `T` - the thing", page);
        Assert.Contains("- `v` (`T`) - The value", page);
        Assert.DoesNotContain("secret", page);
        Assert.Equal(1, page.Split("Shapes and boxes.").Length - 1);
    }

    [Fact]
    public void TheHtmlRendersMarkdownAndFindsItsStyle()
    {
        using var project = new CommandLineProject(("src/a/b/math.neb", "--- # Math\n---\n--- - one\n--- - **two**\nlocal hidden = 1\nexport function f() end\n"));

        Assert.Equal(0, project.Run("docs", "--no-md", "--out", "site").ExitCode);

        var page = project.Read("site/html/modules/a/b/math.html");
        Assert.Contains("<h1>Math</h1>\n<ul>\n<li>one</li>\n<li><strong>two</strong></li>\n</ul>", page);
        Assert.Contains("href=\"../../../assets/style.css\"", page);
        Assert.Contains("href=\"../../../modules/a/b/math.html\"", page);
        Assert.False(project.Exists("site/index.md"));
    }

    [Theory]
    [InlineData("--- Module.\n\n--- F.\nexport function f() end\n", "Module.", 1)]
    [InlineData("--- F.\nexport function f() end\n", null, 1)]
    [InlineData("--- F.\n@side(server)\nfunction g() end\nexport function f() end\n", null, 0)]
    [InlineData("#!/usr/bin/env nebra\n--- Module.\nimport { g } from \"other\"\nexport function f() end\n", "Module.", 0)]
    public void TheCommentAtTheTopBelongsToTheModuleOrToTheDeclarationBelow(string source, string? module, int documented)
    {
        using var project = new CommandLineProject(("src/m.neb", source), ("src/other.neb", "export function g() end\n"));
        project.Write("nebra.toml", "[mangle]\nenabled = false\n");

        var site = Nebra.Doc.DocSiteBuilder.Build(new Nebra.Configuration.Config { ProjectRoot = project.Root }, project.Root, out _);

        var page = site!.Modules.Single(candidate => candidate.Name == "m");
        Assert.Equal(module, page.Doc?.Summary);
        Assert.Equal(documented, page.Symbols.Count(symbol => symbol.Doc != null));
    }

    [Fact]
    public void EverySymbolOfAPageHasAnIdOfItsOwn()
    {
        using var project = new CommandLineProject(("src/main.neb", """
            --- One.
            export function area(a: number): number return a end
            --- Two.
            export function area(a: number, b: number): number return a * b end
            export function area_2(): number return 2 end
            export function _(): number return 3 end
            export class Box
                --- One.
                function set(a: number): number return a end
                --- Two.
                function set(a: string): string return a end
            end
            """));

        Assert.Equal((0, ""), (project.Run("docs").ExitCode, project.Run("docs").Errors));

        var ids = Regex.Matches(project.Read("docs/html/modules/main.html"), " id=\"([^\"]*)\"").Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(["Box", "Box-set", "Box-set-2", "area", "area-2", "area-2-2", "symbol"], ids.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("@own/library", "title: \"@own/library\"")]
    [InlineData("1.0", "title: \"1.0\"")]
    [InlineData("no", "title: \"no\"")]
    [InlineData("a\\\\b", "title: \"a\\\\b\"")]
    [InlineData("My library", "title: My library")]
    public void TheTitleIsATextInYaml(string name, string title)
    {
        using var project = new CommandLineProject(("nebra.toml", $"name = \"{name}\"\n"), ("src/main.neb", "export local x = 1\n"));

        project.Run("docs");

        Assert.Contains(title, project.Read("docs/index.md").Split('\n').Select(line => line.TrimEnd('\r')));
    }

    [Fact]
    public void AProjectWithErrorsIsNotDocumented()
    {
        using var project = new CommandLineProject(("src/bad.neb", "local x: number = \"s\"\n"));

        var result = project.Run("docs");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("error[E2001]", result.Errors);
        Assert.False(Directory.Exists(project.PathOf("docs")));
    }

    [Theory]
    [InlineData("source directory 'src' not found", "docs")]
    [InlineData("--out expects a directory", "docs", "--out")]
    [InlineData("--out expects a directory", "docs", "--out", "--no-md")]
    [InlineData("unexpected argument '--foo'", "docs", "--foo")]
    public void AMistakeInTheCallFails(string error, params string[] arguments)
    {
        using var project = new CommandLineProject();

        var result = project.Run(arguments);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(error, result.Errors);
    }

    [Fact]
    public void ABuildWritesTheDocsItIsConfiguredTo()
    {
        using var project = new CommandLineProject(("nebra.toml", "generate_docs = true\n"), ("src/m.neb", "export function f() end\n"));

        Assert.Equal(0, project.Run("build").ExitCode);

        Assert.True(project.Exists("out/docs/index.md"));
        Assert.True(project.Exists("out/docs/html/modules/m.html"));
    }

    [Fact]
    public void ATypesOnlyPackageIsDocumentedFromItsDeclarations()
    {
        using var project = new CommandLineProject(("nebra.toml", "types_only = true\n"),
            ("src/api.d.neb", "--- The host.\ndeclare module \"host\"\n    --- Calls.\n    function call(a: number): string\nend\n--- A player.\ndeclare class Player\n    name: string\nend\n"));

        Assert.Equal(0, project.Run("docs").ExitCode);

        Assert.Contains("function call(a: number): string\n```\n\nCalls.", project.Read("docs/modules/host.md"));
        Assert.Contains("class Player\n```\n\nA player.", project.Read("docs/modules/api.md"));
    }

    [Fact]
    public void TheDeclarationFileRepeatsEveryComment()
    {
        var build = ProjectBuild.Run(null, ("src/shapes.neb", Shapes));

        Assert.Empty(build.Errors);
        var declarations = ((string)build.Compiler.Cache["GeneratedDeclarations"]).Replace("\r\n", "\n");
        Assert.StartsWith("--- Shapes and boxes.\ndeclare module \"shapes\"\n", declarations);
        Assert.Contains("    ---@param a The first\n    ---@param b number The second,\n    ---   which goes on\n    ---@return The sum\n    ---@throws When a is nil\n    ---@custom something else\n    function add(", declarations);
        Assert.Contains("    --- Text helpers.\n    extend string\n        --- Shouts.\n        function shout(", declarations);
    }
}
