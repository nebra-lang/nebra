using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>Extension members of values whose type is not the extended one but fits it.</summary>
public sealed class ExtensionReceiverTests
{
    private const string Program =
        """
        extend "left" | "right"
            function {|turned|}turned(): string return self == "left" and "right" or "left" end
        end
        extend string
            function turned(): string return "text" end
        end
        extend { x: number }
            function {|double|}double(): number return self.x * 2 end
        end
        extend table
            function double(): string return "table" end
        end
        local function show<S extends "left" | "right">(side: "left" | "right", bounded: S, point: { x: number, y: number })
            print(side:{|sideUse|}turned(), bounded:{|boundedUse|}turned(), point:{|pointUse|}double())
            local later = {|cursor|}
        end
        """;

    private static async Task<LspSession> OpenAsync(string cursor = "side")
    {
        var session = await LspSession.StartAsync(("src/main.neb", Program.Replace("{|cursor|}", cursor + "{|cursor|}")));
        await session.OpenAsync("src/main.neb");
        return session;
    }

    [Theory]
    [InlineData("sideUse", "turned", "function \"left\" | \"right\":turned(): string")]
    [InlineData("boundedUse", "turned", "function \"left\" | \"right\":turned(): string")]
    [InlineData("pointUse", "double", "function { x: number }:double(): number")]
    public async Task AUseLeadsToTheMostSpecificExtension(string use, string declaration, string hover)
    {
        await using var session = await OpenAsync();

        Assert.Equal([session.Location(declaration)], await session.DefinitionAsync(use));
        Assert.Contains(hover, await session.HoverAsync(use));
    }

    [Theory]
    [InlineData("side:", "turned")]
    [InlineData("bounded:", "turned")]
    [InlineData("point:", "double")]
    public async Task CompletionOffersTheExtensionsAValueFits(string code, string expected)
    {
        await using var session = await OpenAsync(code);

        Assert.Single(await session.CompletionLabelsAsync("cursor"), label => label == expected);
    }
}
