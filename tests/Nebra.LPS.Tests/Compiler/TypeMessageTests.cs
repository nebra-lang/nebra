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
    public void InstanceofNamesTheTypeItCannotTest()
    {
        var error = Only("local a: any = 1\nprint(a instanceof number)\n");

        Assert.Equal("'instanceof' requires a class or interface type, but got 'number'", error.Message);
        Assert.Equal("test for other types with 'is number'", error.Help);
    }

    [Theory]
    [InlineData("print(counter:create())\n", "type 'Counter' has no method 'create'", "'create' is static, call it as 'Counter.create()'")]
    [InlineData("print(counter:setp())\n", "type 'Counter' has no method 'setp'", "check the method name for a typo, or add it to 'Counter' with an 'extend Counter ... end' block")]
    [InlineData("print(Counter.step(), counter)\n", "'step' is a method of the objects of 'Counter', not of the class", "call it on an object, as in 'object:step()', or declare it 'static function step()'")]
    public void AWrongCallOfAMethodIsExplained(string source, string message, string help)
    {
        var error = Only(Counter + source);

        Assert.Equal(message, error.Message);
        Assert.Equal(help, error.Help);
    }
}
