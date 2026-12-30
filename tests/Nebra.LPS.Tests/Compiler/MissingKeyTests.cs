using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>A key that a table type does not have is explained with the ones it has.</summary>
public sealed class MissingKeyTests
{
    private const string NoFields = "it has no fields; a table that gets them later needs a type, such as 'local value: { name: string? } = {}'";

    [Theory]
    [InlineData("local t: { a: number, b: number } = { a = 1, b = 2 }\nprint(t.c)\n", "use one of its fields: 'a', 'b'")]
    [InlineData("local t: {} = {}\nprint(t.c)\n", NoFields)]
    [InlineData("local t: {} = {}\nprint(t[\"c\"])\n", NoFields)]
    public void TheHelpNamesTheFieldsThereAre(string source, string help)
    {
        var error = Assert.Single(ProjectBuild.Run(null, ("src/main.neb", source)).Errors);

        Assert.Equal((DiagnosticCode.ErrNoSuchKey, help), (error.Code, error.Help));
    }
}
