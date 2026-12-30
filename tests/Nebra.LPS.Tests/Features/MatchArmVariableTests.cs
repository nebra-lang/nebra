using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>The variables of the arms of a <c>match</c>, which are each their own although they often share a name.</summary>
public sealed class MatchArmVariableTests
{
    private const string Statement = """
        local value: any = 1
        match value
            case {|first|}found: string then print({|firstUse|}found)
            case {|second|}found: number when {|guard|}found > 0 then print({|secondUse|}found)
            case {|other|}found: any then print({|otherUse|}found)
        end
        """;

    private const string Expression = """
        local value: any = 1
        print(match value
            case {|first|}found: string then {|firstUse|}found
            case {|second|}found: number when {|guard|}found > 0 then `{{|secondUse|}found}`
            case {|other|}found: any then {|otherUse|}found
        end)
        """;

    [Theory]
    [InlineData(Statement, "firstUse", "first")]
    [InlineData(Statement, "guard", "second")]
    [InlineData(Statement, "secondUse", "second")]
    [InlineData(Statement, "otherUse", "other")]
    [InlineData(Expression, "firstUse", "first")]
    [InlineData(Expression, "guard", "second")]
    [InlineData(Expression, "secondUse", "second")]
    [InlineData(Expression, "otherUse", "other")]
    public async Task TheDefinitionIsInTheSameArm(string program, string use, string declaration)
    {
        await using var session = await StartAsync(program);

        Assert.Equal([session.Location(declaration)], await session.DefinitionAsync(use));
    }

    [Theory]
    [InlineData(Statement)]
    [InlineData(Expression)]
    public async Task OnlyTheArmIsReferredToMarkedAndRenamed(string program)
    {
        await using var session = await StartAsync(program);
        var arms = (string[][])[["first", "firstUse"], ["second", "guard", "secondUse"], ["other", "otherUse"]];

        foreach (var arm in arms)
        {
            var expected = arm.Select(session.Location).ToList();
            foreach (var marker in arm)
            {
                Assert.Equal(expected, await session.ReferencesAsync(marker, includeDeclaration: true));
                Assert.Equal(expected, (await session.HighlightsAsync(marker)).Select(highlight => highlight.Location));
                Assert.Equal(expected, await session.RenameAsync(marker, "renamed"));
            }

            Assert.Equal(expected.Skip(1), await session.DefinitionAsync(arm[0]));
        }
    }

    [Fact]
    public async Task ARenameIntoTheNameOfAnotherArmIsFine()
    {
        await using var session = await StartAsync("local value: any = 1\nmatch value\n    case {|text|}text: string then print({|use|}text)\n    case number: number then print(number)\nend\n");

        Assert.Equal([session.Location("text"), session.Location("use")], await session.RenameAsync("use", "number"));
    }

    private static async Task<LspSession> StartAsync(string program)
    {
        var session = await LspSession.StartAsync(("src/main.neb", program));
        Assert.Empty(await session.OpenAsync("src/main.neb"));
        return session;
    }
}
