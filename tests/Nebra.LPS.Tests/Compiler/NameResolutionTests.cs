using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What the messages about names say; what the names mean is covered by the programs under <c>test/programs/scopes</c>.</summary>
public sealed class NameResolutionTests
{
    private static Diagnostic Only(string source) => Assert.Single(ProjectBuild.Run(_ => { }, ("src/main.neb", source)).Errors);

    [Fact]
    public void ASecondDeclarationNamesTheLineOfTheFirst()
    {
        var error = Only("local value = 1\nprint(value)\nlocal value = 2\n");

        Assert.Equal(DiagnosticCode.ErrRedeclaration, error.Code);
        Assert.Equal("Symbol 'value' is already declared in this scope", error.Message);
        Assert.Equal("the first declaration is in line 1", error.Help);
        Assert.Equal((3, 7), (error.Span.StartLn, error.Span.StartCol));
    }

    [Fact]
    public void ALocalUsedTooEarlyIsPointedOut()
    {
        var error = Only("local function read(): number return value end\nlocal value = 1\nprint(read())\n");

        Assert.Equal(DiagnosticCode.ErrUndeclaredSymbol, error.Code);
        Assert.Equal("the local 'value' of line 2 can only be used after its declaration", error.Help);
    }

    [Fact]
    public void AJumpToAnUnknownLabelNamesTheLabel()
    {
        var error = Only("goto somewhere\n");

        Assert.Equal(DiagnosticCode.ErrUndeclaredSymbol, error.Code);
        Assert.Contains("::somewhere::", error.Message);
        Assert.Contains("same function", error.Help);
    }

    [Fact]
    public void ATypeOfAFunctionIsNotTheOneOfAnother()
    {
        var error = Only("""
            local function first()
                class Item
                    name: string = "a"
                end
                return new Item()
            end
            local function second()
                class Item
                    size: number = 1
                end
                local item: Item = first()
                return item
            end
            print(second())
            """);

        Assert.Equal((DiagnosticCode.ErrTypeMismatch, 11), (error.Code, error.Span.StartLn));
    }
}
