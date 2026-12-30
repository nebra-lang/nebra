using Nebra.LPS.Tests.Harness;
using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;

namespace Nebra.LPS.Tests.Features;

/// <summary>"Compile this file" writes what a build of that file writes and says so.</summary>
public sealed class CompileCommandTests
{
    internal static async Task<ShowMessageParams> CompileAsync(LspSession session, string path)
    {
        await session.Client.Workspace.ExecuteCommand(new ExecuteCommandParams
        {
            Command = "nebra.compileFile",
            Arguments = new JArray(session.Uri(path).ToString())
        });
        return await session.NextMessageAsync();
    }

    [Fact]
    public async Task TheLuaOfTheFileAndItsImportsIsWritten()
    {
        await using var session = await LspSession.StartAsync(
            ("src/game/main.neb", "import { greet } from \"game/text\"\nprint(greet())\n"),
            ("src/game/text.neb", "export function greet(): string\n    return \"hello\"\nend\n"),
            ("src/other.neb", "print(\"other\")\n"));

        var message = await CompileAsync(session, "src/game/main.neb");

        Assert.Equal(MessageType.Info, message.Type);
        Assert.Equal($"Compiled 'main.neb' to '{Path.Combine("out", "game", "main.lua")}'.", message.Message);
        Assert.Contains("greet()", File.ReadAllText(session.FullPath("out/game/main.lua")));
        Assert.Contains("hello", File.ReadAllText(session.FullPath("out/game/text.lua")));
        Assert.False(File.Exists(session.FullPath("out/other.lua")));
    }

    [Fact]
    public async Task TheTextInTheEditorIsCompiled()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "print(\"saved\")\n"));
        await session.OpenAsync("src/main.neb");
        await session.ChangeAsync("src/main.neb", "print(\"edited\")\n", version: 2);

        await CompileAsync(session, "src/main.neb");

        Assert.Contains("edited", File.ReadAllText(session.FullPath("out/main.lua")));
    }

    [Fact]
    public async Task NothingIsWrittenForAFileWithErrors()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb", "local a: number = 1\nlocal b: number = \"text\"\n"));

        var message = await CompileAsync(session, "src/main.neb");

        Assert.Equal(MessageType.Error, message.Type);
        Assert.StartsWith("'main.neb' was not compiled: ", message.Message);
        Assert.EndsWith($" in {Path.Combine("src", "main.neb")}, line 2", message.Message);
        Assert.False(Directory.Exists(session.FullPath("out")));
    }

    [Fact]
    public async Task AFileWithoutOutputIsNotCalledCompiled()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", "name = \"test\"\nannotations = [\"annotations\"]\n"),
            ("src/types.d.neb", "declare limit: number\n"),
            ("annotations/mark.neb", "@annotation({ name = \"mark\" })\nfunction mark(target: any): any\n    return target\nend\n"));

        foreach (var file in new[] { "src/types.d.neb", "annotations/mark.neb" })
        {
            var message = await CompileAsync(session, file);
            Assert.Equal(MessageType.Error, message.Type);
            Assert.EndsWith("It has no output of its own.", message.Message);
        }
    }

    [Fact]
    public async Task AFolderWithoutAConfigurationIsBuiltLikeOnTheCommandLine()
    {
        await using var session = await LspSession.StartAsync(["folder"], ("folder/scripts/tool.neb", "print(\"tool\")\n"));

        var message = await CompileAsync(session, "folder/scripts/tool.neb");

        Assert.Equal($"Compiled 'tool.neb' to '{Path.Combine("out", "tool.lua")}'.", message.Message);
        Assert.True(File.Exists(session.FullPath("folder/out/tool.lua")));
    }
}
