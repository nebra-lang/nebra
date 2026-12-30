using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>What the hover and the signature help say about generic declarations and accessors is what their source says.</summary>
public sealed class GenericSignatureTests
{
    private const string Library = """
        export interface Named
            name: string
        end
        export function swap<T, U extends Named>(first: T, second: U): (U, T) return second, first end
        export function isText<T>(value: T): value is string return type(value) == "string" end
        export class Box<T>
            value: T
            constructor(value: T) self.value = value end
            function map<R>(by: (T) -> R): R return by(self.value) end
            static function of<K implements Named>(value: K): Box<K> return new Box(value) end
            async function later<Q>(value: Q): Q return value end
            get size(): number return 1 end
            set size(value: number) end
            get only(): number return 1 end
            set writable(value: string) end
        end
        export class Pair<K, V extends Named> extends Box<V> implements Named
            name: string = ""
            key: K
            constructor(key: K, value: V)
                super(value)
                self.key = key
            end
        end
        export class Child<Z> extends Box<Z> end
        export class Numbers extends Box<number> end
        export interface Store<K, V>
            method get<D>(key: K, fallback: D): V | D
        end
        export interface Texts<A> extends Store<A, string>
        end
        """;

    private const string Program = """
        import { {|importedSwap|}swap, isText, {|importedBox|}Box, {|importedPair|}Pair, Child, Numbers, Store, {|importedTexts|}Texts } from "library"
        import * as library from "library"
        extend string
            function twice<T>(value: T): T return value end
        end
        extend Box<number>
            function empty<T>(value: T): T return value end
        end
        local person = { name = "a" }
        local box = new {|newBox|}Box({|inBox|}1)
        local child = new {|newChild|}Child({|inChild|}1)
        local numbers = new {|newNumbers|}Numbers({|inNumbers|}1)
        local pair = new {|newPair|}Pair({|inPair|}"a", person)
        local store: {|store|}Store<string, number> = nil
        local {|handler|}handler = swap
        print({|swap|}swap({|inSwap|}1, person), library.{|moduleSwap|}swap({|inModuleSwap|}1, person), {|isText|}isText({|inIsText|}1))
        print(box:{|map|}map({|inMap|}function(value: number): string return "" end), Box.{|of|}of({|inOf|}person), store:{|get|}get({|inGet|}"a", 1))
        print(("a"):{|twice|}twice({|inTwice|}1), box:{|empty|}empty({|inEmpty|}1), box.{|only|}only, child, numbers, pair)
        box.{|size|}size = 2
        box.{|writable|}writable = "x"
        """;

    [Theory]
    [InlineData("importedSwap", "function swap<T, U extends Named>(first: T, second: U): (U, T)")]
    [InlineData("swap", "function swap<T, U extends Named>(first: T, second: U): (U, T)")]
    [InlineData("moduleSwap", "function swap<T, U extends Named>(first: T, second: U): (U, T)")]
    [InlineData("handler", "local handler: <T, U extends Named>(first: T, second: U) -> (U, T)")]
    [InlineData("isText", "function isText<T>(value: T): value is string")]
    [InlineData("map", "function Box:map<R>(by: (arg0: number) -> R): R")]
    [InlineData("of", "static function Box.of<K implements Named>(value: K): Box<K>")]
    [InlineData("get", "method Store:get<D>(key: string, fallback: D): number | D")]
    [InlineData("twice", "function string:twice<T>(value: T): T\n-- extension")]
    [InlineData("empty", "function Box:empty<T>(value: T): T\n-- extension")]
    [InlineData("newBox", "constructor Box<T>(value: T)\n\nclass Box<T>\n")]
    [InlineData("newChild", "constructor Child<Z>(value: Z)\n\nclass Child<Z> extends Box<Z>\n")]
    [InlineData("newNumbers", "constructor Numbers(value: number)\n\nclass Numbers extends Box<number>\n")]
    [InlineData("newPair", "constructor Pair<K, V extends Named>(key: K, value: V)\n\nclass Pair<K, V extends Named> extends Box<V> implements Named\n")]
    [InlineData("importedPair", "class Pair<K, V extends Named> extends Box<V> implements Named\n")]
    [InlineData("store", "interface Store<K, V>\n    method get<D>(key: K, fallback: D): V | D\nend")]
    [InlineData("importedTexts", "interface Texts<A> extends Store<A, string>\nend")]
    [InlineData("size", "get Box.size: number\nset Box.size(value: number)")]
    [InlineData("only", "get Box.only: number")]
    [InlineData("writable", "set Box.writable(value: string)")]
    public async Task TheHoverShowsTheDeclaration(string marker, string expected)
    {
        await using var session = await StartAsync();

        var hover = await session.HoverAsync(marker);

        Assert.StartsWith("```nebra\n" + expected, hover);
        if (!expected.EndsWith('\n')) Assert.StartsWith("```nebra\n" + expected + "\n```", hover);
    }

    [Fact]
    public async Task TheHoverOfAClassListsItsMembersWithTypeParametersAndSetters()
    {
        const string expected = """
            class Box<T>
                value: T
                constructor(value: T)
                get size(): number
                set size(value: number)
                get only(): number
                set writable(value: string)
                function map<R>(by: (arg0: T) -> R): R
                async function later<Q>(value: Q): Q
                static function of<K implements Named>(value: K): Box<K>
            end
            """;
        await using var session = await StartAsync();

        Assert.StartsWith($"```nebra\n{expected}\n```", await session.HoverAsync("importedBox"));
    }

    [Theory]
    [InlineData("inSwap", "swap<T, U extends Named>(first: T, second: U) -> (U, T)")]
    [InlineData("inModuleSwap", "swap<T, U extends Named>(first: T, second: U) -> (U, T)")]
    [InlineData("inIsText", "isText<T>(value: T) -> value is string")]
    [InlineData("inMap", "map<R>(by: (arg0: number) -> R) -> R")]
    [InlineData("inOf", "of<K implements Named>(value: K) -> Box<K>")]
    [InlineData("inGet", "get<D>(key: string, fallback: D) -> number | D")]
    [InlineData("inTwice", "twice<T>(value: T) -> T")]
    [InlineData("inEmpty", "empty<T>(value: T) -> T")]
    [InlineData("inBox", "Box<T>(value: T) -> Box<T>")]
    [InlineData("inPair", "Pair<K, V extends Named>(key: K, value: V) -> Pair<K, V>")]
    [InlineData("inChild", "Child<Z>(value: Z) -> Child<Z>")]
    [InlineData("inNumbers", "Numbers(value: number) -> Numbers")]
    public async Task TheSignatureHelpShowsTheTypeParameters(string marker, string expected)
    {
        await using var session = await StartAsync();

        var help = await session.SignatureHelpAsync(marker);

        Assert.StartsWith(expected, Assert.Single(help!.Signatures).Label);
    }

    private static async Task<LspSession> StartAsync()
    {
        var session = await LspSession.StartAsync(("src/library.neb", Library + "\n"), ("src/main.neb", Program + "\n"));
        await session.OpenAsync("src/main.neb");
        return session;
    }
}
