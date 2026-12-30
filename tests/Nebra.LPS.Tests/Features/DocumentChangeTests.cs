using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Client;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

/// <summary>An editor may send several changes of a document at once.</summary>
public sealed class DocumentChangeTests
{
    private const string Main = "src/main.neb";

    [Fact]
    public async Task TheLastOfSeveralChangesCounts()
    {
        await using var session = await LspSession.StartAsync((Main, "local a = 1\nprint(a)\n"));
        await session.OpenAsync(Main);

        var published = session.NextDiagnostics(Main);
        session.Client.TextDocument.DidChangeTextDocument(new DidChangeTextDocumentParams
        {
            TextDocument = new OptionalVersionedTextDocumentIdentifier { Uri = session.Uri(Main), Version = 2 },
            ContentChanges = new Container<TextDocumentContentChangeEvent>(
                new TextDocumentContentChangeEvent { Text = "local a = 2\nprint(a)\n" },
                new TextDocumentContentChangeEvent { Text = "local a: number = \"last\"\nprint(a)\n" })
        });

        Assert.Contains(await published, diagnostic => DiagnosticCodes.Parse(diagnostic.Code?.String) == Nebra.Diagnostics.DiagnosticCode.ErrTypeMismatch);
    }
}
