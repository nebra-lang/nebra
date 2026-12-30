using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>The functions of the string library as methods of strings in the editor.</summary>
public sealed class StringMethodEditorTests
{
    [Fact]
    public async Task ColonOnAStringOffersTheStringLibrary()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "extend string\n    function shout(): string\n        return self .. \"!\"\n    end\nend\n\nlocal name: string = \"a\"\nprint(name:{|cursor|})\n"));

        await session.OpenAsync("src/main.neb");
        var items = await session.CompletionItemsAsync("cursor");

        Assert.Contains(items, item => item.Label == "shout");
        Assert.Equal("(n: number, sep: string | nil = ...) -> string", Assert.Single(items, item => item.Label == "rep").Detail);
    }

    [Fact]
    public async Task HoverAndSignatureHelpShowTheStringFunction()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local name = \"abc\"\nprint(name:{|method|}sub({|argument|}1, 2))\n"));

        await session.OpenAsync("src/main.neb");
        var help = await session.SignatureHelpAsync("argument");

        Assert.Contains("function StringLib.sub(s: string, i: number", await session.HoverAsync("method"));
        Assert.NotNull(help);
        Assert.StartsWith("sub(i: number, j: number", help.Signatures.First().Label);
        Assert.Equal(["i:", "j:"], (await session.InlayHintsAsync("src/main.neb")).Select(hint => hint.Label).Where(label => label is "i:" or "j:" or "s:"));
    }

    [Fact]
    public async Task AnExtensionOfTheSameNameIsShownInsteadOfTheLibrary()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "extend string\n    function upper(): string\n        return self\n    end\nend\n\nlocal name: string = \"a\"\nprint(name:{|method|}upper())\n"));

        await session.OpenAsync("src/main.neb");

        Assert.Contains("-- extension", await session.HoverAsync("method"));
    }
}
