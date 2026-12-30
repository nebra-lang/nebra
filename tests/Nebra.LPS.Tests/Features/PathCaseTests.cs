using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

/// <summary>Linux tells <c>Player.neb</c> and <c>player.neb</c> apart, and so does the server there.</summary>
public sealed class PathCaseTests
{
    [Fact]
    public async Task FilesWhoseNamesDifferInCaseAreTwoFiles()
    {
        if (!OperatingSystem.IsLinux()) return;

        await using var session = await LspSession.StartAsync(
            ("src/Player.neb", "export function {|upper|}upper(): number\n    return 1\nend\n"),
            ("src/player.neb", "export function {|lower|}lower(): string\n    return \"a\"\nend\n"),
            ("src/main.neb", "import { upper } from \"Player\"\nimport { lower } from \"player\"\nlocal count: number = {|useUpper|}upper()\nlocal text: string = {|useLower|}lower()\nprint(count, text)\n"));

        Assert.Empty(await session.OpenAsync("src/main.neb"));
        Assert.Equal([session.Location("upper")], await session.DefinitionAsync("useUpper"));
        Assert.Equal([session.Location("lower")], await session.DefinitionAsync("useLower"));
        Assert.Contains(await session.ReferencesAsync("useLower", includeDeclaration: true), location => location == session.Location("lower"));
    }
}
