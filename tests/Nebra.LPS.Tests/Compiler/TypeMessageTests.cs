using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The messages, notes and help texts about types, and that one mistake is reported once.</summary>
public sealed class TypeMessageTests
{
    private const string Counter = "class Counter\n    count: number = 0\n    function step(): number return 1 end\n    static function create(): Counter return new Counter() end\nend\nlocal counter = new Counter()\n";

    private static Diagnostic Only(string source) => Assert.Single(ProjectBuild.Run(null, ("src/main.neb", source)).Compiler.Diagnostics.Diagnostics);

    [Theory]
    [InlineData("local a = new Undefined()\nprint(a)\n", DiagnosticCode.ErrUndeclaredSymbol)]
    [InlineData("local a: any = 1\nprint(a instanceof Undefined)\n", DiagnosticCode.ErrUndeclaredSymbol)]
    [InlineData("local a: any = 1\nprint(a instanceof number)\n", DiagnosticCode.ErrInstanceOfNonClass)]
    [InlineData("await 5\n", DiagnosticCode.ErrAwaitNonCallable)]
    public void AMistakeIsReportedOnce(string source, DiagnosticCode code) => Assert.Equal(code, Only(source).Code);

    [Fact]
    public void ATypeIsQuotedAsItIsWritten() =>
        Assert.Contains("'(x: number, b: string) -> nil'", Only("local a: any = 1\nprint(a instanceof (x: number, b: string) -> nil)\n").Message);

    [Theory]
    [InlineData("print(#5)\n", "expected 'string' or 'table', but got 'number'", "`#` gives the length of a string or a table")]
    [InlineData("print(\"a\" .. true)\n", "expected 'number' or 'string', but got 'boolean'", "only strings and numbers can be joined; turn the value into text with `tostring(...)`")]
    [InlineData("local a: number | string = 1\nprint(a < 2)\n", "expected 'number' or 'string', but got 'number | string'", "`<`, `>`, `<=` and `>=` compare two numbers or two strings; find out first which one the value is")]
    [InlineData("contract Rules\n    @range(1, 5)\n    x: string\nend\n", "@range cannot be used on a field of type 'string'", null)]
    [InlineData("local s: { x: number, x: number } = { x = 1 }\nprint(s)\n", "'x' is already a member of this type", null)]
    [InlineData("interface Twice\n    x: number\n    x: number\nend\n", "'x' is already a member of 'Twice'", null)]
    [InlineData("print(math.round(1.5))\n", "'MathLib' has no member 'round'", "check the name for a typo; what the declarations leave out is added with `declare interface MathLib ... end`")]
    [InlineData("interface Named\n    name: string\nend\nlocal n: Named = { name = \"a\" }\nprint(n.nam)\n", "'Named' has no member 'nam'", "check the name for a typo")]
    public void AMessageNamesTheTypesAsTheyAreWritten(string source, string message, string? help)
    {
        var error = Only(source);

        Assert.Equal(message, error.Message);
        Assert.Equal(help, error.Help);
    }

    [Theory]
    [InlineData("local size: number = 5\nprint(match size case 0 then 1 case n when n > 1 then n case _ then 2 end)\n", "write `case n: number` to give the matched value this name")]
    [InlineData("local size: any = 5\nmatch size\n    case found then print(found)\nend\n", "write `case found: any` to give the matched value this name")]
    public void ANameInAPatternThatWasMeantToBindIsExplained(string source, string help)
    {
        var error = Only(source);

        Assert.Equal(DiagnosticCode.ErrUndeclaredSymbol, error.Code);
        Assert.Equal(help, error.Help);
    }

    [Fact]
    public void InstanceofNamesTheTypeItCannotTest()
    {
        var error = Only("local a: any = 1\nprint(a instanceof number)\n");

        Assert.Equal("'instanceof' requires a class or interface type, but got 'number'", error.Message);
        Assert.Equal("test for other types with 'is number'", error.Help);
    }

    [Theory]
    [InlineData("print(counter:create())\n", "'create' of 'Counter' is declared with 'static' and receives no 'self', so it is called with '.'", "write 'counter.create(...)'")]
    [InlineData("print(counter:setp())\n", "type 'Counter' has no method 'setp'", "check the method name for a typo, or add it to 'Counter' with an 'extend Counter ... end' block")]
    [InlineData("print(Counter.step(), counter)\n", "'step' is a method of the objects of 'Counter', not of the class", "call it on an object, as in 'object:step()', or declare it 'static function step()'")]
    public void AWrongCallOfAMethodIsExplained(string source, string message, string help)
    {
        var error = Only(Counter + source);

        Assert.Equal(message, error.Message);
        Assert.Equal(help, error.Help);
    }

    [Theory]
    [InlineData("local place: Point = { x = 1 }\nprint(place)\n", "it has no 'y', 'show'")]
    [InlineData("local place = { x = 1, y = \"2\", show = print }\nlocal point: Point = place\nprint(point)\n", "its 'y' is a 'string', not a 'number'")]
    [InlineData("local place: Point = { x = 1, y = \"2\", show = print }\nprint(place)\n", "'y' is a field of 'Point'")]
    [InlineData("local function take(first: string): nil end\ntake(5)\n", "it is given to the parameter 'first'")]
    [InlineData("contract Options\n    title: string\nend\nlocal options: Options = { title = \"a\", siz = 1, big = 2 }\nprint(options)\n", "'Options' has no 'siz', 'big'")]
    [InlineData("contract Options\n    title: string\nend\nlocal options: Options = { titel = \"a\" }\nprint(options)\n", "it has no 'title', and 'Options' has no 'titel'")]
    public void ANoteTellsWhichPartDoesNotFit(string source, string note)
    {
        var error = Only("interface Point\n    x: number\n    y: number\n    label: string?\n    method show(): nil\nend\n" + source);

        Assert.Equal(DiagnosticCode.ErrTypeMismatch, error.Code);
        Assert.Equal([note], error.Notes);
    }

    [Fact]
    public void AParameterWithoutANameIsNotMentioned()
    {
        Assert.Empty(Only("local call: (string) -> nil = print\ncall(5)\n").Notes);
    }

    [Theory]
    [InlineData("local name = \"x\"\nprint(name.length)\n", "type 'string' has no field 'length'", "write '#' in front of the string for its length")]
    [InlineData("local size: number = 1\nif size == \"x\" then print(1) end\n", "this comparison is always false: a value of type 'number' never equals one of type '\"x\"'", "check the spelling of the value, or widen the type it is compared with")]
    [InlineData("for item in { 1, 2 } do print(item) end\n", "cannot loop over a value of type 'number[]'", "loop over 'ipairs(...)' of the list, as in 'for index, value in ipairs(list) do'")]
    [InlineData("local function show(a: number): nil end\nlocal function show(a: string): nil end\nshow(true)\n", "no overload of 'show' takes the arguments (boolean)", "its overloads take: (number), (string)")]
    public void AMistakeComesWithAdvice(string source, string message, string help)
    {
        var diagnostic = Only(source);

        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(help, diagnostic.Help);
    }

    [Fact]
    public void AValueThatMayBeNilIsExplained()
    {
        var error = Assert.Single(ProjectBuild.Run(config => config.Rules.StrictNil = true, ("src/main.neb", "local name: string? = nil\nname = tostring(1) as string?\nprint(name:upper())\n")).Errors);

        Assert.Equal(DiagnosticCode.ErrPossiblyNil, error.Code);
        Assert.Equal("Expression of type 'string | nil' is possibly nil", error.Message);
        Assert.Equal("check for nil first", error.Help);
    }
}
