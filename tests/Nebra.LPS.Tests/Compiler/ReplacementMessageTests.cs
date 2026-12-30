using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The messages where something a declaration fixes is assigned, and where a function does not fit the field it is written into.</summary>
public sealed class ReplacementMessageTests
{
    private const string Types = "enum Color\n    Red\nend\nclass Box\n    size: number = 1\n    static function make(): number return 1 end\nend\nlocal handlers: { run: (number) -> number } = { run = function(count) return count end }\n";

    private static Diagnostic Only(string source) => Assert.Single(ProjectBuild.Run(null, ("src/main.neb", Types + source)).Compiler.Diagnostics.Diagnostics);

    [Theory]
    [InlineData("Color = nil\n", "the enum 'Color'")]
    [InlineData("Color.Red++\n", "'Color.Red'")]
    [InlineData("Color[\"Blue\"] = 1\n", "'Color.Blue'")]
    [InlineData("Color[tostring(1)] = 1\n", "an entry of 'Color'")]
    [InlineData("function Color:name() end\n", "'Color:name'")]
    public void AnEnumCannotBeAssigned(string source, string place)
    {
        var error = Only(source);

        Assert.Equal(DiagnosticCode.ErrAssignToEnum, error.Code);
        Assert.Equal($"cannot assign to {place}: an enum keeps the members it is declared with, whose values are constants", error.Message);
        Assert.Equal("use a table for values that change", error.Help);
    }

    [Theory]
    [InlineData("Box[\"make\"] = nil\n", "'Box.make'")]
    [InlineData("Box++\n", "the class 'Box'")]
    public void AClassCannotBeReplacedInAnyForm(string source, string place)
    {
        var error = Only(source);

        Assert.Equal(DiagnosticCode.ErrAssignToClass, error.Code);
        Assert.StartsWith($"cannot assign to {place}:", error.Message);
    }

    [Theory]
    [InlineData("function handlers.run(text: string): string return text end\n", DiagnosticCode.ErrTypeMismatch, "expected '(number) -> number', but got '(string) -> string'")]
    [InlineData("function handlers:run(count: string): number return 1 end\n", DiagnosticCode.ErrTypeMismatch, "expected '(number) -> number', but got '(string) -> number'")]
    [InlineData("function handlers.stop() end\n", DiagnosticCode.ErrNoSuchKey, "'{ run: (number) -> number }' has no field 'stop'")]
    [InlineData("local box = new Box()\nfunction box:grow() end\n", DiagnosticCode.ErrNoSuchField, "type 'Box' has no field 'grow'")]
    public void AFunctionHasToFitTheFieldItIsWrittenInto(string source, DiagnosticCode code, string message)
    {
        var error = Only(source);

        Assert.Equal(code, error.Code);
        Assert.Equal(message, error.Message);
    }
}
