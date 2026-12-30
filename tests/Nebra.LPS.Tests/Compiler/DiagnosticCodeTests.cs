using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class DiagnosticCodeTests
{
    public static TheoryData<DiagnosticCode> AllCodes()
    {
        var codes = new TheoryData<DiagnosticCode>();
        foreach (var code in Enum.GetValues<DiagnosticCode>())
        {
            codes.Add(code);
        }

        return codes;
    }

    /// <summary>
    /// Every message and help text goes through <see cref="string.Format(string, object[])"/>, so
    /// a stray brace throws at the moment the diagnostic is reported. For a syntax error that
    /// happens inside the parser's error listener and aborts the whole parse.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllCodes))]
    public void EveryCodeFormatsItsMessageAndHelp(DiagnosticCode code)
    {
        var bag = new DiagnosticsBag();
        var arguments = Enumerable.Range(0, 8).Select(index => (object)$"arg{index}").ToArray();

        bag.Report(TextSpan.Empty, code, arguments);

        var diagnostic = Assert.Single(bag.Diagnostics);
        Assert.DoesNotMatch("[\u2013\u2014]", diagnostic.Message + diagnostic.Help);
    }

    [Fact]
    public void EveryCodeIsReportedSomewhere()
    {
        var compiler = Path.Combine(RepositoryRoot(), "compiler");
        var sources = Directory.EnumerateFiles(compiler, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && Path.GetFileName(file) != "DiagnosticCode.cs")
            .Select(File.ReadAllText);
        var reported = sources.SelectMany(source => Regex.Matches(source, @"DiagnosticCode\.(\w+)")).Select(match => match.Groups[1].Value).ToHashSet();

        Assert.Empty(Enum.GetNames<DiagnosticCode>().Where(name => !reported.Contains(name)));
    }

    private static string RepositoryRoot([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../.."));
}
