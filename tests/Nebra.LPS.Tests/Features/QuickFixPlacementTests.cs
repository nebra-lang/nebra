using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;
using DiagnosticSeverity = OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity;

namespace Nebra.LPS.Tests.Features;

/// <summary>A quick fix writes its word where the grammar has a place for it, whatever other words stand there.</summary>
public sealed class QuickFixPlacementTests
{
    private const string Main = "src/main.neb";
    private const string Config = "name = \"lps-test\"\nsource = \"src\"\noutput = \"out\"\nannotations = [\"annotations\"]\n\n[rules]\nimmutable_default = true\n";
    private const string Note = "annotations/Note.neb";
    private const string NoteSource = """
        export local annotation = {
            targets = { "Class", "ClassMethod", "Local", "LocalFunction" },
            params = { text = { type = "string", required = false } }
        }
        export function apply(target, args)
            return target
        end
        """;

    [Theory]
    [InlineData("function speak()", "override function speak()")]
    [InlineData("async function speak()", "override async function speak()")]
    [InlineData("protected function speak()", "protected override function speak()")]
    [InlineData("protected async function speak()", "protected override async function speak()")]
    [InlineData("static function speak()", "static override function speak()")]
    [InlineData("static async function speak()", "static override async function speak()")]
    [InlineData("protected static async function speak()", "protected static override async function speak()")]
    [InlineData("@Note function speak()", "@Note override function speak()")]
    [InlineData("@Note(\"async function\") async function speak()", "@Note(\"async function\") override async function speak()")]
    [InlineData("@Note(text = (\"function\")) @Note\n    protected async function speak()", "@Note(text = (\"function\")) @Note\n    protected override async function speak()")]
    [InlineData("--- A function.\n    async function speak()", "--- A function.\n    override async function speak()")]
    [InlineData("protected --[[ the function ]] async function speak()", "protected --[[ the function ]] override async function speak()")]
    public async Task OverrideOfAMethod(string method, string expected)
    {
        var inherited = method[..method.LastIndexOf("function", StringComparison.Ordinal)].Split('\n')[^1];
        if (inherited.Contains('@')) inherited = inherited.Contains("async f") ? "async " : "";
        inherited = inherited.Replace("--[[ the function ]] ", "");
        var program = $"class Animal\n    {inherited.TrimStart()}function speak(): string return \"...\" end\nend\nclass Cat extends Animal\n    {{0}}: string return \"meow\" end\nend\n";

        await FixesAsync(program.Replace("{0}", method), DiagnosticCode.WarnMissingShadowOverride, "Mark the method 'override'", program.Replace("{0}", expected));
    }

    [Theory]
    [InlineData("override function speak()", "function speak()")]
    [InlineData("override async function speak()", "async function speak()")]
    [InlineData("protected static override async function speak()", "protected static async function speak()")]
    [InlineData("override  function speak()", "function speak()")]
    [InlineData("override\n    function speak()", "function speak()")]
    [InlineData("override --[[ why ]] function speak()", "--[[ why ]] function speak()")]
    [InlineData("@Note(\"override \") override function speak()", "@Note(\"override \") function speak()")]
    [InlineData("override get speak()", "get speak()")]
    public Task AnOverrideOfNothing(string member, string expected)
    {
        const string program = "class Cat\n    {0}: string return \"meow\" end\nend\n";
        return FixesAsync(program.Replace("{0}", member), DiagnosticCode.ErrOverrideNoParent, "Remove 'override'", program.Replace("{0}", expected));
    }

    [Theory]
    [InlineData("class Shape", "abstract class Shape")]
    [InlineData("export class Shape", "export abstract class Shape")]
    [InlineData("@Note(\"class\") class Shape", "@Note(\"class\") abstract class Shape")]
    [InlineData("@Note(\"class\") export class Shape", "@Note(\"class\") export abstract class Shape")]
    [InlineData("--- A class.\nclass Shape", "--- A class.\nabstract class Shape")]
    public Task AnAbstractMethod(string declaration, string expected)
    {
        const string program = "{0}\n    protected abstract async function area(): number\nend\n";
        return FixesAsync(program.Replace("{0}", declaration), DiagnosticCode.ErrAbstractInNonAbstractClass, "Make 'Shape' abstract", program.Replace("{0}", expected));
    }

    [Fact]
    public async Task AnAbstractMethodOfASealedClass()
    {
        await using var session = await LspSession.StartAsync((Main, "sealed class Shape\n    abstract function area(): number\nend\n"));
        var diagnostics = await session.OpenAsync(Main);

        Assert.DoesNotContain(await session.CodeActionsAsync(Main, diagnostics), action => action.Title.Contains("abstract"));
    }

    [Theory]
    [InlineData("local total = 0", "local mut total = 0")]
    [InlineData("local total: number, other = 0, 1", "local mut total: number, other = 0, 1")]
    [InlineData("export local total = 0", "export local mut total = 0")]
    [InlineData("@Note(\"local\") local total = 0", "@Note(\"local\") local mut total = 0")]
    [InlineData("@Note(\"local\") export local total = 0", "@Note(\"local\") export local mut total = 0")]
    [InlineData("--- A local.\nlocal --[[ local ]] total = 0", "--- A local.\nlocal mut --[[ local ]] total = 0")]
    public Task AnAssignment(string declaration, string expected)
    {
        const string program = "{0}\ntotal = 1\nprint(total)\n";
        return FixesAsync(program.Replace("{0}", declaration), DiagnosticCode.ErrAssignToImmutable, "Make 'total' mutable", program.Replace("{0}", expected));
    }

    [Theory]
    [InlineData("local function helper(): number return 1 end", "export local function helper(): number return 1 end")]
    [InlineData("local async function helper(): number return 1 end", "export local async function helper(): number return 1 end")]
    [InlineData("--- Helps.\nfunction helper(): number return 1 end", "--- Helps.\nexport function helper(): number return 1 end")]
    [InlineData("async function helper(): number return 1 end", "export async function helper(): number return 1 end")]
    [InlineData("@Note(\"x\") local function helper(): number return 1 end", "@Note(\"x\") export local function helper(): number return 1 end")]
    [InlineData("@Note\nlocal mut helper = 1", "@Note\nexport local mut helper = 1")]
    [InlineData("abstract class helper end", "export abstract class helper end")]
    [InlineData("sealed class helper end", "export sealed class helper end")]
    [InlineData("enum helper First end", "export enum helper First end")]
    [InlineData("contract helper x: number end", "export contract helper x: number end")]
    public async Task ANameThatIsNotExported(string declaration, string expected)
    {
        const string library = "src/lib.neb";
        await using var session = await LspSession.StartAsync(("nebra.toml", Config), (Note, NoteSource), (library, declaration + "\n"), (Main, "import { helper } from \"lib\"\nlocal use: any = helper\nprint(use)\n"));
        var diagnostics = await session.OpenAsync(Main);
        var diagnostic = Assert.Single(diagnostics, candidate => IsOf(candidate, DiagnosticCode.ErrSymbolNotExported));

        var fix = Assert.Single(await session.CodeActionsAsync(Main, [diagnostic]), action => action.Title == "Export 'helper' from 'lib'");
        Assert.Equal(expected + "\n", session.Apply(fix.Edit)[library]);
    }

    private static async Task FixesAsync(string source, DiagnosticCode code, string title, string expected)
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config), (Note, NoteSource), (Main, source));
        var diagnostic = Assert.Single(await session.OpenAsync(Main), candidate => IsOf(candidate, code));
        var fix = Assert.Single(await session.CodeActionsAsync(Main, [diagnostic]), action => action.Title == title);

        var changed = session.Apply(fix.Edit)[Main];
        Assert.Equal(expected, changed);
        Assert.DoesNotContain(await session.ChangeAsync(Main, changed, 2), candidate => candidate.Severity == DiagnosticSeverity.Error || IsOf(candidate, code));
    }

    private static bool IsOf(OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic diagnostic, DiagnosticCode code) => DiagnosticCodes.Parse(diagnostic.Code?.String) == code;
}
