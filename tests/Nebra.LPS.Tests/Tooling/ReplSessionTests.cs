using Nebra.Configuration;
using Nebra.Repl;

namespace Nebra.LPS.Tests.Tooling;

public sealed class ReplSessionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("nebra-repl").FullName;
    private readonly List<string> _moduleErrors = [];
    private ReplSession? _session;

    public void Dispose()
    {
        _session?.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private ReplSession Session(Action<Config>? configure = null)
    {
        var config = new Config { ProjectRoot = _root };
        configure?.Invoke(config);
        return _session ??= new ReplSession(config, _root, _moduleErrors.Add);
    }

    private void Write(string name, string text)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Runs inputs that must succeed and returns the values of the last one.</summary>
    private string Values(params string[] inputs)
    {
        var values = "";
        foreach (var input in inputs)
        {
            var result = Session().Evaluate(input);
            Assert.True(result.Errors.Count == 0, input + "\n" + string.Join("\n", result.Errors));
            values = string.Join("\t", result.Values);
        }

        return values;
    }

    private string Error(string input) => string.Join("\n", Session().Evaluate(input).Errors);

    [Fact]
    public void ALaterInputCanAskForATypeOfABlock()
    {
        Assert.Equal("Inner\ttrue", Values("do class Inner end inner = new Inner() end", "reflect.typeOf(inner).name, reflect.create(reflect.typeOf(inner)) ~= nil"));
    }

    [Theory]
    [InlineData("2 + 2", "4")]
    [InlineData("1, 2, 3", "1\t2\t3")]
    [InlineData("nil, \"message\"", "nil\tmessage")]
    [InlineData("false", "false")]
    [InlineData("nil", "")]
    [InlineData("nil, nil", "")]
    [InlineData("\"äöü €\"", "äöü €")]
    [InlineData("return 1, 2", "1\t2")]
    [InlineData("-- comment", "")]
    [InlineData("local x = 5", "")]
    [InlineData("match 3 case 3 then \"three\" case 4 then \"four\" end", "three")]
    public void TheValuesOfAnInputAreShown(string input, string expected) => Assert.Equal(expected, Values(input));

    [Fact]
    public void GlobalsAndFunctionsPersist()
    {
        Assert.Equal("8", Values("x = 5", "function add(n: number): number return n + x end", "add(3)"));
        Assert.Equal("", Values("local y = 1", "y"));
    }

    [Fact]
    public void AClassPersistsWithItsType()
    {
        Assert.Equal("Rex", Values("class Dog\nname: string\nconstructor(name: string) self.name = name end\nend", "new Dog(\"Rex\").name"));
        Assert.Contains("E2012", Error("new Dog(\"Rex\").age"));
        Assert.Equal("true", Values("d = new Dog(\"Old\")", "d instanceof Dog"));
    }

    [Fact]
    public void AClassExtendsOneOfAnEarlierInput()
    {
        Values("class Animal\nfunction speak(): string return \"...\" end\nend",
            "class Dog extends Animal\noverride function speak(): string return super:speak() + \" woof\" end\nend");

        Assert.Equal("... woof\ttrue", Values("new Dog():speak(), new Dog() instanceof Animal"));
    }

    [Fact]
    public void EnumsInterfacesAndExtensionsPersist()
    {
        Assert.Equal("5", Values("enum Color\nRed\nGreen = 5\nend", "Color.Green"));
        Values("interface Point\nx: number\nend", "local p: Point = { x = 1 }");
        Assert.Contains("E2001", Error("local p: Point = { y = 1 }"));
        Assert.Equal("8", Values("extend number\nfunction double(): number return self * 2 end\nend", "(4):double()"));
    }

    [Fact]
    public void ADeclarationPersists()
    {
        Values("declare host: number", "declare function call(a: number): string");

        Assert.Contains("E2001", Error("local text: string = host"));
        Assert.Contains("E2001", Error("local result: number = call(1)"));
        Values("declare host: string", "local text: string = host");
    }

    [Fact]
    public void ALaterDeclarationReplacesAnEarlierOne()
    {
        Values("class Part\na: number = 1\nend", "class Whole\npart: Part = new Part()\nend", "class Part\nb: number = 2\nend");

        Assert.Equal("2\t1", Values("new Part().b, new Whole().part.a"));
        Assert.Equal("7", Values("function Part() return 7 end", "Part()"));
    }

    [Theory]
    [InlineData("function mark(): string return self .. \"1\" end", "function mark(): string return self .. \"2\" end", "(\"a\"):mark()", "a1", "a2")]
    [InlineData("get size(): number return 1 end", "get size(): number return 2 end", "(\"a\").size", "1", "2")]
    [InlineData("operator +(other: string): string return \"1\" end", "operator +(other: string): string return \"2\" end", "\"a\" + \"b\"", "1", "2")]
    [InlineData("operator -(): string return \"1\" end", "operator -(): string return \"2\" end", "-\"a\"", "1", "2")]
    public void ALaterExtensionMemberReplacesAnEarlierOne(string first, string second, string use, string before, string after)
    {
        Assert.Equal(before, Values($"extend string {first} end", use));
        Assert.Equal(after, Values($"extend string {second} end", use));
        Assert.Equal(before, Values($"extend string {first} end", use));
    }

    [Fact]
    public void AnExtensionMemberReplacesOneOfAnotherKind()
    {
        Values("extend string function size(): number return 1 end end", "extend string get size(): number return 2 end end");

        Assert.Equal("2", Values("(\"a\").size"));
        Assert.Contains("E2011", Error("(\"a\"):size()"));
    }

    [Fact]
    public void AnExtensionKeepsTheMembersItWasWrittenWith()
    {
        Values("extend string\nfunction wrap(): string return \"<\" .. self .. \">\" end\nfunction twice(): string return self:wrap():wrap() end\nend",
            "extend string function wrap(): string return \"[\" .. self .. \"]\" end end");

        Assert.Equal("[a]\t<<a>>", Values("(\"a\"):wrap(), (\"a\"):twice()"));
    }

    [Fact]
    public void AnExtensionOfAClassIsReplaced()
    {
        Values("class Pet name: string = \"p\" end", "extend Pet function call(): string return \"1\" .. self.name end end",
            "extend Pet function call(): string return \"2\" .. self.name end end");

        Assert.Equal("2p", Values("new Pet():call()"));
        Assert.Contains("E2011", string.Join("\n", Session().Evaluate("class Pet name: string = \"q\" end new Pet():call()").Errors));
    }

    [Fact]
    public void AnImportedExtensionComesBeforeOneOfAnEarlierInput()
    {
        Write("src/first.neb", "export extend string function mark(): string return \"first\" end end\n");
        Write("src/second.neb", "export extend string function mark(): string return \"second\" end end\n");
        Values("extend string function mark(): string return \"typed\" end end");

        Assert.Equal("first", Values("import \"first\"\nreturn (\"a\"):mark()"));
        Assert.Contains("E4065", Error("import \"first\"\nimport \"second\"\nreturn (\"a\"):mark()"));
        Assert.Equal("typed", Values("(\"a\"):mark()"));
    }

    [Fact]
    public void EveryKindOfDeclarationCanBeReplaced()
    {
        Values("enum Mode First = 1 end", "enum Mode Second = 2 end");
        Assert.Equal("2", Values("Mode.Second"));
        Assert.Contains("E4045", Error("Mode.First"));

        Values("interface Shape area: number end", "interface Shape side: string end");
        Values("class Square implements Shape side: string = \"s\" end");
        Assert.Equal("s", Values("new Square().side"));

        Values("function pick(value: number): string return \"number\" end\nfunction pick(value: string): string return \"string\" end");
        Assert.Equal("number\tstring", Values("pick(1), pick(\"a\")"));
        Assert.Equal("one", Values("function pick(value: number): string return \"one\" end", "pick(1)"));

        Values("class Base function name(): string return \"old\" end end", "class Child extends Base end", "class Base function name(): string return \"new\" end end");
        Assert.Equal("old\tnew", Values("new Child():name(), new Base():name()"));
        Assert.Equal("new", Values("class Child extends Base end", "new Child():name()"));

        Values("declare module \"natives\" function go(): number end", "declare module \"natives\" function go(): string end");
        Assert.Contains("E2001", Error("import { go } from \"natives\"\nlocal result: number = go()"));
    }

    [Fact]
    public void AFileCanBeLoadedAgainAfterItsDeclarationsWereUsed()
    {
        Write("shapes.neb", "class Shape\nsides: number = 1\nend\nextend string function mark(): string return \"1\" end end\n");
        var path = Path.Combine(_root, "shapes.neb");
        Assert.Empty(Session().Load(path).Errors);
        Values("class Child extends Shape end", "extend string function mark(): string return \"typed\" end end");
        Assert.Equal("typed\t1", Values("(\"a\"):mark(), new Child().sides"));

        Write("shapes.neb", "class Shape\nsides: number = \"text\"\nend\n");
        Assert.NotEmpty(Session().Load(path).Errors);
        Assert.Equal("typed\t1", Values("(\"a\"):mark(), new Shape().sides"));

        Write("shapes.neb", "class Shape\nsides: string = \"many\"\nend\nextend string function mark(): string return \"2\" end end\n");
        Assert.Empty(Session().Load(path).Errors);
        Assert.Equal("2\tmany\t1", Values("(\"a\"):mark(), new Shape().sides, new Child().sides"));

        Write("shapes.neb", "class Other end\n");
        Assert.Empty(Session().Load(path).Errors);
        Assert.Equal("typed\t1", Values("(\"a\"):mark(), new Child().sides"));
    }

    [Fact]
    public void AFunctionReachesAClassDeclaredAfterIt()
    {
        Assert.Equal("3", Values("function make() return Later.create().v end",
            "class Later\nv: number = 3\nstatic function create(): Later return new Later() end\nend", "make()"));
    }

    [Fact]
    public void AnInputThatFailsDeclaresNothing()
    {
        Assert.Contains("boom", Error("class Half\nend\nerror(\"boom\")"));
        Assert.Contains("Half", Error("local h: Half = nil"));
    }

    [Fact]
    public void ErrorsNameTheInputAndItsLine()
    {
        Assert.Equal("error: <input 1>:1: boom", Error("error(\"boom\")"));
        Assert.Equal("error: <input 2>:2: later", Error("local a = 1\nerror(\"later\")"));
        Values("function fail()\n\nerror(\"inside\")\nend");
        Assert.Equal("error: <input 3>:3: inside", Error("fail()"));
        Assert.Equal("error: (error object is a table value)", Error("error({ code = 1 })"));
        Assert.Equal("error: broken", Error("error({ message = \"broken\" })"));
    }

    [Fact]
    public void ACompileErrorQuotesTheInput()
    {
        var error = Error("local x: number = \"s\"");

        Assert.Contains("--> <input 1>:1:7", error);
        Assert.Contains("1 | local x: number = \"s\"", error);
        Assert.Contains("--> <input 2>:1:5", Error("x = = 5"));
    }

    [Fact]
    public void TheErrorOfAnExpressionIsTheOneOfTheExpression()
    {
        Values("class Dog\nend");

        Assert.Contains("E2012", Error("new Dog().age + 1"));
        Assert.DoesNotContain("E0001", Error("new Dog().age + 1"));
    }

    [Fact]
    public void ImportsLoadModulesOfTheProject()
    {
        Write("src/util.neb", "import { deep } from \"sub/deep\"\nexport class Vec\nx: number = 2\nend\nexport function all(): number return deep() end\n");
        Write("src/sub/deep.neb", "export function deep(): number return 100 end\n");
        Session(config => { config.Mangle.Enabled = true; config.Code.ImportStatement = "Package.Require(%s)"; });

        Assert.Equal("100\t2", Values("import { all, Vec } from \"util\" return all(), new Vec().x"));
        Assert.Equal("100", Values("require(\"util\").all()"));
        Assert.Contains("E3003", Error("import { nope } from \"util\""));
        Assert.Contains("E3001", Error("import { encode } from \"nothing\""));
    }

    [Fact]
    public void AModuleWithErrorsReportsThem()
    {
        Write("src/broken.neb", "export function f(): number return \"x\" end\n");

        Assert.Contains("broken.neb has errors", Error("require(\"broken\")"));
        Assert.Contains("E2001", Assert.Single(_moduleErrors));
    }

    [Fact]
    public void ALoadedFileSharesItsDeclarations()
    {
        Write("src/base.neb", "export class Base\nb: number = 1\nend\n");
        Write("scratch/helper.neb", "export function help(): string return \"helped\" end\n");
        Write("scratch/load.neb", "import { help } from \"./helper\"\nimport { Base } from \"base\"\nclass Child extends Base\nend\nfunction run(): string return help() end\nreturn Child\n");

        var result = Session().Load(Path.Combine(_root, "scratch/load.neb"));

        Assert.Empty(result.Errors);
        Assert.Equal("1\thelped", Values("new Child().b, run()"));

        Write("scratch/load.neb", "class Child\nc: number = 3\nend\n");
        Assert.Empty(Session().Load(Path.Combine(_root, "scratch/load.neb")).Errors);
        Assert.Equal("3", Values("new Child().c"));
    }

    [Fact]
    public void AnErrorInALoadedFileNamesTheFile()
    {
        Write("bad.neb", "local a = 1\nerror(\"boom\")\n");
        var path = Path.Combine(_root, "bad.neb");

        Assert.Equal([$"error: {path}:2: boom"], Session().Load(path).Errors);
    }

    [Fact]
    public void ResetForgetsEverything()
    {
        Values("x = 5", "class Dog\nend");
        Session().Reset();

        Assert.Equal("", Values("x"));
        Assert.Contains("Dog", Error("local d: Dog = nil"));
    }

    [Theory]
    [InlineData(LuaVersion.Lua51)]
    [InlineData(LuaVersion.LuaJIT)]
    public void InputsRunWhateverTheProjectTargets(LuaVersion target)
    {
        Session(config => { config.Target = target; config.TypesOnly = true; });

        Assert.Equal("3\t2\t1", Values("7 // 2, 6 & 3, table.unpack({ 1 })"));
    }

    [Fact]
    public void LoadTellsADirectoryFromAFileThatIsMissing()
    {
        var errors = new StringWriter();
        var input = new StringReader($":load {_root}\n:load {_root}/missing.neb\n");

        new ReplConsole(new Config { ProjectRoot = _root }, input.ReadLine, new StringWriter(), errors, useColor: false).Run();

        Assert.Contains($":load: '{_root}' is a directory, not a file", errors.ToString());
        Assert.Contains($":load: file not found: {_root}/missing.neb", errors.ToString());
    }

    [Fact]
    public void TheConsoleReadsInputsOverSeveralLinesAndCommands()
    {
        var output = new StringWriter();
        var errors = new StringWriter();
        var input = new StringReader("class Dog\nage: number = 3\nend\nnew Dog().age\nfunction f(\n:reset\n1 +\n2\n:nope\n:load\nif x then\n");

        new ReplConsole(new Config { ProjectRoot = _root }, input.ReadLine, output, errors, useColor: false).Run();

        Assert.Contains("nebra> ...> ...> nebra> 3", output.ToString());
        Assert.Contains("Input dropped.", output.ToString());
        Assert.Contains("nebra> ...> 3", output.ToString());
        Assert.Contains("Unknown REPL command: :nope", errors.ToString());
        Assert.Contains("Usage: :load", errors.ToString());
        Assert.Contains("E0001", errors.ToString());
        Assert.DoesNotContain("\e[", output.ToString());
    }
}
