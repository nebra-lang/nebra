using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// A variable, a field or a function result that holds a class itself offers what the name of the
/// class does: its static members, with their declarations and signatures.
/// </summary>
public sealed class ClassValueTests
{
    private const string Shapes =
        """
        --- A round thing.
        export class {|class|}Circle
            --- How many there are.
            static {|count|}count: number = 0
            radius: number = 1
            --- Starts out round.
            constructor(radius: number) self.radius = radius end
            --- Makes one of a size.
            static function {|make|}make(radius: number): Circle
                Circle.{|ownUse|}count = Circle.{|ownRead|}count + 1
                return new Circle(radius)
            end
            local static function hidden(): number return 1 end
            function area(): number return self.radius end
        end
        export class Wheel extends Circle end
        """;

    private const string Program =
        """
        import * as shapes from "shapes"
        import { Circle } from "shapes"
        local {|variable|}Round = Circle
        local kinds = { round = Circle }
        local function kindOf() return Circle end
        print({|roundUse|}Round.{|variableCount|}count, shapes.Circle.{|moduleCount|}count)
        print(kinds.{|field|}round.{|fieldCount|}count, kindOf().{|resultCount|}count)
        print(Round.{|variableMake|}make({|argument|}2), kinds.round.{|fieldMake|}make({|fieldArgument|}2))
        local either = 1 == 2 and Circle or shapes.Wheel
        print(either.{|unionCount|}count, new {|created|}Round({|createdArgument|}1))
        """;

    [Theory]
    [InlineData("variable", "local Round: class Circle")]
    [InlineData("roundUse", "local Round: class Circle")]
    [InlineData("field", "(field) round: class Circle")]
    [InlineData("variableCount", "(static field) Circle.count: number")]
    [InlineData("variableCount", "How many there are.")]
    [InlineData("moduleCount", "(static field) Circle.count: number")]
    [InlineData("fieldCount", "(static field) Circle.count: number")]
    [InlineData("resultCount", "(static field) Circle.count: number")]
    [InlineData("variableMake", "static function Circle.make(radius: number): Circle")]
    [InlineData("fieldMake", "Makes one of a size.")]
    [InlineData("created", "constructor Circle(radius: number)")]
    public async Task HoverTellsTheClassAndItsStaticMembers(string marker, string expected)
    {
        await using var session = await OpenAsync(Program);

        Assert.Contains(expected, await session.HoverAsync(marker));
    }

    [Theory]
    [InlineData("variableCount", "count")]
    [InlineData("moduleCount", "count")]
    [InlineData("fieldCount", "count")]
    [InlineData("resultCount", "count")]
    [InlineData("unionCount", "count")]
    [InlineData("variableMake", "make")]
    [InlineData("fieldMake", "make")]
    public async Task DefinitionGoesToTheStaticMember(string use, string declaration)
    {
        await using var session = await OpenAsync(Program);

        Assert.Equal([session.Location(declaration)], await session.DefinitionAsync(use));
    }

    [Fact]
    public async Task TheTypeOfTheValueIsTheClass()
    {
        await using var session = await OpenAsync(Program);

        Assert.Equal([session.Location("class")], await session.TypeDefinitionAsync("variable"));
    }

    [Fact]
    public async Task ReferencesAndRenameReachTheUsesThroughAValue()
    {
        await using var session = await OpenAsync(Program);
        SourceLocation[] uses =
        [
            session.Location("count"), session.Location("ownUse"), session.Location("ownRead"), session.Location("variableCount"),
            session.Location("moduleCount"), session.Location("fieldCount"), session.Location("resultCount"), session.Location("unionCount"),
        ];

        Assert.Equal(uses.ToHashSet(), (await session.ReferencesAsync("variableCount", includeDeclaration: true)).ToHashSet());
        Assert.Equal(uses.ToHashSet(), (await session.RenameAsync("fieldCount", "total")).ToHashSet());
    }

    [Theory]
    [InlineData("argument")]
    [InlineData("fieldArgument")]
    public async Task SignatureHelpShowsTheStaticMethod(string marker)
    {
        await using var session = await OpenAsync(Program);

        var help = await session.SignatureHelpAsync(marker);

        Assert.NotNull(help);
        Assert.Contains("radius: number", help.Signatures.Single().Label);
        Assert.Contains("Makes one of a size.", help.Signatures.Single().Documentation?.ToString() + help.Signatures.Single().Documentation?.MarkupContent?.Value);
    }

    [Fact]
    public async Task SignatureHelpShowsTheConstructorOfTheHeldClass()
    {
        await using var session = await OpenAsync(Program);

        var help = await session.SignatureHelpAsync("createdArgument");

        Assert.NotNull(help);
        Assert.Contains("radius: number", help.Signatures.Single().Label);
    }

    [Theory]
    [InlineData("Round.")]
    [InlineData("Circle.")]
    [InlineData("shapes.Circle.")]
    [InlineData("kinds.round.")]
    [InlineData("kindOf().")]
    [InlineData("either.")]
    public async Task CompletionOffersTheStaticMembers(string receiver)
    {
        await using var session = await OpenAsync($"{Program}\nprint({receiver}{{|here|}})\n");

        Assert.Equal(["count", "make"], (await session.CompletionLabelsAsync("here")).Order());
    }

    [Fact]
    public async Task AnInstanceMadeThroughAValueHasTheOtherMembers()
    {
        await using var session = await OpenAsync($"{Program}\nprint(new Round(1).{{|here|}})\n");

        Assert.Equal(["area", "radius"], (await session.CompletionLabelsAsync("here")).Order());
    }

    private static async Task<LspSession> OpenAsync(string program)
    {
        var session = await LspSession.StartAsync(("src/shapes.neb", Shapes), ("src/main.neb", program));
        await session.OpenAsync("src/shapes.neb");
        await session.OpenAsync("src/main.neb");
        return session;
    }
}
