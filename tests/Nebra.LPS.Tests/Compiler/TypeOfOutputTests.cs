namespace Nebra.LPS.Tests.Compiler;

/// <summary>The Lua <c>typeof</c> becomes where the type of its operand is known while compiling.</summary>
public sealed class TypeOfOutputTests
{
    private const string Types = "enum Color\n    Red\nend\nlocal function show(text: string, color: Color, items: string[]): nil\n";

    private static string Lua(string body, bool strictNil = false)
    {
        var build = ProjectBuild.Run(config => config.Rules.StrictNil = strictNil, ("src/main.neb", $"{Types}    {body}\nend\nshow(\"a\", Color.Red, {{}})\n"));
        Assert.Empty(build.Errors);
        return build.Lua("src/main.neb");
    }

    [Theory]
    [InlineData("print(typeof text)", "print(type(text))")]
    [InlineData("print(typeof color)", "print(color == nil and \"nil\" or \"Color\")")]
    [InlineData("print(typeof (text .. \"x\"))", "print(\"string\")")]
    [InlineData("print(typeof #text)", "print(\"number\")")]
    [InlineData("print(typeof Color.Red)", "print(\"Color\")")]
    [InlineData("print(typeof (text + true))", "print(\"string\")")]
    public void AValueThatMayBeNilIsAskedAtRuntime(string source, string expected) => Assert.Contains(expected, Lua(source));

    [Theory]
    [InlineData("print(typeof text)", "print(type(text))")]
    [InlineData("print(typeof color)", "print(color == nil and \"nil\" or \"Color\")")]
    [InlineData("print(typeof items[0])", "print(type(items[1]))")]
    [InlineData("print(typeof Color.Red)", "print(\"Color\")")]
    public void WithStrictNilAValueMayStillBeAMissingEntry(string source, string expected) => Assert.Contains(expected, Lua(source, strictNil: true));
}
