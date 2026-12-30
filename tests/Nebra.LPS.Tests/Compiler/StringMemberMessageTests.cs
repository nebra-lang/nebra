using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The messages and help texts where a string is indexed.</summary>
public sealed class StringMemberMessageTests
{
    private static Diagnostic Only(string source) => Assert.Single(ProjectBuild.Run(null, ("src/main.neb", "local text: string = \"abc\"\n" + source)).Compiler.Diagnostics.Diagnostics);

    [Theory]
    [InlineData("print(text[1])\n", "a string has no elements; 'text:sub(1, 1)' gives its first character")]
    [InlineData("print((\"abc\")[1])\n", "a string has no elements; 'text:sub(1, 1)' gives its first character")]
    [InlineData("text[1] = \"x\"\n", "a string cannot be changed; assign a new one to 'text'")]
    [InlineData("text.upper = nil\n", "a string cannot be changed; assign a new one to 'text'")]
    public void AStringHasNoElements(string source, string help)
    {
        var error = Only(source);

        Assert.Equal(DiagnosticCode.ErrTypeNotIndexable, error.Code);
        Assert.Equal(help, error.Help);
    }

    [Theory]
    [InlineData("print(text[\"nope\"])\n", "type 'string' has no field 'nope'", "check the name for a typo")]
    [InlineData("print(text[\"twice\"])\nextend string\n    get twice(): string return self .. self end\nend\n", "type 'string' has no field 'twice'", "'twice' belongs to an extension, which is only known by its name after '.' or ':'")]
    public void AnUnknownNameIsNoField(string source, string message, string help)
    {
        var error = Only(source);

        Assert.Equal(DiagnosticCode.ErrNoSuchField, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal(help, error.Help);
    }

    [Fact]
    public void AGetterOfAnExtensionCannotBeAssigned()
    {
        var error = Only("extend string\n    get twice(): string return self .. self end\nend\ntext.twice = \"x\"\n");

        Assert.Equal(DiagnosticCode.ErrWriteToReadonly, error.Code);
        Assert.Equal("Property 'twice' is read-only", error.Message);
    }
}
