using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>Importing a name writes the import and changes nothing else on the lines it touches.</summary>
public sealed class ImportEditTests
{
    private const string Library =
        "export function greet(): string return \"hi\" end\n" +
        "export function farewell(): string return \"bye\" end\n";

    [Theory]
    [InlineData("import { greet } from \"lib\" print(\"kept\")\nprint(greet(), {|cursor|}farewell())\n",
        "import { farewell, greet } from \"lib\" print(\"kept\")\nprint(greet(), farewell())\n")]
    [InlineData("import { greet } from \"lib\" -- the words\nprint(greet(), {|cursor|}farewell())\n",
        "import { farewell, greet } from \"lib\" -- the words\nprint(greet(), farewell())\n")]
    [InlineData("import {\n    greet -- hello\n} from 'lib'\nprint(greet(), {|cursor|}farewell())\n",
        "import {\n    farewell,\n    greet -- hello\n} from 'lib'\nprint(greet(), farewell())\n")]
    [InlineData("import { greet as hello } from \"lib\"\nprint(hello(), {|cursor|}farewell())\n",
        "import { farewell, greet as hello } from \"lib\"\nprint(hello(), farewell())\n")]
    [InlineData("import { other } from \"other\"\r\n\r\nprint(other, {|cursor|}farewell())\r\n",
        "import { other } from \"other\"\r\nimport { farewell } from \"lib\"\r\n\r\nprint(other, farewell())\r\n")]
    [InlineData("import { other } from \"other\" print(other, {|cursor|}farewell())",
        "import { farewell } from \"lib\"\nimport { other } from \"other\" print(other, farewell())")]
    [InlineData("print({|cursor|}farewell())\nimport { other } from \"other\"\nprint(other)\n",
        "import { farewell } from \"lib\"\nprint(farewell())\nimport { other } from \"other\"\nprint(other)\n")]
    [InlineData("-- A program.\n\n--- Says goodbye.\nlocal function leave(): string return {|cursor|}farewell() end\nprint(leave())\n",
        "-- A program.\nimport { farewell } from \"lib\"\n\n--- Says goodbye.\nlocal function leave(): string return farewell() end\nprint(leave())\n")]
    [InlineData("--[[ A\nprogram. ]]\nprint({|cursor|}farewell())\n", "--[[ A\nprogram. ]]\nimport { farewell } from \"lib\"\nprint(farewell())\n")]
    [InlineData("print({|cursor|}farewell())", "import { farewell } from \"lib\"\nprint(farewell())")]
    public async Task OnlyTheImportIsWritten(string source, string expected)
    {
        await using var session = await LspSession.StartAsync(
            ("src/lib.neb", Library),
            ("src/other.neb", "export local other: number = 1\n"),
            ("src/main.neb", source));

        var diagnostics = await session.OpenAsync("src/main.neb");
        var actions = await session.CodeActionsAtAsync("cursor", null, diagnostics);
        var import = Assert.Single(actions, action => action.Title.StartsWith("Import 'farewell'", StringComparison.Ordinal));
        var changed = session.Apply(import.Edit)["src/main.neb"];

        Assert.Equal(expected, changed);
        Assert.Empty(await session.ChangeAsync("src/main.neb", changed, 2));
    }
}
