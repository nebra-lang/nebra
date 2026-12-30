using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What a loop over a value that cannot be iterated tells.</summary>
public sealed class LoopTypingTests
{
    [Theory]
    [InlineData("local list = { 1, 2 }\nfor value in list do print(value) end\n", "number[]", "ipairs(list)")]
    [InlineData("local ages: { [string]: number } = {}\nfor name in ages do print(name) end\n", "{ [string]: number }", "pairs(table)")]
    [InlineData("local count = 3\nfor i in count do print(i) end\n", "number", "1..count")]
    [InlineData("for character in \"text\" do print(character) end\n", "string", "iterator()")]
    public void TheHelpTellsWhatToLoopOver(string source, string type, string help)
    {
        var error = Assert.Single(ProjectBuild.Run(null, ("src/main.neb", source)).Errors);

        Assert.Equal(DiagnosticCode.ErrNotIterable, error.Code);
        Assert.Equal($"cannot loop over a value of type '{type}'", error.Message);
        Assert.Contains(help, error.Help);
    }
}
