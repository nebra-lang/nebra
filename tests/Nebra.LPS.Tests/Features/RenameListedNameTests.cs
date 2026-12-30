using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>Renames of names a program goes through with <c>pairs</c>, and of those it gives to what a <c>declare</c> describes.</summary>
public sealed class RenameListedNameTests
{
    private const string Color = "enum Color\n    Red\n    {|at|}Green\nend\n";
    private const string Shapes = "export class {|at|}Circle end\nexport class Square end\n";
    private const string Host = "declare class Host\n    size: number\n    static function make(): Host\nend\n";

    [Theory]
    [InlineData("for name, color in pairs(Color) do\n    if name == \"Green\" then print(color) end\nend\n")]
    [InlineData("local name, color = next(Color)\nprint(name == \"Green\", color)\n")]
    public Task AnEnumMemberComparedWithTheNamesInTheEnum(string program) =>
        RefusesAsync("the text \"Green\" at src/main.neb:", ("src/main.neb", Color + program));

    [Fact]
    public Task AnExportComparedWithTheNamesInTheModule() =>
        RefusesAsync("may be compared with the names in 'shapes', which the program goes through",
            ("src/shapes.neb", Shapes),
            ("src/main.neb", "import * as shapes from \"shapes\"\nlocal names: { [string]: boolean } = {}\nfor name in pairs(shapes) do names[name] = true end\nprint(names[\"Circle\"])\n"));

    [Theory]
    [InlineData("local host = { {|at|}size = 3 }\n_G[\"Host\"] = host\n")]
    [InlineData("_G.Host = { {|at|}size = 3 }\n")]
    [InlineData("local host = {}\nhost.{|at|}make = function() return host end\nrawset(_G, \"Host\", host)\n")]
    [InlineData("package.preload[\"host\"] = function() return { {|at|}make = function() return nil end } end\n")]
    [InlineData("package.loaded.host = { {|at|}size = 3 }\n")]
    public Task AKeyOfATableTheProgramGivesToADeclare(string program) =>
        RefusesAsync("with 'declare', and src/main.neb:", ("src/main.neb", Host + program));

    [Theory]
    [InlineData(Color + "for name, color in pairs(Color) do print(name, color) end\nprint(\"Red\")\n")]
    [InlineData(Color + "print(\"Green\")\nfor name in pairs({ 1 }) do print(name) end\n")]
    [InlineData(Host + "local box = { {|at|}size = 3 }\nprint(box)\n")]
    [InlineData(Host + "local box = { {|at|}width = 3 }\n_G[\"Host\"] = { size = box.width }\n")]
    public async Task ANameNothingDependsOn(string program)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", program));
        await session.OpenAsync("src/main.neb");

        Assert.Contains(session.Location("at"), await session.RenameAsync("at", "renamed"));
    }

    private static async Task RefusesAsync(string reason, params (string Path, string Text)[] files)
    {
        await using var session = await LspSession.StartAsync(files);
        await session.OpenAsync(files.Single(file => file.Text.Contains("{|at|}", StringComparison.Ordinal)).Path);

        Assert.Contains(reason, await session.RenameRefusalAsync("at", "renamed"));
    }
}
