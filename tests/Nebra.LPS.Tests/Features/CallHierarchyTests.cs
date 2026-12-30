using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

public sealed class CallHierarchyTests
{
    private static Task<LspSession> StartProject()
    {
        return LspSession.StartAsync(
            ("src/math.neb", "export function {|square|}square(x: number): number\n    return x * x\nend\n"),
            ("src/main.neb",
                "import { square } from \"math\"\n\n" +
                "local function {|area|}area(side: number): number\n    return {|call1|}square(side)\nend\n\n" +
                "local function {|twice|}twice(side: number): number\n    return {|areaCall|}area(side) + {|call2|}square(side)\nend\n\n" +
                "class Shape\n    function describe(): string\n        return tostring({|methodCall|}area(2))\n    end\nend\n\n" +
                "print({|top|}square(3), twice(1))\n"));
    }

    [Fact]
    public async Task IncomingCallsListEveryCallerAcrossFiles()
    {
        await using var session = await StartProject();
        await session.OpenAsync("src/math.neb");

        var item = await session.PrepareCallHierarchyAsync("square");
        Assert.NotNull(item);
        Assert.Equal("square", item.Name);

        var incoming = await session.IncomingCallsAsync(item);

        Assert.Equal(
            [
                ("area", (IReadOnlyList<SourceLocation>)[session.Location("call1")]),
                ("main.neb", [session.Location("top")]),
                ("twice", [session.Location("call2")])
            ],
            incoming.Select(call => (call.Caller, call.Calls)).ToList(),
            new CallComparer());
    }

    [Fact]
    public async Task AMethodCanBeACaller()
    {
        await using var session = await StartProject();
        await session.OpenAsync("src/main.neb");

        var item = await session.PrepareCallHierarchyAsync("area");
        var incoming = await session.IncomingCallsAsync(item!);

        Assert.Equal(["describe", "twice"], incoming.Select(call => call.Caller).ToList());
    }

    [Fact]
    public async Task OutgoingCallsListEveryCallee()
    {
        await using var session = await StartProject();
        await session.OpenAsync("src/main.neb");

        var item = await session.PrepareCallHierarchyAsync("twice");
        var outgoing = await session.OutgoingCallsAsync(item!);

        Assert.Equal(["area", "square"], outgoing);
    }

    [Fact]
    public async Task PreparingFromACallFindsTheCalledFunction()
    {
        await using var session = await StartProject();
        await session.OpenAsync("src/main.neb");

        var item = await session.PrepareCallHierarchyAsync("call1");

        Assert.NotNull(item);
        Assert.Equal("square", item.Name);
        Assert.EndsWith("math.neb", item.Uri.ToString());
    }

    private const string Shapes =
        """
        export interface Shape
            method {|declared|}draw(times: number): nil
            method {|default|}twice(): nil
                self:draw(2)
            end
        end
        export class Base
            size: number
            {|baseConstructor|}constructor(size: number) self.size = size end
            function {|basePut|}put(value: string): nil print(value) end
            get {|baseWidth|}width(): number return self.size end
        end
        export class Circle extends Base implements Shape
            {|constructor|}constructor() {|super|}super(1) end
            function {|draw|}draw(times: number): nil print(times) end
            override function {|put|}put(value: string): nil self:draw(1) end
            override get {|width|}width(): number return 2 end
        end
        """;

    private static Task<LspSession> StartShapes()
    {
        return LspSession.StartAsync(
            ("src/shapes.neb", Shapes),
            ("src/main.neb",
                """
                import { Shape, Base, Circle } from "shapes"
                local function throughInterface(shape: Shape) shape:draw(1) shape:twice() end
                local function throughBase(base: Base) base:put("a") print(base.width) end
                local function directly(circle: Circle) circle:draw(3) circle:put("b") circle:twice() print(circle.width) end
                local function create() return new {|new|}Circle() end
                throughInterface(create())
                throughBase(create())
                directly(create())
                """));
    }

    [Theory]
    [InlineData("draw", "directly", "put", "throughInterface", "twice")]
    [InlineData("declared", "throughInterface", "twice")]
    [InlineData("put", "directly", "throughBase")]
    [InlineData("basePut", "throughBase")]
    [InlineData("default", "directly", "throughInterface")]
    [InlineData("width", "directly", "throughBase")]
    [InlineData("baseWidth", "throughBase")]
    [InlineData("constructor", "create")]
    [InlineData("new", "create")]
    [InlineData("baseConstructor", "constructor")]
    [InlineData("super", "constructor")]
    public async Task CallersThroughBaseClassesAndInterfaces(string marker, params string[] callers)
    {
        await using var session = await StartShapes();
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        var item = await session.PrepareCallHierarchyAsync(marker);

        Assert.Equal(callers, (await session.IncomingCallsAsync(item!)).Select(call => call.Caller));
    }

    [Fact]
    public async Task ConstructorsAndAccessorsCallOthers()
    {
        await using var session = await StartShapes();
        await session.OpenAsync("src/shapes.neb");

        var item = await session.PrepareCallHierarchyAsync("constructor");
        Assert.Equal(["constructor"], await session.OutgoingCallsAsync(item!));
    }

    [Fact]
    public async Task AnOverrideOfOneOverloadLeavesTheCallersOfTheOther()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb",
            """
            class Base<T>
                function put(value: T): nil print(value) end
                function put(value: T, times: number): nil print(value, times) end
            end
            class Child extends Base<string>
                override function {|put|}put(value: string): nil print(value) end
            end
            local function once(base: Base<string>) base:put("a") end
            local function several(base: Base<string>) base:put("a", 2) end
            once(new Child())
            several(new Child())
            """));
        Assert.Empty(await session.OpenAsync("src/main.neb"));

        var item = await session.PrepareCallHierarchyAsync("put");
        Assert.Equal(["once"], (await session.IncomingCallsAsync(item!)).Select(call => call.Caller));
    }

    private sealed class CallComparer : IEqualityComparer<(string, IReadOnlyList<SourceLocation>)>
    {
        public bool Equals((string, IReadOnlyList<SourceLocation>) x, (string, IReadOnlyList<SourceLocation>) y)
        {
            return x.Item1 == y.Item1 && x.Item2.SequenceEqual(y.Item2);
        }

        public int GetHashCode((string, IReadOnlyList<SourceLocation>) obj) => obj.Item1.GetHashCode();
    }
}
