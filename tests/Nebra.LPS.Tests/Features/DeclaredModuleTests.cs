using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>What the editor knows about the modules a declaration file declares.</summary>
public sealed class DeclaredModuleTests
{
    private const string Declarations = """
        declare module "shop"
            export { Item as Product } from "shop/item"
            function open(): nil
            local class Ledger
            end
        end

        declare module "shop/item"
            class Item
                name: string
            end
        end

        """;

    [Fact]
    public async Task AnImportIsCompletedWithWhatTheModuleExports()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/shop/shop.d.neb", Declarations),
            ("src/main.neb", "import { {|cursor|} } from \"shop\"\n"));

        await session.OpenAsync("src/main.neb");
        var labels = await session.CompletionLabelsAsync("cursor");

        Assert.Contains("open", labels);
        Assert.Contains("Product", labels);
        Assert.DoesNotContain("Ledger", labels);
        Assert.DoesNotContain("Item", labels);
    }

    [Fact]
    public async Task AnImportedReExportLeadsToItsDeclaration()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/shop/shop.d.neb", Declarations),
            ("src/main.neb", "import { {|use|}Product } from \"shop\"\nlocal product: Product? = nil\nprint(product?.{|field|}name)\n"));

        Assert.Empty(await session.OpenAsync("src/main.neb"));

        Assert.Equal(8, Assert.Single(await session.DefinitionAsync("use")).Line);
        Assert.Equal(9, Assert.Single(await session.DefinitionAsync("field")).Line);
        Assert.Contains("Item", await session.HoverAsync("use"));
    }
}
