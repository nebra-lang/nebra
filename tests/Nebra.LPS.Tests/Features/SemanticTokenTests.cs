using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

public sealed class SemanticTokenTests
{
    private const int Keyword = 0;
    private const int Comment = 3;
    private const int Variable = 4;
    private const int Function = 5;
    private const int Type = 7;
    private const int EnumMember = 8;
    private const int TypeParameter = 9;

    private const string Source =
        "sealed class C\nend\n\nlocal key: keyof { a: number } = \"a\"\n\ntry\n    print(key)\ncatch\nfinally\nend\n\nlocal promise = { value = 1 }\nprint(promise.catch, promise:finally(), C)\n";

    /// <summary>The token type of each token, by its text and the order it appears in.</summary>
    private static async Task<List<(string Text, int Type)>> TokensAsync(string source = Source, params (string Path, string Text)[] files)
    {
        await using var session = await LspSession.StartAsync([("src/main.neb", source), .. files]);
        await session.OpenAsync("src/main.neb");
        var tokens = await session.SemanticTokensAsync("src/main.neb");
        Assert.NotNull(tokens);

        var lines = source.Split('\n');
        var result = new List<(string, int)>();
        var line = 0;
        var column = 0;
        for (var i = 0; i < tokens.Data.Length; i += 5)
        {
            line += tokens.Data[i];
            column = tokens.Data[i] == 0 ? column + tokens.Data[i + 1] : tokens.Data[i + 1];
            result.Add((lines[line].Substring(column, tokens.Data[i + 2]), tokens.Data[i + 3]));
        }

        return result;
    }

    [Theory]
    [InlineData("sealed")]
    [InlineData("keyof")]
    [InlineData("try")]
    [InlineData("catch")]
    [InlineData("finally")]
    public async Task AKeywordIsHighlightedAsOne(string keyword)
    {
        var tokens = await TokensAsync();

        Assert.Equal(Keyword, tokens.First(token => token.Text == keyword).Type);
    }

    [Fact]
    public async Task AKeywordUsedAsAMemberNameIsAPlainName()
    {
        var tokens = await TokensAsync();

        Assert.Equal(Variable, tokens.Last(token => token.Text == "catch").Type);
        Assert.Equal(Function, tokens.Last(token => token.Text == "finally").Type);
    }

    [Fact]
    public async Task NamesAreHighlightedAsWhatTheyStandFor()
    {
        const string source =
            "import { Shape, draw } from \"lib\"\n" +
            "enum Color Red Blue end\n" +
            "class Point implements Shape\n" +
            "    x: number = 1\n" +
            "    get size(): number return self.x end\n" +
            "    function area(scale: number): number return self.x * scale end\n" +
            "    operator [](index: number): number return index end\n" +
            "end\n" +
            "extend Point function double(): number return self.x * 2 end end\n" +
            "local function first<T>(items: T[]): T? return items[1] end\n" +
            "local color: Color = Red\n" +
            "local point: Shape = new Point()\n" +
            "local function show(other: any): string return `{draw(point)} {first({ 1 })}` end\n" +
            "print(color is Color, point:area(1), string.format(\"%s\", show(point)), match color case Color.Blue then 1 case _ then 2 end)\n";
        var tokens = await TokensAsync(source,
            ("src/lib.neb", "export interface Shape\n    function area(scale: number): number\nend\n\nexport function draw(shape: Shape): number\n    return shape:area(1)\nend\n"));

        void AllAre(int type, params string[] names)
        {
            foreach (var name in names)
                Assert.All(tokens.Where(token => token.Text == name), token => Assert.Equal((name, type), (token.Text, token.Type)));
        }

        Assert.Equal([Type, Variable], tokens.Where(token => token.Text == "string").Select(token => token.Type));
        AllAre(Type, "number", "any", "Shape", "Point", "Color");
        AllAre(Function, "area", "double", "draw", "first", "show", "format", "print");
        AllAre(EnumMember, "Red", "Blue");
        AllAre(TypeParameter, "T");
        AllAre(Keyword, "get", "operator", "from", "is");
        AllAre(Variable, "x", "size", "color", "point", "items", "scale");
        Assert.DoesNotContain(tokens, token => token.Text == "self");
    }

    [Fact]
    public async Task AContextualKeywordIsAPlainNameElsewhere()
    {
        var tokens = await TokensAsync("local get = 1\nlocal set = { get = get, type = 2 }\nlocal from, method = set.get, set.type\nprint(from, method)\n");

        Assert.All(tokens.Where(token => token.Text is "get" or "set" or "from" or "method" or "type"), token => Assert.Equal(Variable, token.Type));
    }

    [Theory]
    [InlineData("operator", "local operator = 5\nprint(operator + (1), operator(2), operator[1])\nlocal x = operator - (3)\n")]
    [InlineData("get", "local get, print2 = 1, print\nlocal x = get\nprint2(x)\n")]
    [InlineData("contract", "local contract = 1\nlocal x = contract\nx = 5\n")]
    [InlineData("type", "import type from \"lib\"\nprint(type)\n")]
    [InlineData("from", "local from = print\nfrom \"here\"\n")]
    public async Task AContextualKeywordIsANameInEveryOtherPlace(string name, string source)
    {
        var tokens = await TokensAsync(source);

        Assert.All(tokens.Where(token => token.Text == name), token => Assert.NotEqual(Keyword, token.Type));
    }

    [Fact]
    public async Task ACommentOfSeveralLinesIsHighlightedLineByLine()
    {
        var tokens = await TokensAsync("--[[ first\nsecond\n\n    third ]]\nprint(1)\n");

        Assert.Equal(["--[[ first", "second", "    third ]]"], tokens.Where(token => token.Type == Comment).Select(token => token.Text));
    }

    [Fact]
    public async Task CodeBehindABlockCommentIsHighlighted()
    {
        var tokens = await TokensAsync("--[[ x ]] local a = 1\nprint(a)\n");

        Assert.Equal("--[[ x ]]", Assert.Single(tokens, token => token.Type == Comment).Text);
        Assert.Contains(tokens, token => token is { Text: "local", Type: Keyword });
        Assert.Equal(2, tokens.Count(token => token is { Text: "a", Type: Variable }));
    }

    /// <summary>The positions in the answer for a part of a document count from the start of the document, whatever part is asked for.</summary>
    [Fact]
    public async Task APartOfADocumentHasTheTokensOfTheWholeThere()
    {
        const string source = "local first = 1 --[[ a\nb ]] print(first)\n\nlocal second = \"x\"\nprint(second)\n";
        await using var session = await LspSession.StartAsync(("src/main.neb", source));
        await session.OpenAsync("src/main.neb");
        var whole = Positions((await session.SemanticTokensAsync("src/main.neb"))!);

        Position[] ends = [new(0, 0), new(0, 8), new(0, 40), new(1, 2), new(1, 7), new(2, 0), new(3, 9), new(4, 3), new(5, 0)];
        foreach (var start in ends)
        {
            foreach (var end in ends.Where(end => end > start))
            {
                var part = Positions((await session.SemanticTokensAsync("src/main.neb", new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(start, end)))!);

                Assert.Equal(whole.Where(token => token.Start < end && new Position(token.Start.Line, token.Start.Character + token.Length) > start), part);
            }
        }
    }

    private static List<(Position Start, int Length, int Type)> Positions(SemanticTokens tokens)
    {
        var positions = new List<(Position, int, int)>();
        var (line, character) = (0, 0);
        for (var index = 0; index < tokens.Data.Length; index += 5)
        {
            character = tokens.Data[index] == 0 ? character + tokens.Data[index + 1] : tokens.Data[index + 1];
            line += tokens.Data[index];
            positions.Add((new Position(line, character), tokens.Data[index + 2], tokens.Data[index + 3]));
        }

        return positions;
    }
}
