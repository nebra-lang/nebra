using Nebra.LPS.Tests.Harness;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS.Tests.Features;

/// <summary>Refactorings are offered only while the whole file parses, as they have to know everything it does.</summary>
public sealed class RefactoringOfBrokenFileTests
{
    private const string Program = "local function run(count: number): number\n    local {|inline|}half = count / 2\n    print({|start|}count + 1{|end|}, half)\n    return count\nend\nprint(run(1))\n";

    [Theory]
    [InlineData("", 1)]
    [InlineData("function :\n", 0)]
    [InlineData("local broken =\n", 0)]
    [InlineData("print(1\n", 0)]
    public async Task ExtractAndInlineNeedAFileThatParses(string end, int offered)
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", Program + end));
        await session.OpenAsync("src/main.neb");

        var extract = await session.CodeActionsAtAsync("start", "end");
        var inline = await session.CodeActionsAtAsync("inline");

        Assert.Equal(offered, extract.Count(action => action.Kind == CodeActionKind.RefactorExtract));
        Assert.Equal(offered, inline.Count(action => action.Kind == CodeActionKind.RefactorInline));
    }
}
