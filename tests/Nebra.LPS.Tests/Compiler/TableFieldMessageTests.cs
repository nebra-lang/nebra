using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What the messages about fields and elements of tables tell.</summary>
public sealed class TableFieldMessageTests
{
    private static Diagnostic Error(string main) => Assert.Single(ProjectBuild.Run(config => config.Target = LuaVersion.Lua54, ("src/main.neb", main)).Errors);

    [Theory]
    [InlineData("list.push(3)", "push", "add an element with 'table.insert(list, value)'")]
    [InlineData("print(list.length)", "length", "write '#' in front of the list for its length")]
    [InlineData("print(list[\"n\"])", "n", "write '#' in front of the list for its length")]
    [InlineData("list.first = 5", "first", "a list has elements under numbers only; for one with fields leave out the type of the variable that creates it")]
    public void AFieldOfAListTellsWhatToWriteInstead(string statement, string field, string help)
    {
        var error = Error($"local list: number[] = {{ 1, 2 }}\n{statement}\n");

        Assert.Equal(DiagnosticCode.ErrNoSuchField, error.Code);
        Assert.Equal($"type 'number[]' has no field '{field}'", error.Message);
        Assert.Equal(help, error.Help);
    }

    [Fact]
    public void AnElementOfAnAnnotatedTableTellsTheWayOut()
    {
        var error = Error("local stack: { top: number } = { top = 0 }\nstack[1] = \"a\"\n");

        Assert.Equal(DiagnosticCode.ErrTypeNotIndexable, error.Code);
        Assert.Contains("keep them in a field, as in 'items: string[]'", error.Help);
    }

    [Fact]
    public void ElementsAreShownBesideTheFields()
    {
        Assert.Equal("expected 'string', but got '{ top: number, [any]: any }'",
            Error("local stack = { top = 0 }\nstack[1] = \"a\"\nlocal text: string = stack\nprint(text)\n").Message);
        Assert.Equal("expected 'string', but got '{ first: number, [number]: number }'",
            Error("local list = { 1, 2 }\nlist.first = 1\nlocal text: string = list\nprint(text)\n").Message);
        Assert.Equal("expected 'string', but got '{ n: number, [any]: any }'", Error("local text: string = table.pack(1, 2)\nprint(text)\n").Message);
    }
}
