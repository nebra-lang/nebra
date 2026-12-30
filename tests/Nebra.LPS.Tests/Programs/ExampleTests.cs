using System.Runtime.CompilerServices;

namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// The larger projects in <c>examples</c> compile without a diagnostic and print the text in
/// <c>test/examples</c> on every target, as written, mangled and minified.
/// </summary>
public sealed class ExampleTests
{
    private static string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../.."));

    public static TheoryData<string, string> Examples()
    {
        var examples = new TheoryData<string, string>();
        foreach (var output in Directory.EnumerateFiles(Path.Combine(Root(), "test/examples"), "*.txt").Order(StringComparer.Ordinal))
            foreach (var target in new[] { "5.1", "5.2", "5.3", "5.4", "jit" })
                examples.Add(Path.GetFileNameWithoutExtension(output), target);
        return examples;
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void AnExamplePrintsTheSameOnEveryTarget(string name, string target)
    {
        var expected = File.ReadAllText(Path.Combine(Root(), "test/examples", name + ".txt"));
        var problems = LuaProgram.LoadProject(Path.Combine(Root(), "examples", name), expected).Check(target);
        Assert.True(problems == "", problems);
    }
}
