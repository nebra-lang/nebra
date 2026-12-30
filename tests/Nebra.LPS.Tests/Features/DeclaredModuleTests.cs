using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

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

    private const string Package = """
        declare module "shop"
            export { Item as Product } from "shop/item"
            function open(): nil
            limit: number
            enum Mode
                Fast
            end
            local class Ledger
            end
        end

        declare module "shop/item"
            class Item
                name: string
            end
            interface Priced
                price: number
            end
        end

        """;

    [Theory]
    [InlineData("open", "shop", CompletionItemKind.Function)]
    [InlineData("limit", "shop", CompletionItemKind.Variable)]
    [InlineData("Mode", "shop", CompletionItemKind.Enum)]
    [InlineData("Product", "shop", CompletionItemKind.Class)]
    [InlineData("Item", "shop/item", CompletionItemKind.Class)]
    [InlineData("Priced", "shop/item", CompletionItemKind.Interface)]
    public async Task ANameOfADeclaredModuleIsOfferedWithItsImport(string name, string module, CompletionItemKind kind)
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/shop/shop.d.neb", Package),
            ("src/main.neb", "local value = {|cursor|}\nprint(value)\n"));

        await session.OpenAsync("src/main.neb");
        var item = Assert.Single(await session.CompletionItemsAsync("cursor"), item => item.Label == name);

        Assert.Equal(kind, item.Kind);
        Assert.Equal($"import {{ {name} }} from \"{module}\"\n", Assert.Single(item.AdditionalTextEdits!).NewText);
    }

    [Fact]
    public async Task OnlyTheTypesOfADeclaredModuleAreOfferedForAType()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/shop/shop.d.neb", Package),
            ("src/main.neb", "local value: {|cursor|}\nprint(value)\n"));

        await session.OpenAsync("src/main.neb");
        var labels = await session.CompletionLabelsAsync("cursor");

        Assert.Superset(new HashSet<string> { "Mode", "Product", "Item", "Priced" }, labels.ToHashSet());
        Assert.DoesNotContain("open", labels);
        Assert.DoesNotContain("limit", labels);
        Assert.DoesNotContain("Ledger", labels);
    }

    [Theory]
    [InlineData("print({|cursor|}open)", "Import 'open' from 'shop'")]
    [InlineData("print({|cursor|}limit)", "Import 'limit' from 'shop'")]
    [InlineData("local item: {|cursor|}Item? = nil\nprint(item)", "Import 'Item' from 'shop/item'")]
    [InlineData("local item: {|cursor|}Priced? = nil\nprint(item)", "Import 'Priced' from 'shop/item'")]
    public async Task AnUnknownNameOfADeclaredModuleIsImportedByAQuickFix(string code, string title)
    {
        await using var session = await LspSession.StartAsync(("nebra_modules/shop/shop.d.neb", Package), ("src/main.neb", code + "\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");
        var action = Assert.Single(await session.CodeActionsAsync("src/main.neb", diagnostics), action => action.Title.StartsWith("Import", StringComparison.Ordinal));

        Assert.Equal(title, action.Title);
        Assert.Empty(await session.ChangeAsync("src/main.neb", session.Apply(action.Edit!)["src/main.neb"], 2));
    }

    [Fact]
    public async Task ADeclaredModuleOfTheProjectIsOfferedAsWell()
    {
        await using var session = await LspSession.StartAsync(
            ("src/engine.d.neb", "declare module \"native/engine\"\n    function boot(): nil\nend\n"),
            ("src/main.neb", "{|cursor|}boot()\n"));

        await session.OpenAsync("src/main.neb");
        var item = Assert.Single(await session.CompletionItemsAsync("cursor"), item => item.Label == "boot");

        Assert.Equal("import { boot } from \"native/engine\"\n", Assert.Single(item.AdditionalTextEdits!).NewText);
    }

    [Fact]
    public async Task ARuntimeGlobalPackageOffersOnlyTheTypesOfItsDeclaredModules()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/shop/nebra.toml", "name = \"shop\"\nversion = \"1.0.0\"\nruntime_global = \"Shop\"\n"),
            ("nebra_modules/shop/shop.d.neb", Package),
            ("src/main.neb", "local value: {|type|}\nprint({|value|}value)\n"));

        await session.OpenAsync("src/main.neb");
        var item = Assert.Single(await session.CompletionItemsAsync("type"), item => item.Label == "Item");

        Assert.Equal("import type { Item } from \"shop/item\"\n", Assert.Single(item.AdditionalTextEdits!).NewText);
        Assert.DoesNotContain("open", await session.CompletionLabelsAsync("value"));
    }

    [Theory]
    [InlineData("import { {|cursor|} } from \"shop/item\"", "Item, Priced")]
    [InlineData("import { Item, {|cursor|} } from \"shop/item\"", "Priced")]
    [InlineData("import type { {|cursor|} } from \"shop/item\"", "Item, Priced")]
    [InlineData("import {\n    {|cursor|}\n} from \"shop/item\"", "Item, Priced")]
    [InlineData("export { {|cursor|} } from \"shop/item\"", "Item, Priced")]
    [InlineData("import { {|cursor|} } from \"orm\"", "Model, connect")]
    [InlineData("import { {|cursor|} } from \"orm/types\"", "Uuid, parse")]
    [InlineData("import { {|cursor|} } from \"lib\"", "Length, measure")]
    [InlineData("import { {|cursor|} } from \"nebra:test\"", "Assertion, afterEach, beforeEach, describe, expect, it, skip, test")]
    public async Task TheNamesInAnImportAreThoseOfItsModule(string code, string names)
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/shop/shop.d.neb", Package),
            ("nebra_modules/orm/nebra.toml", "name = \"orm\"\nversion = \"1.0.0\"\nsource = \"src\"\n"),
            ("nebra_modules/orm/src/init.neb", "export { Model } from \"./model\"\nexport function connect(): nil\nend\n"),
            ("nebra_modules/orm/src/model.neb", "export class Model\nend\n"),
            ("nebra_modules/orm/src/types.d.neb", "export declare class Uuid\nend\n\nexport declare function parse(): Uuid\n"),
            ("src/size.neb", "export class Size\nend\n"),
            ("src/lib.neb", "export { Size as Length } from \"size\"\nexport function measure(): nil\nend\n"),
            ("src/main.neb", code + "\n"));

        await session.OpenAsync("src/main.neb");

        Assert.Equal(names, string.Join(", ", (await session.CompletionLabelsAsync("cursor")).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public async Task ANameThatIsOnlyExportedUnderAnotherIsOfferedFromTheModuleThatRenamesIt()
    {
        await using var session = await LspSession.StartAsync(
            ("src/size.neb", "export class Size\nend\n"),
            ("src/lib.neb", "export { Size, Size as Length } from \"size\"\n"),
            ("src/main.neb", "local value = {|cursor|}\nprint(value)\n"));

        await session.OpenAsync("src/main.neb");
        await session.PublishedDiagnostics("src/lib.neb");
        var items = await session.CompletionItemsAsync("cursor");

        Assert.Equal("lib", Assert.Single(items, item => item.Label == "Length").LabelDetails?.Description);
        Assert.Equal("size", Assert.Single(items, item => item.Label == "Size").LabelDetails?.Description);
    }

    [Theory]
    [InlineData("import { Item } from \"{|cursor|}\"", "lib, orm/, shop, util/")]
    [InlineData("import { Item } from \"sh{|cursor|}\"", "lib, orm/, shop, util/")]
    [InlineData("import {\n    Item\n} from \"shop/{|cursor|}\"", "item")]
    [InlineData("import * as orm from \"orm/{|cursor|}\"", "model")]
    [InlineData("export { helper } from \"./util/{|cursor|}\"", "helper")]
    [InlineData("import * as helper from \"ut{|cursor|}/helper\"", "lib, orm, shop, util")]
    public async Task ThePathOfAModuleIsCompletedPartByPart(string code, string paths)
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/shop/shop.d.neb", Package),
            ("nebra_modules/orm/model.neb", "export class Model\nend\n"),
            ("src/lib.neb", "export function measure(): nil\nend\n"),
            ("src/util/helper.neb", "export function helper(): nil\nend\n"),
            ("src/main.neb", code + "\n"));

        await session.OpenAsync("src/main.neb");
        var items = await session.CompletionItemsAsync("cursor");

        Assert.Equal(paths, string.Join(", ", items.Select(item => item.TextEdit!.TextEdit!.NewText).Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData("shop", "shop.d.neb", 0)]
    [InlineData("shop/item", "shop.d.neb", 11)]
    [InlineData("orm/model", "model.neb", 0)]
    [InlineData("lib", "lib.neb", 0)]
    public async Task ThePathOfAnImportLeadsToItsModule(string module, string file, int line)
    {
        await using var session = await LspSession.StartAsync(
            ("nebra_modules/shop/shop.d.neb", Package),
            ("nebra_modules/orm/nebra.toml", "name = \"orm\"\nversion = \"1.0.0\"\nsource = \"src\"\n"),
            ("nebra_modules/orm/src/model.neb", "export class Model\nend\n"),
            ("src/lib.neb", "export function measure(): nil\nend\n"),
            ("src/deep/main.neb", $"import * as loaded from \"{{|cursor|}}{module}\"\nprint(loaded)\n"));

        await session.OpenAsync("src/deep/main.neb");
        var place = Assert.Single(await session.DefinitionAsync("cursor"));

        Assert.Equal((file, line), (Path.GetFileName(place.Path), place.Line));
    }
}
