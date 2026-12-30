using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// The editor follows the rules of the compiler for what a name stands for: a local is known from
/// the end of its statement on, the innermost declaration wins, and blocks have types of their own.
/// </summary>
public sealed class NameScopeTests
{
    private const string Shadowed = """
        local {|outer|}value = "text"
        do
            print({|outerUse|}value)
            local {|inner|}value = {|outerInitial|}value .. "!"
            print({|innerUse|}value)
        end
        print({|outerEnd|}value)
        """;

    private const string LibraryName = """
        print({|library|}type(1))
        local function run(): string
            local {|own|}type = "mine"
            return {|ownUse|}type
        end
        print(run(), {|libraryAgain|}type(2))
        """;

    private const string LocalClass = """
        class {|outer|}Point
            x: number = 1
        end
        local function make(): number
            class {|inner|}Point
                {|field|}y: number = 2
            end
            local p: {|innerType|}Point = new {|innerNew|}Point()
            return p.{|fieldUse|}y
        end
        print(new {|outerNew|}Point().x, make())
        """;

    private const string NamedAssignment = """
        local {|declared|}step
        local function set(): nil
            function {|assigned|}step(): number return 1 end
        end
        set()
        print({|called|}step())
        """;

    [Theory]
    [InlineData(Shadowed, "outer", "outerUse", "outerInitial", "outerEnd")]
    [InlineData(Shadowed, "inner", "innerUse")]
    [InlineData(LibraryName, "own", "ownUse")]
    [InlineData(LocalClass, "outer", "outerNew")]
    [InlineData(LocalClass, "inner", "innerType", "innerNew")]
    [InlineData(LocalClass, "field", "fieldUse")]
    [InlineData(NamedAssignment, "declared", "assigned", "called")]
    public async Task ANameLeadsToItsOwnDeclaration(string program, string declaration, params string[] uses)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", program));
        await session.OpenAsync("src/main.neb");
        var places = uses.Prepend(declaration).Select(session.Location).OrderBy(place => place.Line).ThenBy(place => place.Character).ToList();

        foreach (var use in uses)
        {
            Assert.Equal([session.Location(declaration)], await session.DefinitionAsync(use));
        }

        foreach (var place in uses.Prepend(declaration))
        {
            var references = await session.ReferencesAsync(place, true);
            Assert.Equal(places, references.OrderBy(reference => reference.Line).ThenBy(reference => reference.Character));

            Assert.Equal(places, await session.RenameAsync(place, "renamed"));
        }
    }

    [Theory]
    [InlineData(Shadowed, "outerUse", "string")]
    [InlineData(Shadowed, "innerUse", "string")]
    [InlineData(LibraryName, "ownUse", "string")]
    [InlineData(LibraryName, "libraryAgain", "function type")]
    [InlineData(LocalClass, "innerNew", "y: number")]
    [InlineData(LocalClass, "outerNew", "x: number")]
    public async Task HoverShowsTheTypeOfThatDeclaration(string program, string marker, string expected)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", program));
        await session.OpenAsync("src/main.neb");

        Assert.Contains(expected, await session.HoverAsync(marker));
    }

    [Theory]
    [InlineData("local value = 1\ndo\n    {|cursor|}\n    local value = \"text\"\nend", "value", "number")]
    [InlineData("local value = 1\ndo\n    local value = \"text\"\n    {|cursor|}\nend", "value", "string")]
    [InlineData("local value = 1\ndo\n    local value = {|cursor|}\nend", "value", "number")]
    [InlineData("local type = 1\nprint({|cursor|})", "type", "number")]
    [InlineData("local function run(value: number): nil\n    local value = \"text\"\n    print({|cursor|})\nend", "value", "string")]
    public async Task CompletionShowsTheTypeOfTheDeclarationInReach(string code, string name, string expected)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", code));
        await session.OpenAsync("src/main.neb");

        var items = (await session.CompletionItemsAsync("cursor")).Where(item => item.Label == name).ToList();
        Assert.Contains(expected, Assert.Single(items).Detail);
    }

    [Theory]
    [InlineData("print({|cursor|})\nlocal later = 1", "later", false)]
    [InlineData("{|cursor|}\nfunction later(): nil end", "later", true)]
    [InlineData("{|cursor|}\nclass Later end", "Later", true)]
    [InlineData("local function run(): nil\n    class Inner end\n    {|cursor|}\nend", "Inner", true)]
    [InlineData("local function run(): nil\n    class Inner end\nend\n{|cursor|}", "Inner", false)]
    [InlineData("local function run(): nil\n    class Inner end\n    local made: {|cursor|}\nend", "Inner", true)]
    [InlineData("local function run(): nil\n    enum Inner One end\n    local function made(first: {|cursor|}\nend", "Inner", true)]
    [InlineData("local function run(): nil\n    class Inner end\nend\nlocal made: {|cursor|}", "Inner", false)]
    [InlineData("class Box<Item>\n    held: {|cursor|}\nend", "Item", true)]
    [InlineData("function pack<Item>(held: {|cursor|}): nil end", "Item", true)]
    [InlineData("function pack<Item>(held: {|cursor|}", "Item", true)]
    [InlineData("function pack<Item>(held: Item): nil\n    local kept: {|cursor|}\nend", "Item", true)]
    [InlineData("function pack<Item>(held: Item): nil end\nlocal kept: {|cursor|}", "Item", false)]
    [InlineData("for index = 1, 3 do\n    {|cursor|}\nend", "index", true)]
    [InlineData("for index = 1, 3 do\nend\n{|cursor|}", "index", false)]
    public async Task CompletionOffersANameWhereItIsInReach(string code, string name, bool isOffered)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", code));
        await session.OpenAsync("src/main.neb");

        Assert.Equal(isOffered, (await session.CompletionLabelsAsync("cursor")).Contains(name));
    }

    [Theory]
    [InlineData("local {|1|}first = 1\ndo\n    print(first)\n    local second = 2\n    print(first, second)\nend", "second", "would mean something else")]
    [InlineData("local {|1|}mine = 1\nprint(mine, type(mine))", "type", null)]
    [InlineData("local function run(): string\n    local {|1|}mine = 1\n    return type(mine)\nend\nprint(run())", "type", "type")]
    public async Task ARenameThatChangesWhatANameStandsForIsRefused(string code, string newName, string? reason)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", code));
        await session.OpenAsync("src/main.neb");

        var refusal = await session.RenameRefusalAsync("1", newName);
        Assert.NotNull(refusal);
        if (reason != null) Assert.Contains(reason, refusal);
    }
}
