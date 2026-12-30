using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

public sealed class AnnotationParameterTests
{
    private const string Config = "name = \"app\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\noutput = \"out\"\nannotations = [\"annotations\"]\n";

    private const string Tag = """
        export local annotation = {
            targets = { "function", "ClassMethod" },
            params = {
                {|caption|}caption = { type = "string" },
                {|size|}size = { type = "number", default = 1 },
            },
        }

        export function apply(target, {|args|}args)
            print({|argsUse|}args.{|captionUse|}caption, {|argsSecondUse|}args.size)
            return target
        end
        """;

    private const string Main = """
        @tag({|argument|}caption = "x", {|secondArgument|}size = 2)
        function go(): nil
        end

        class Screen
            @tag(
                {|memberArgument|}caption = "m"
            )
            function run(): nil
            end
        end

        contract Person
            @range({|builtin|}min = 0)
            age: number
        end

        go()
        """;

    private static Task<LspSession> Start() => LspSession.StartAsync(("nebra.toml", Config), ("annotations/tag.neb", Tag), ("src/main.neb", Main));

    [Fact]
    public async Task TheArgumentsOfApplyAreAParameterOfTheirOwn()
    {
        await using var session = await Start();
        Assert.Empty(await session.OpenAsync("annotations/tag.neb"));

        Assert.Contains("(parameter) args: { caption: string, size: number }", await session.HoverAsync("args"));
        Assert.Contains("(parameter) args: { caption: string, size: number }", await session.HoverAsync("argsUse"));
        Assert.Equal([session.Location("args")], await session.DefinitionAsync("argsUse"));
        Assert.Equal([session.Location("args"), session.Location("argsUse"), session.Location("argsSecondUse")], await session.ReferencesAsync("args", includeDeclaration: true));
    }

    [Fact]
    public async Task TheArgumentsOfApplyCanBeRenamed()
    {
        await using var session = await Start();
        await session.OpenAsync("annotations/tag.neb");

        Assert.Equal([session.Location("args"), session.Location("argsUse"), session.Location("argsSecondUse")], await session.RenameAsync("args", "values"));
    }

    [Fact]
    public async Task AFieldOfTheArgumentsLeadsToItsParameter()
    {
        await using var session = await Start();
        await session.OpenAsync("annotations/tag.neb");

        Assert.Contains("(field) caption: string", await session.HoverAsync("captionUse"));
        Assert.Equal([session.Location("caption")], await session.DefinitionAsync("captionUse"));
        Assert.Equal([session.Location("caption"), session.Location("captionUse")], await session.ReferencesAsync("captionUse", includeDeclaration: true));
    }

    [Theory]
    [InlineData("caption")]
    [InlineData("captionUse")]
    public async Task AParameterIsNotRenamedWithoutTheFilesUsingIt(string marker)
    {
        await using var session = await Start();
        await session.OpenAsync("annotations/tag.neb");

        Assert.Contains("a parameter of the annotation", await session.RenameRefusalAsync(marker, "title"));
    }

    [Theory]
    [InlineData("argument", "caption", "(parameter) caption: string")]
    [InlineData("memberArgument", "caption", "(parameter) caption: string")]
    [InlineData("secondArgument", "size", "(parameter) size: number = 1")]
    public async Task ANamedArgumentLeadsToItsParameter(string marker, string parameter, string hover)
    {
        await using var session = await Start();
        await session.OpenAsync("src/main.neb");

        Assert.Contains(hover, await session.HoverAsync(marker));
        Assert.Equal([session.Location(parameter)], await session.DefinitionAsync(marker));
    }

    [Fact]
    public async Task ANamedArgumentIsFoundWithTheOthers()
    {
        await using var session = await Start();
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("caption"), session.Location("argument"), session.Location("memberArgument")], await session.ReferencesAsync("argument", includeDeclaration: true));
        Assert.Contains("a parameter of '@tag'", await session.RenameRefusalAsync("argument", "title"));
    }

    [Fact]
    public async Task AnArgumentOfABuiltInAnnotationShowsItsType()
    {
        await using var session = await Start();
        await session.OpenAsync("src/main.neb");

        Assert.Contains("(parameter) min: number", await session.HoverAsync("builtin"));
        Assert.Empty(await session.DefinitionAsync("builtin"));
    }
}
