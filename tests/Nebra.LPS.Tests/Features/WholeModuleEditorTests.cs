using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>What the editor knows about the members of a module imported as a whole.</summary>
public sealed class WholeModuleEditorTests
{
    private const string Shapes = "export class {|class|}Circle\n    radius: number = 1\nend\n\nexport function {|function|}describe(value: number): string\n    return \"a\"\nend\n\nfunction hidden(): nil end\n";

    [Fact]
    public async Task TheExportsAreOfferedAndDescribed()
    {
        await using var session = await LspSession.StartAsync(("src/shapes.neb", Shapes),
            ("src/main.neb", "import * as shapes from \"shapes\"\nprint(shapes.{|cursor|})\nprint(shapes.{|use|}describe(1))\n"));

        await session.OpenAsync("src/main.neb");
        var labels = (await session.CompletionItemsAsync("cursor")).Select(item => item.Label).ToList();

        Assert.Contains("describe", labels);
        Assert.Contains("Circle", labels);
        Assert.DoesNotContain("hidden", labels);
        Assert.Contains("function describe(value: number): string", await session.HoverAsync("use"));
    }

    [Fact]
    public async Task AnExportLeadsToItsDeclaration()
    {
        await using var session = await LspSession.StartAsync(("src/shapes.neb", Shapes),
            ("src/main.neb", "import * as shapes from \"shapes\"\nprint(shapes.{|use|}describe(1))\n"));

        await session.OpenAsync("src/main.neb");

        var target = Assert.Single(await session.DefinitionAsync("use"));
        Assert.Equal(("src/shapes.neb", 4), (target.Path, target.Line));
    }
}
