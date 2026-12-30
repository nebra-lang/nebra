using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.JsonRpc.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

/// <summary>Every request gets an answer for code that is not finished or not meant for the compiler at all.</summary>
public sealed class BrokenCodeTests
{
    private const string Declarations = "local value = 1\nlocal function add(first: number, second: number): number return first + second end\n";

    public static TheoryData<string> Unfinished => new(
        "local x = 1 +", "local a = value ..", "if value == then end", "function f() return value + end", "local x = (1 + )", "value ??",
        "value = 1 and", "local x = 1 <<", "local x = -", "local x = value[]", "local x = value[", "local x = 1 as", "local x = 1 is",
        "++", "~~", "5++", "local z = add(1, )", "local z = add(, 1)", "add(1,", "new", "new Missing(", "value.", "value:", "for", "for i = 1,",
        "match value case", "local function", "class", "class A extends", "enum", "import", "import {", "import { a } from", "export", "@", "@value(",
        "local x = `{", "local x = `{value", "local x = \"", "--[[", "function f(a: ", "local x: ", "local x: {", "extend", "try", "catch", "goto",
        "local x = 5😀", "😀", "local x = `{5😀}`", "\ud83d", "local x = \"😀\" .. value.", "\0", "}", ")", "end", "end end end");

    [Theory]
    [MemberData(nameof(Unfinished))]
    public async Task EveryRequestIsAnswered(string code)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Declarations + code + "{|cursor|}"));
        await session.OpenAsync("src/main.neb");

        await RequestEverythingAsync(session);
        Assert.Contains("number", await HoverAtStartAsync(session));
    }

    [Fact]
    public async Task ACharacterOutsideOfTheBasicPlaneIsReportedWhereItIs()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "local s = \"😀\"\nlocal t = 5{|here|}😀\nprint(s, t)\n"));

        var diagnostic = Assert.Single(await session.OpenAsync("src/main.neb"));

        Assert.Equal("E0005", diagnostic.Code?.String);
        Assert.Contains("😀", diagnostic.Message);
        Assert.Equal(session.Location("here").Line, diagnostic.Range.Start.Line);
        Assert.Equal(session.Location("here").Character, diagnostic.Range.Start.Character);
        Assert.Equal(2, diagnostic.Range.End.Character - diagnostic.Range.Start.Character);
    }

    [Fact]
    public async Task TheHintsAroundAMissingArgumentStay()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Declarations + "add({|before|}3, 4)\nlocal z = add({|first|}1, )\n"));
        await session.OpenAsync("src/main.neb");

        var hints = (await session.InlayHintsAsync("src/main.neb")).Where(hint => hint.Label == "first:").Select(hint => hint.Location);
        Assert.Equal([session.Location("before"), session.Location("first")], hints);
    }

    public static TheoryData<string> Deep => new(
        "local r = " + string.Join(" + ", Enumerable.Repeat("value", 3500)),
        "local r = " + string.Join(" .. ", Enumerable.Repeat("value", 3500)),
        "class O\n    function f(): O return self end\nend\nlocal r = new O()" + string.Concat(Enumerable.Repeat(":f()", 3000)),
        string.Concat(Enumerable.Repeat("do ", 3000)) + "print(1)" + string.Concat(Enumerable.Repeat(" end", 3000)),
        "local r = " + new string('(', 3000) + "1" + new string(')', 3000),
        "local r = " + new string('{', 3000),
        "local r = `{" + new string('(', 3000) + "}`",
        "local r: " + string.Concat(Enumerable.Repeat("{ x: ", 3000)) + "number" + string.Concat(Enumerable.Repeat(" }", 3000)));

    [Theory]
    [MemberData(nameof(Deep))]
    public async Task VeryDeepCodeDoesNotEndTheServer(string code)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Declarations + "print(value)\n"));
        await session.OpenAsync("src/main.neb");
        await session.ChangeAsync("src/main.neb", Declarations + code + "\n{|cursor|}", 2);

        await RequestEverythingAsync(session);

        await session.ChangeAsync("src/main.neb", Declarations + "local other: number = \"text\"{|cursor|}\n", 3);
        Assert.Contains("number", await HoverAtStartAsync(session));
    }

    private static async Task<string?> HoverAtStartAsync(LspSession session)
    {
        var hover = await session.Client.TextDocument.RequestHover(new HoverParams { TextDocument = Document(session), Position = new Position(0, 7) });
        return hover?.Contents.MarkupContent?.Value;
    }

    private static TextDocumentIdentifier Document(LspSession session) => new(session.Uri("src/main.neb"));

    private static async Task RequestEverythingAsync(LspSession session)
    {
        var document = Document(session);
        var cursor = session.Location("cursor");
        var position = new Position(cursor.Line, cursor.Character);
        var client = session.Client.TextDocument;

        await session.CompletionItemsAsync("cursor");
        await session.SignatureHelpAsync("cursor");
        await session.HoverAsync("cursor");
        await session.DefinitionAsync("cursor");
        await session.TypeDefinitionAsync("cursor");
        await session.ImplementationAsync("cursor");
        await session.ReferencesAsync("cursor", true);
        await session.SelectionChainAsync("cursor");
        await session.PrepareCallHierarchyAsync("cursor");
        await session.PrepareTypeHierarchyAsync("cursor");
        await session.FoldingRangesAsync("src/main.neb");
        await session.InlayHintsAsync("src/main.neb");
        await client.RequestDocumentHighlight(new DocumentHighlightParams { TextDocument = document, Position = position });
        await client.RequestDocumentSymbol(new DocumentSymbolParams { TextDocument = document });
        await client.RequestCodeLens(new CodeLensParams { TextDocument = document });
        await client.RequestSemanticTokensFull(new SemanticTokensParams { TextDocument = document });
    }
}
