using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>Completion tells a type, a value and plain text apart, wherever the cursor stands.</summary>
public sealed class TypeOrTextCompletionTests
{
    private const string Prelude = """
        class Animal
            name: string = ""
        end

        interface Named
            text: string
        end

        class Box<T>
            value: T?

            function map<R>(by: (T) -> R): R?
                return nil
            end
        end

        function first<T>(list: T): T
            return list
        end

        local count = 1
        local box: Box<number> = new Box()


        """;

    private static async Task<IReadOnlyList<string>> LabelsAsync(string source)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Prelude));
        await session.OpenAsync("src/main.neb");
        await session.ChangeAsync("src/main.neb", Prelude + source, 2);
        return await session.CompletionLabelsAsync("cursor");
    }

    [Theory]
    [InlineData("local a: { [n{|cursor|}]: string } = {}")]
    [InlineData("local a: { [{|cursor|}")]
    [InlineData("local a: Box<{ [n{|cursor|}]: string }>? = nil")]
    [InlineData("local a: { [string | n{|cursor|}]: string } = {}")]
    [InlineData("local a: { [string]: n{|cursor|} } = {}")]
    [InlineData("local a: {\n    [n{|cursor|}]: string\n} = {}")]
    [InlineData("local a = new Box<n{|cursor|}>()")]
    [InlineData("local a = new Box<n{|cursor|}")]
    [InlineData("print(first<n{|cursor|}>(1))")]
    [InlineData("print(first<n{|cursor|}")]
    [InlineData("print(first<string | n{|cursor|}>(1))")]
    [InlineData("print(box:map<n{|cursor|}>(tostring))")]
    [InlineData("local a: Named |\n    n{|cursor|}")]
    [InlineData("local a: (\n    number,\n    n{|cursor|}\n) -> nil")]
    [InlineData("local a: (...n{|cursor|}) -> nil")]
    [InlineData("local a: \"to the left\" | n{|cursor|}")]
    [InlineData("print(box instanceof n{|cursor|})")]
    [InlineData("local a: Animal --[[ it's \" ]] | n{|cursor|}")]
    [InlineData("class Cat extends Animal implements Named, n{|cursor|}")]
    [InlineData("interface Cat extends Named, n{|cursor|}")]
    [InlineData("extend n{|cursor|}")]
    [InlineData("print(`{count as n{|cursor|}}`)")]
    public async Task AType(string source)
    {
        var labels = await LabelsAsync(source);

        Assert.Contains("number", labels);
        Assert.Contains("boolean", labels);
        Assert.Contains("Animal", labels);
        Assert.DoesNotContain("while", labels);
        Assert.DoesNotContain("count", labels);
    }

    [Theory]
    [InlineData("print(count < n{|cursor|})")]
    [InlineData("print(count<n{|cursor|})")]
    [InlineData("print(count < 2, n{|cursor|})")]
    [InlineData("print(count | n{|cursor|})")]
    [InlineData("local a = { [n{|cursor|}] = 1 }")]
    [InlineData("local a: { [string]: number } = { [n{|cursor|}] = 1 }")]
    [InlineData("local a, b = count, n{|cursor|}")]
    [InlineData("print({\n    count,\n    n{|cursor|}\n})")]
    [InlineData("local a: number\nn{|cursor|}")]
    [InlineData("print(box.value[n{|cursor|}])")]
    [InlineData("local a = \"x: \" .. n{|cursor|}")]
    [InlineData("local a = [[x: ]] .. n{|cursor|}")]
    [InlineData("local a = 1 -- x:\nn{|cursor|}")]
    public async Task AValue(string source)
    {
        var labels = await LabelsAsync(source);

        Assert.Contains("count", labels);
        Assert.DoesNotContain("boolean", labels);
    }

    [Theory]
    [InlineData("local a = [[up: n{|cursor|}]]")]
    [InlineData("local a = [[up | n{|cursor|}]]")]
    [InlineData("local a = [[such as n{|cursor|}]]")]
    [InlineData("local a = [==[\nup: n{|cursor|}\n]==]")]
    [InlineData("local a = [[\nit's up: n{|cursor|}\n]]")]
    [InlineData("local a: \"up\" | \"down\" = [[n{|cursor|}]]")]
    [InlineData("local a = \"up: n{|cursor|}\"")]
    [InlineData("local a = \"up: \\\n n{|cursor|}\"")]
    [InlineData("local a = `up: n{|cursor|}`")]
    [InlineData("local a = \"mail @n{|cursor|}\"")]
    [InlineData("local a = \"mail @side(n{|cursor|}\"")]
    [InlineData("local a = [[ @side(n{|cursor|} ]]")]
    [InlineData("--[[ up: n{|cursor|} ]]")]
    [InlineData("-- up: n{|cursor|}")]
    public async Task AText(string source)
    {
        Assert.Empty(await LabelsAsync(source));
    }

    [Theory]
    [InlineData("function second<T, n{|cursor|}")]
    [InlineData("class Pair<T extends Animal, n{|cursor|}")]
    [InlineData("function Box:other<n{|cursor|}")]
    public async Task ANameBeingDeclaredIsNoType(string source)
    {
        Assert.DoesNotContain("boolean", await LabelsAsync(source));
    }

    [Fact]
    public async Task AnAnnotationIsFoundInCodeOnly()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", """
            local mail = "ask @{|text|}side here"
            -- ask @{|comment|}side here
            @{|code|}side(shared)
            function go(): nil
            end
            go()
            print(mail)
            """));
        await session.OpenAsync("src/main.neb");

        Assert.DoesNotContain("@side", await session.HoverAsync("text") ?? "");
        Assert.DoesNotContain("@side", await session.HoverAsync("comment") ?? "");
        Assert.Contains("@side", await session.HoverAsync("code"));
    }

    [Theory]
    [InlineData("contract Person\n    @range(\n        m{|cursor|}\n    )\n    age: number\nend", new[] { "min", "max" })]
    [InlineData("contract Person\n    @range(min = 0, m{|cursor|})\n    age: number\nend", new[] { "max" })]
    public async Task TheArgumentsOfAnAnnotationMayTakeSeveralLines(string source, string[] expected)
    {
        Assert.Equal(expected, await LabelsAsync(source));
    }
}
