using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

public sealed class TestCommandTests
{
    private const string Settings = "name = \"sample\"\n[code]\nindex_base = 1\n";
    private const string Imports = "import { test, describe, skip, beforeEach, afterEach, expect } from \"nebra:test\"\n";

    private static CommandLine Project(params (string Path, string Content)[] files) =>
        new([("nebra.toml", Settings), .. files.Select(file => (file.Path, file.Path.StartsWith("tests/") ? Imports + file.Content : file.Content))]);

    private static (int ExitCode, string Output, string Error) RunTests(string content, params string[] arguments)
    {
        using var project = Project(("tests/sample.neb", content));
        return project.Run(["test", .. arguments]);
    }

    private static int IndexOf(string output, string text)
    {
        Assert.Contains(text, output);
        return output.IndexOf(text, StringComparison.Ordinal);
    }

    [Fact]
    public void ATestImportsModulesTheWayTheProjectDoes()
    {
        const string Import = "import { add } from \"calc\"\n";
        using var project = Project(
            ("src/calc.neb", "export function add(a: number, b: number): number\n    return a + b\nend\n"),
            ("src/util/twice.neb", Import + "export function twice(a: number): number\n    return add(a, a)\nend\n"),
            ("src/calc_test.neb", Imports + Import + "test(\"inside\", function(): nil expect(add(1, 2)):toBe(3) end)\n"),
            ("tests/calc.neb", "import { twice } from \"util/twice\"\nimport { add } from \"../src/calc\"\ntest(\"outside\", function(): nil expect(twice(2)):toBe(add(1, 3)) end)\n"));

        var (exitCode, output, error) = project.Run("test");

        Assert.Equal((0, ""), (exitCode, error));
        Assert.Contains("✓ all 2 test(s) passed", output);
    }

    [Theory]
    [InlineData("nope", "nebra test: source directory 'nope' not found.\n")]
    [InlineData("src", "")]
    public void ASourceDirectoryThatDoesNotExistIsNamed(string source, string expected)
    {
        using var project = new CommandLine(("nebra.toml", $"source = \"{source}\"\n"), ("src/main.neb", "print(1)\n"));

        var (exitCode, _, error) = project.Run("test");

        Assert.Equal(1, exitCode);
        Assert.Equal(expected + "nebra test: no test files found. Searched dirs: tests, test; patterns: _test.neb, .test.neb.\n", error);
    }

    [Fact]
    public void DirectoriesWithTheSameBeginningAreBothRun()
    {
        using var project = Project(("tests/a.neb", "test(\"a\", function(): nil end)\n"), ("test/b.neb", Imports + "test(\"b\", function(): nil end)\n"));

        var (exitCode, output, _) = project.Run("test");

        Assert.Equal(0, exitCode);
        Assert.Contains("✓ all 2 test(s) passed", output);
    }

    [Fact]
    public void ThePatternsAndDirectoriesOfTheProjectSayWhatIsATest()
    {
        const string Test = "test(\"NAME\", function(): nil end)\n";
        using var project = new CommandLine(
            ("nebra.toml", Settings + "[test]\ndirs = [\"checks\"]\npatterns = [\"_spec.neb\"]\nquiet = true\n"),
            ("src/size_spec.neb", Imports + Test.Replace("NAME", "by pattern")),
            ("src/size_test.neb", Imports + Test.Replace("NAME", "usual pattern")),
            ("checks/any.neb", Imports + Test.Replace("NAME", "by directory")),
            ("tests/usual.neb", Imports + Test.Replace("NAME", "usual directory")));

        var (exitCode, output, _) = project.Run("test");

        Assert.Equal(0, exitCode);
        Assert.Contains("✓ all 2 test(s) passed", output);
        Assert.DoesNotContain("by pattern", output);
    }

    [Fact]
    public void QuietTestsShowOnlyWhatFailed()
    {
        using var project = Project(
            ("tests/a.neb", "test(\"fine\", function(): nil end)\nskip(\"later\", function(): nil end)\n"),
            ("tests/b.neb", """
                describe("group", function(): nil
                    test("works", function(): nil end)
                    test("breaks", function(): nil error({ code = 1 }) end)
                end)
                describe("fine", function(): nil test("too", function(): nil end) end)
                """));

        var (exitCode, output, _) = project.Run("test", "--quiet");

        var lines = output.ReplaceLineEndings("\n").Split('\n').Where(line => line.Trim().Length > 0).ToList();
        var traceback = lines.IndexOf("      stack traceback:");
        Assert.Equal(1, exitCode);
        Assert.Equal(["--- tests/b.neb ---", "group", "  ✗ breaks", "      (error object is a table value)"], lines[..traceback]);
        Assert.Equal(["✗ 1 failed, 3 passed (4 total), 1 skipped", "  • group > breaks", "    tests/b.neb"], lines[^3..]);
    }

    [Fact]
    public void QuietTestsThatPassAreOneLine()
    {
        using var project = Project(("tests/a.neb", "test(\"fine\", function(): nil end)\n"));

        Assert.Equal((0, "✓ all 1 test(s) passed\n"), (project.Run("test", "-q").ExitCode, project.Run("test", "-q").Output.ReplaceLineEndings("\n")));
    }

    [Fact]
    public void AnErrorOutsideOfATestFailsItsFileOnly()
    {
        using var project = Project(
            ("tests/a.neb", "test(\"first\", function(): nil end)\nerror(\"module level\")\n"),
            ("tests/b.neb", "test(\"second\", function(): nil end)\n"));

        var (exitCode, output, _) = project.Run("test");

        Assert.Equal(1, exitCode);
        Assert.Contains("tests/a.neb:3: module level", output);
        Assert.Contains("✓ second", output);
        Assert.Contains("✗ 1 failed, 2 passed (3 total)", output);
        Assert.Contains("  • error outside of a test\n    tests/a.neb", output.ReplaceLineEndings("\n"));
        Assert.Empty(project.LeftBehind());
    }

    [Theory]
    [InlineData("os.exit(0)")]
    [InlineData("pcall(os.exit, 0)")]
    [InlineData("coroutine.wrap(function(): nil pcall(os.exit) end)()")]
    public void EndingTheProcessFailsTheTest(string statement)
    {
        var (exitCode, output, _) = RunTests($"test(\"ends\", function(): nil {statement} end)\ntest(\"next\", function(): nil end)\n");

        Assert.Equal(1, exitCode);
        Assert.Contains("which would have ended the test run", output);
        Assert.Contains("✗ 1 failed, 1 passed", output);
    }

    [Fact]
    public void AFailingHookIsReportedWithItsError()
    {
        var (exitCode, output, _) = RunTests("""
            afterEach(function(): nil print("outer after") end)
            describe("group", function(): nil
                beforeEach(function(): nil error("before broke") end)
                beforeEach(function(): nil print("second before") end)
                afterEach(function(): nil print("inner after") end)
                afterEach(function(): nil error("after broke") end)
                test("body", function(): nil print("body ran") end)
            end)
            """);

        Assert.Equal(1, exitCode);
        Assert.Contains("tests/sample.neb:4: before broke", output);
        Assert.Contains("tests/sample.neb:7: after broke", output);
        Assert.DoesNotContain("body ran", output);
        Assert.DoesNotContain("second before", output);
        Assert.True(IndexOf(output, "inner after") < IndexOf(output, "outer after"));
    }

    [Fact]
    public void HooksEndWithTheirFile()
    {
        using var project = Project(
            ("tests/a.neb", "beforeEach(function(): nil error(\"only here\") end)\n"),
            ("tests/b.neb", "test(\"b\", function(): nil end)\n"));

        Assert.Equal(0, project.Run("test").ExitCode);
    }

    [Theory]
    [InlineData("expect(0/0):toBeNear(1)", "expected nan to be within")]
    [InlineData("expect(1):toBeNear(0/0)", "of nan")]
    [InlineData("expect({ 1, { a = \"x\" } }):toEqual({ 1, { a = \"y\" } })", "expected { 1, { a = \"x\" } } to equal { 1, { a = \"y\" } }, they differ at 2")]
    [InlineData("local a: any = { n = 1 } a.s = a local b: any = { n = 2 } b.s = b expect(a):toEqual(b)", "expected { n = 1, s = <contains itself> } to equal")]
    [InlineData("expect(function(): nil error(new Problem(\"boom\")) end):toThrow(\"bang\")", "expected error to contain \"bang\", got \"Problem: boom\"")]
    [InlineData("error(new Problem(\"boom\"))", "Problem: boom")]
    public void AFailureSaysWhatIsWrong(string statement, string expected)
    {
        var (exitCode, output, _) = RunTests($"""
            class Problem
                message: string
                constructor(message: string)
                    self.message = message
                end
            end
            test("fails", function(): nil {statement} end)
            """);

        Assert.Equal(1, exitCode);
        Assert.Contains(expected, output);
        Assert.DoesNotContain("in function 'xpcall'", output);
    }

    [Fact]
    public void TablesContainingThemselvesAndErrorObjectsAreCompared()
    {
        var (exitCode, output, _) = RunTests("""
            class Problem
                message: string
                constructor(message: string)
                    self.message = message
                end
            end
            test("cycle", function(): nil
                local a: any = { n = 1 }
                a.s = a
                local b: any = { n = 1 }
                b.s = b
                expect(a):toEqual(b)
            end)
            test("object", function(): nil expect(function(): nil error(new Problem("boom")) end):toThrow("boom") end)
            """);

        Assert.True(exitCode == 0, output);
    }

    [Fact]
    public void ObjectsWithAnIndexOperatorAreComparedByTheirFields()
    {
        var (exitCode, output, _) = RunTests("""
            class Row
                cells: number[]
                constructor(cells: number[]) self.cells = cells end
                operator [](k: number): number return self.cells[k + 1] end
            end
            test("equal", function(): nil expect(new Row({ 1 })):toEqual(new Row({ 1 })) end)
            test("different", function(): nil expect(new Row({ 1 })):toNotEqual(new Row({ 2 })) end)
            """);

        Assert.True(exitCode == 0, output);
    }

    private const string Filtered = """
        describe("math", function(): nil
            test("addition", function(): nil end)
            skip("division", function(): nil end)
        end)
        describe("text", function(): nil
            test("upper", function(): nil end)
        end)
        """;

    [Theory]
    [InlineData("math > addition", 0, "✓ all 1 test(s) passed\n")]
    [InlineData("math", 0, "✓ all 1 test(s) passed (1 skipped)")]
    [InlineData("division", 0, "○ no test was run (1 skipped)")]
    [InlineData("nothing", 1, "✗ no test matches \"nothing\"")]
    public void AFilterSelectsTests(string filter, int expectedExitCode, string summary)
    {
        var (exitCode, output, _) = RunTests(Filtered, filter);

        Assert.Equal(expectedExitCode, exitCode);
        Assert.Contains(summary, output.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("text", output);
    }

    [Fact]
    public void AnUnknownFlagIsAnError()
    {
        var (exitCode, _, error) = RunTests(Filtered, "-x");

        Assert.Equal(1, exitCode);
        Assert.Contains("unknown flag '-x'", error);
    }

    [Fact]
    public void FilesWithoutTestsDoNotPass()
    {
        var (exitCode, output, _) = RunTests("local unused = 1\n");

        Assert.Equal(1, exitCode);
        Assert.Contains("the test files contain no tests", output);
    }
}
