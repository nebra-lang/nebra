using Nebra.IR;
using Nebra.LPS.Tests.Harness;
using Nebra.Syntax;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Lua takes <c>\r</c> as the end of a line as well, and <c>\r\n</c> and <c>\n\r</c> as one.</summary>
public sealed class LineEndTests
{
    public static TheoryData<string> LineEnds => ["\n", "\r\n", "\r", "\n\r"];

    [Theory]
    [InlineData("a\nb\r\nc", "a\nb\r\nc", "a\nb\r\nc")]
    [InlineData("a\rb\r", "a\nb\n", "a\nb\n")]
    [InlineData("a\n\rb", "a\r\nb", "a\n\nb")]
    [InlineData("a\r\r\nb", "a\n\r\nb", "a\n\r\nb")]
    [InlineData("a\r\n\rb", "a\r\n\nb", "a\r\n\nb")]
    [InlineData("a\n\r\nb", "a\r\n\nb", "a\n\r\nb")]
    public void EveryLineEndIsCountedOnce(string text, string inLua, string inEditors)
    {
        Assert.Equal(inLua, Nebra.Syntax.LineEnds.AsLuaCounts(text));
        Assert.Equal(inEditors, Nebra.Syntax.LineEnds.AsEditorsCount(text));
        Assert.Equal(inLua, SourceEncoding.Decode(System.Text.Encoding.UTF8.GetBytes(text)));
    }

    [Theory]
    [MemberData(nameof(LineEnds))]
    public void AMistakeIsReportedOnItsLine(string lineEnd)
    {
        using var project = new CommandLine(("nebra.toml", ""), ("src/main.neb", $"local a = 1{lineEnd}print(a){lineEnd}local b: number = \"s\"{lineEnd}print(b){lineEnd}"));

        var (exitCode, _, error) = project.Run("build");

        Assert.Equal(1, exitCode);
        Assert.Contains("main.neb:3:7", error);
        Assert.Contains("3 | local b: number = \"s\"\n", error.Replace("\r\n", "\n"));
    }

    [Theory]
    [MemberData(nameof(LineEnds))]
    public void ASyntaxErrorIsReportedOnItsLine(string lineEnd)
    {
        using var project = new CommandLine(("nebra.toml", ""), ("src/main.neb", $"print(1){lineEnd}{lineEnd}local = 5{lineEnd}"));

        var (exitCode, _, error) = project.Run("build");

        Assert.Equal(1, exitCode);
        Assert.Contains("main.neb:3:7", error);
    }

    [Theory]
    [MemberData(nameof(LineEnds))]
    public void AProgramRunsAsWithEveryOtherLineEnd(string lineEnd)
    {
        var source = string.Join(lineEnd,
            "#!/usr/bin/env nebra", "-- a comment", "print(\"code\") -- another", "print([[", "first", "second]])", "print(\"one\\", "two\")", "local n = 1", "print(`n {n}", "end`)", "--[[ long", "comment ]] print(\"after\")",
            "error(\"stop\")", "");
        using var project = new CommandLine(("nebra.toml", ""), ("src/main.neb", source));

        var (exitCode, output, error) = project.Run("run");

        Assert.Equal(1, exitCode);
        Assert.Equal("code\nfirst\nsecond\none\ntwo\nn 1\nend\nafter\n", output);
        Assert.Contains("main.neb:14: stop", error);
    }

    [Theory]
    [MemberData(nameof(LineEnds))]
    public void ADocCommentHasItsLines(string lineEnd)
    {
        var build = ProjectBuild.Run(_ => { }, ("src/main.neb", string.Join(lineEnd, "--- Adds one.", "--- Slowly.", "--- @param value the number", "export function raise(value: number): number", "    return value + 1", "end", "")));

        Assert.Empty(build.Errors);
        var file = Assert.Single(build.Compiler.Packages.Values.SelectMany(package => package.Files), file => file.Filename!.EndsWith("main.neb", StringComparison.Ordinal));
        var function = Assert.IsType<FunctionDecl>(Assert.Single(file.Hir.Body.OfType<ExportStmt>()).Declaration);
        Assert.Equal(4, function.Span.StartLn);
        Assert.Equal(["Adds one.", "Slowly."], function.Doc!.Summary.Split('\n'));
        Assert.Equal("the number", Assert.Single(function.Doc.Params).Description);
    }
}
