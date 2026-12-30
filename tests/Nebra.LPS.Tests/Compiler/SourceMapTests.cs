using System.Text.Json;
using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Runtime;

namespace Nebra.LPS.Tests.Compiler;

public sealed class SourceMapTests
{
    private static ProjectBuild Build(string source, params (string Name, string Source)[] others)
    {
        return ProjectBuild.Run(config => config.SourceMaps = true, others.Append(("src/main.neb", source)).ToArray());
    }

    private static int[] MapOf(ProjectBuild build)
    {
        var path = Path.Combine(build.Root, "src/main.neb");
        return build.Compiler.Packages.Values.SelectMany(package => package.Files).First(file => file.Filename == path).GeneratedLineSources!;
    }

    private static int SourceLineOf(ProjectBuild build, string generatedText)
    {
        var lines = build.Lua("src/main.neb").Split('\n');
        return MapOf(build)[Array.FindIndex(lines, line => line.Contains(generatedText))];
    }

    [Fact]
    public void AGeneratedLineMapsToTheLineItWasWrittenOn()
    {
        var build = Build("print(1)\n\n\nprint(2)\n");

        Assert.Empty(build.Errors);
        Assert.Equal(1, SourceLineOf(build, "print(1)"));
        Assert.Equal(4, SourceLineOf(build, "print(2)"));
    }

    [Fact]
    public void AnImportMapsToItsOwnLine()
    {
        var build = Build("local before = tostring(1)\n\nimport { first, second, third } from \"lib\"\nprint(before, first(), third())\n",
            ("src/lib.neb", "export function first() end\nexport function second() end\nexport function third() end\n"));

        Assert.Empty(build.Errors);
        Assert.Equal(1, SourceLineOf(build, "local before"));
        Assert.Equal(3, SourceLineOf(build, "require(\"lib\")"));
        Assert.Equal(3, SourceLineOf(build, "local third"));
        Assert.Equal(4, SourceLineOf(build, "print(before"));
    }

    [Fact]
    public void HelpersAtTheTopDoNotShiftTheLines()
    {
        var build = Build("local value: any = 1\n\nprint(value == nil or `a{value}`)\n\nerror(\"boom\")\n");

        Assert.Empty(build.Errors);
        Assert.Equal(5, SourceLineOf(build, "error(\"boom\")"));
        Assert.Equal(0, MapOf(build)[0]);
    }

    [Fact]
    public void ADefaultMethodCopiedFromAnotherFileHasNoLines()
    {
        var build = Build("import { Checked } from \"lib\"\nclass Box implements Checked end\n\nprint(new Box())\n",
            ("src/lib.neb", "export interface Checked\n    method check()\n\n        if self ~= nil then error(\"bad\") end\n    end\nend\n"));

        Assert.Empty(build.Errors);
        Assert.Equal(0, SourceLineOf(build, "if self ~= nil"));
        Assert.Equal(0, SourceLineOf(build, "error(\"bad\")"));
        Assert.Equal(4, SourceLineOf(build, "print(Box.new())"));
    }

    [Fact]
    public void TheBodyOfAFunctionAndAMethodIsMapped()
    {
        var build = Build("local function run(): number\n\n    return 41\nend\n\nclass C\n    function m(): number\n\n        return 42\n    end\nend\n\nprint(run, C)\n");

        Assert.Empty(build.Errors);
        Assert.Equal(3, SourceLineOf(build, "return 41"));
        Assert.Equal(9, SourceLineOf(build, "return 42"));
    }

    [Fact]
    public void AnExpandedStatementKeepsItsLineOnEveryGeneratedLine()
    {
        var build = Build("local list = { 1 }\nfor _, value in ipairs(list) do\n    print(value)\nend\n");

        Assert.Empty(build.Errors);
        var map = MapOf(build);
        Assert.Equal(build.Lua("src/main.neb").Split('\n').Length, map.Length);
        Assert.Equal(3, SourceLineOf(build, "print(value)"));
    }

    private const string Marked = """
        declare function at(name: string): any
        declare none: any
        class Base
            get g(): any
                return at("getter")
            end
            static function s(a: any = at("default of a parameter")): any
                return a
            end
            n: any = at("field")
            static k: any = at("static field")
            constructor(x: any, y: any = at("default in a constructor"))
                at("constructor")
            end
        end
        class Derived extends Base
            m: any = at("field of a derived class")
            constructor()
                super(at("super"))
            end
        end
        class Plain
            text: any = "a"
            value: any = at("field of a class without a constructor")
        end
        if at("if") then
            at("then")
        elseif at("elseif") then
            at("second branch")
        elseif none?.x ?? at("elseif with statements before it") then
            at("third branch")
        end
        repeat
            local z = 1
        until at("until") == z
        while (none?.x ?? at("while")) == 2 do end
        local broken = {
            first = none?.x ?? at("table field with statements before it"),
            second = "a text that makes the line long enough to be broken",
            third = function(): any
                return at("function in a table")
            end,
            fourth = at("last table field"),
        }
        print(Derived, Plain, broken,
            none?.y ?? at("argument with statements before it"))
        at("last statement")
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryPartOfAProgramMapsToItsOwnLine(bool minify)
    {
        var build = ProjectBuild.Run(config => config.Minify = minify, ("src/main.neb", Marked));

        Assert.Empty(build.Errors);
        var source = Marked.Split('\n');
        var generated = build.Lua("src/main.neb").Split('\n');
        var map = MapOf(build);
        Assert.Equal(generated.Length, map.Length);

        var names = System.Text.RegularExpressions.Regex.Matches(Marked, "at\\((\"[^\"]+\")\\)").Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(22, names.Count);
        Assert.All(names, name => Assert.Equal(
            Array.FindIndex(source, line => line.Contains(name)) + 1,
            map[Array.FindIndex(generated, line => line.Contains(name))]));
    }

    [Fact]
    public void TheFileNamesTheGeneratedFileAndItsSource()
    {
        var root = Directory.CreateTempSubdirectory("nebra-map").FullName;
        var map = JsonDocument.Parse(SourceMapFile.Render(Path.Combine(root, "out/server/main.lua"), Path.Combine(root, "src/server/main.neb"), [0, 3])).RootElement;

        Assert.Equal(1, map.GetProperty("version").GetInt32());
        Assert.Equal("main.lua", map.GetProperty("file").GetString());
        Assert.Equal("../../src/server/main.neb", map.GetProperty("source").GetString());
        Assert.Equal([0, 3], map.GetProperty("lines").EnumerateArray().Select(line => line.GetInt32()));
    }

    private static SourceLocations Locations()
    {
        var locations = new SourceLocations();
        locations.Add("/project/out/server/main.lua", "src/server/main.neb", [0, 3, 7]);
        return locations;
    }

    [Theory]
    [InlineData("/project/out/server/main.lua:2: boom", "src/server/main.neb:3: boom")]
    [InlineData("out/server/main.lua:3: boom", "src/server/main.neb:7: boom")]
    [InlineData(".../out/server/main.lua:2: boom", "src/server/main.neb:3: boom")]
    [InlineData("in function </project/out/server/main.lua:3>", "in function <src/server/main.neb:7>")]
    [InlineData("stack traceback:\n\t/project/out/server/main.lua:2: in function 'run'\n\t[C]: in ?", "stack traceback:\n\tsrc/server/main.neb:3: in function 'run'\n\t[C]: in ?")]
    [InlineData("/project/out///server/main.lua:2: boom", "src/server/main.neb:3: boom")]
    [InlineData("...ct/out////server//main.lua:2: boom", "src/server/main.neb:3: boom")]
    [InlineData("server/main.lua:2: called by out/server/main.lua:3: boom", "src/server/main.neb:3: called by src/server/main.neb:7: boom")]
    public void APositionInAGeneratedFileIsTranslated(string text, string expected)
    {
        Assert.Equal(expected, Locations().Translate(text));
    }

    [Fact]
    public void ADirectoryWithASpaceOrABracketIsPartOfThePosition()
    {
        var locations = new SourceLocations();
        locations.Add("/my [old] project/out/main.lua", "src/main.neb", [0, 3]);

        Assert.Equal("error in src/main.neb:3: boom", locations.Translate("error in /my [old] project/out/main.lua:2: boom"));
        Assert.Equal("src/main.neb:3: boom", locations.Translate("...d] project/out/main.lua:2: boom"));
    }

    [Theory]
    [InlineData("/project/out/server/main.lua:1: helper")]
    [InlineData("/project/out/server/main.lua:9: past the end")]
    [InlineData("/somewhere/other.lua:2: not ours")]
    [InlineData("nothing to see: 12")]
    [InlineData("/other/server/main.lua:2: not ours")]
    [InlineData("domain.lua:2: not ours")]
    [InlineData("C:\\project\\out/server/main.lua:2: not ours")]
    public void AnythingElseIsLeftAlone(string text)
    {
        Assert.Equal(text, Locations().Translate(text));
    }

    [Theory]
    [InlineData(LuaVersion.Lua51)]
    [InlineData(LuaVersion.Lua53)]
    [InlineData(LuaVersion.Lua54)]
    [InlineData(LuaVersion.LuaJIT)]
    public void TheCodeBehindAVariableThatIsClosedIsMapped(LuaVersion target)
    {
        var build = ProjectBuild.Run(config => (config.SourceMaps, config.Target) = (true, target),
            ("src/main.neb", "local held <close> = setmetatable({}, { __close = function() end })\nprint(\"two\")\n\nerror(\"four\")\n"));

        Assert.Empty(build.Errors);
        Assert.Equal(2, SourceLineOf(build, "print(\"two\")"));
        Assert.Equal(4, SourceLineOf(build, "error(\"four\")"));
    }

    [Fact]
    public void ValuesInLinesOfTheirOwnAreMapped()
    {
        var build = Build("""
            local function name(value: number): string
                local text = match value
                    case 1 when tostring(value) == "x" then "first"
                    case 2 then
                        "second"
                    case _ then "other"
                end
                return text
            end
            local function join(
                first: string = "a",
                second: string = tostring("b")
            ): string
                return first .. second
            end
            local function guarded(value: number?): string
                guard value else
                    tostring("none")
                return "some"
            end
            print(name(1), join(), guarded(nil))

            """);

        Assert.Empty(build.Errors);
        Assert.Equal(3, SourceLineOf(build, "tostring(value) == \"x\""));
        Assert.Equal(5, SourceLineOf(build, "\"second\""));
        Assert.Equal(6, SourceLineOf(build, "\"other\""));
        Assert.Equal(12, SourceLineOf(build, "tostring(\"b\")"));
        Assert.Equal(18, SourceLineOf(build, "tostring(\"none\")"));
    }
}
