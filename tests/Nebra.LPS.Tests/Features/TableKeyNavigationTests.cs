using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

public sealed class TableKeyNavigationTests
{
    private const string Shapes = """
        export interface Base
            --- The number of it.
            {|id|}id: number
        end

        export interface Order extends Base
            --- Who ordered.
            {|customer|}customer: string
            nested: { {|size|}size: number }?
        end

        --- A contract.
        export contract Strict
            --- The title.
            {|title|}title: string
        end

        export interface Box<T>
            --- What it holds.
            {|value|}value: T
        end
        """;

    private const string Main = """
        import { Order, Strict, Box } from "./shapes"

        local order: Order = { {|key|}customer = "Ann", {|inherited|}id = 1, nested = { {|nestedKey|}size = 1 } }
        local other: Order = { ["{|quoted|}customer"] = "Bob", id = 2 }
        print(order.customer, other["{|index|}customer"])
        local strict: Strict = { {|contract|}title = "x" }
        local box: Box<number> = { {|generic|}value = 1 }
        local list: Order[] = { { {|listed|}customer = "C", id = 3 } }
        local named: { [string]: Order } = { first = { {|mapped|}customer = "M", id = 3 } }

        local function take(options: Partial<Order>): Order
            print(options.{|optional|}customer)
            return { {|returned|}customer = "R", id = 1 }
        end

        take({ {|partial|}customer = "P" })
        local mut later: Order? = nil
        later = { {|assigned|}customer = "L", id = 3 }
        print(later, strict, box, list, named)
        local short: Pick<Order, "{|picked|}customer">? = nil
        print(short)
        """;

    private static async Task<LspSession> Start()
    {
        var session = await LspSession.StartAsync(("src/shapes.neb", Shapes), ("src/main.neb", Main));
        Assert.Empty(await session.OpenAsync("src/main.neb"));
        return session;
    }

    [Theory]
    [InlineData("key", "customer")]
    [InlineData("inherited", "id")]
    [InlineData("nestedKey", "size")]
    [InlineData("quoted", "customer")]
    [InlineData("index", "customer")]
    [InlineData("contract", "title")]
    [InlineData("generic", "value")]
    [InlineData("listed", "customer")]
    [InlineData("mapped", "customer")]
    [InlineData("optional", "customer")]
    [InlineData("returned", "customer")]
    [InlineData("partial", "customer")]
    [InlineData("assigned", "customer")]
    [InlineData("picked", "customer")]
    public async Task AKeyLeadsToTheFieldItFills(string marker, string field)
    {
        await using var session = await Start();

        Assert.Equal([session.Location(field)], await session.DefinitionAsync(marker));
    }

    [Theory]
    [InlineData("key", "(field) Order.customer: string", "Who ordered.")]
    [InlineData("inherited", "id: number", "The number of it.")]
    [InlineData("quoted", "(field) Order.customer: string", "Who ordered.")]
    [InlineData("index", "(field) Order.customer: string", "Who ordered.")]
    [InlineData("contract", "(field) Strict.title: string", "The title.")]
    [InlineData("generic", "value: number", "What it holds.")]
    [InlineData("returned", "(field) Order.customer: string", "Who ordered.")]
    [InlineData("optional", "customer: string | nil", "Who ordered.")]
    [InlineData("partial", "customer: string | nil", "Who ordered.")]
    [InlineData("picked", "(field) Order.customer: string", "Who ordered.")]
    public async Task AKeyShowsTheFieldItFills(string marker, string signature, string comment)
    {
        await using var session = await Start();

        var hover = await session.HoverAsync(marker);

        Assert.Contains(signature, hover);
        Assert.Contains(comment, hover);
    }

    [Fact]
    public async Task AKeyOfAFreeTableIsItsOwnDeclaration()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", """
            local first = { {|firstKey|}x = 1, y = 2 }
            local second = { {|secondKey|}x = 3, y = 4 }
            print(first.{|firstUse|}x, second.{|secondUse|}x)
            """));
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("firstKey")], await session.DefinitionAsync("firstUse"));
        Assert.Equal([session.Location("secondKey")], await session.DefinitionAsync("secondUse"));
    }

    [Fact]
    public async Task TablesOfTheSameShapeLeadToTheirOwnAnnotation()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", """
            local first: { title: string } = { title = "a" }
            local second: { {|declared|}title: string } = { {|key|}title = "b" }
            print(first.title, second.{|use|}title)

            local function area(size: { width: number }): number
                return size.width
            end

            local function room(size: { {|width|}width: number }): number
                return size.{|parameterUse|}width
            end

            print(area({ width = 1 }), room({ width = 2 }))
            """));
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("declared")], await session.DefinitionAsync("key"));
        Assert.Equal([session.Location("declared")], await session.DefinitionAsync("use"));
        Assert.Equal([session.Location("width")], await session.DefinitionAsync("parameterUse"));
    }

    [Fact]
    public async Task TheTypeOfAKeyIsFound()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", """
            class {|class|}Money
            end

            interface Order
                price: Money
                nested: { size: Money }
            end

            local order: Order = { {|key|}price = new Money(), nested = { {|nested|}size = new Money() } }
            print(order.nested.{|use|}size)
            """));
        await session.OpenAsync("src/main.neb");

        Assert.Equal([session.Location("class")], await session.TypeDefinitionAsync("key"));
        Assert.Equal([session.Location("class")], await session.TypeDefinitionAsync("nested"));
        Assert.Equal([session.Location("class")], await session.TypeDefinitionAsync("use"));
    }

    [Fact]
    public async Task ATextThatNamesNoFieldStaysAText()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "local names: { [string]: number } = {}\nprint(names[\"{|key|}one\"], \"{|text|}one\")\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Empty(await session.DefinitionAsync("key"));
        Assert.DoesNotContain("(field)", await session.HoverAsync("key") ?? "");
        Assert.Empty(await session.DefinitionAsync("text"));
    }
}
