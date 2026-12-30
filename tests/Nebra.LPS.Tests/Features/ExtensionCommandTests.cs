using System.Text.RegularExpressions;
using Nebra.LPS.Handlers;
using Nebra.LPS.Tests.Harness;
using Newtonsoft.Json.Linq;

namespace Nebra.LPS.Tests.Features;

/// <summary>
/// The client of VS Code registers the commands the server announces. When the extension has
/// registered one of them before, the client stops there and features go missing at random.
/// </summary>
public sealed class ExtensionCommandTests
{
    private static readonly HashSet<string> Registered = ExtensionFiles.Sources()
        .SelectMany(source => Regex.Matches(source, @"registerCommand\(\s*""([^""]+)""|\{ id: ""([^""]+)""").Select(match => match.Groups[1].Value + match.Groups[2].Value))
        .ToHashSet();

    private static readonly HashSet<string> Contributed = JObject.Parse(ExtensionFiles.Read("package.json"))["contributes"]!["commands"]!
        .Select(command => (string)command["command"]!)
        .ToHashSet();

    [Fact]
    public void ACommandOfTheServerIsLeftToTheClient()
    {
        Assert.DoesNotContain(ExecuteCompileCommandHandler.CommandName, Registered);
        Assert.Contains(ExecuteCompileCommandHandler.CommandName, Contributed);
    }

    [Fact]
    public void EveryOtherContributedCommandIsRegisteredByTheExtension()
    {
        Assert.Superset(Contributed.Except([ExecuteCompileCommandHandler.CommandName]).ToHashSet(), Registered);
        Assert.Contains(CodeLensHandler.RunTestCommand, Registered);
    }
}
