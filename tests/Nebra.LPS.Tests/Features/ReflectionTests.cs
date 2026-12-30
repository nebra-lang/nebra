using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

public sealed class ReflectionTests
{
    private static string Config(string mode) =>
        $"name = \"app\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\noutput = \"out\"\n\n[reflection]\nmode = \"{mode}\"\n";

    private const string Types = """
        class Player
        end

        @reflectable
        class Item
        end

        """;

    [Fact]
    public async Task IdsArePassedToReflectionWithCompletion()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config("all")), ("src/main.neb", Types + "print(reflect.get(\"{|id|}\"))\n"));
        await session.OpenAsync("src/main.neb");

        var labels = await session.CompletionLabelsAsync("id");

        Assert.Contains("main::Player", labels);
        Assert.Contains("main::Item", labels);
    }

    [Fact]
    public async Task AnIdThatNamesNothingIsReported()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config("all")), ("src/main.neb", Types + "print(reflect.get(\"main::Plyer\"), reflect.get(\"main::Player\"))\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");

        var warning = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCode.WarnUnknownReflectionId, DiagnosticCodes.Parse(warning.Code?.String));
        Assert.Contains("main::Plyer", warning.Message);
    }

    [Fact]
    public async Task OnlyMarkedDeclarationsCountWhenReflectionIsAnnotated()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config("annotated")), ("src/main.neb", Types + "print(reflect.Of(Player), reflect.Of(Item), reflect.get(\"{|id|}\"))\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");

        var warning = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCode.WarnNotReflected, DiagnosticCodes.Parse(warning.Code?.String));
        Assert.Contains("Player", warning.Message);

        var labels = await session.CompletionLabelsAsync("id");
        Assert.Contains("main::Item", labels);
        Assert.DoesNotContain("main::Player", labels);
    }

    [Fact]
    public async Task UsingReflectionWhileItIsOffIsReported()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config("none")), ("src/main.neb", "print(reflect.classes())\n"));

        var diagnostics = await session.OpenAsync("src/main.neb");

        Assert.Equal(DiagnosticCode.WarnReflectionDisabled, DiagnosticCodes.Parse(Assert.Single(diagnostics).Code?.String));
    }

    [Fact]
    public async Task AVariableNamedReflectIsNotTheLibrary()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config("none")), ("src/main.neb", "local function lookup(): string\n    local reflect = { get = function(id: string): string return id end }\n    return reflect.get(\"x\")\nend\n\nprint(lookup())\n"));

        Assert.Empty(await session.OpenAsync("src/main.neb"));
    }

    [Fact]
    public async Task HoverOverAnIdShowsWhatItNames()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config("all")), ("src/main.neb", Types + "print(reflect.get({|id|}\"main::Player\"))\n"));
        await session.OpenAsync("src/main.neb");

        var hover = await session.HoverAsync("id");

        Assert.Contains("class Player", hover);
        Assert.Contains("Registered as `main::Player`", hover);
    }

    [Fact]
    public async Task ATypeOfAFunctionIsKnownButNotOfferedByItsId()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config("all")),
            ("src/main.neb", "do\n    class Inner\n    end\n    print(reflect.{|of|}Of(Inner))\nend\nprint(reflect.get(\"{|id|}\"))\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Contains("Registered as `main::Inner@2:11`", await session.HoverAsync("of"));
        Assert.DoesNotContain(await session.CompletionLabelsAsync("id"), label => label.Contains("Inner"));
    }

    [Fact]
    public async Task IdsFollowTheModulePathOfTheirFile()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", Config("all")),
            ("src/Client/Index.neb", "class Hud\nend\n\nprint(reflect.get(\"{|id|}\"))\n"),
            ("src/Server/Index.neb", "class Hud\nend\n\nprint(1)\n"));

        await session.OpenAsync("src/Client/Index.neb");
        var labels = await session.CompletionLabelsAsync("id");

        Assert.Contains("Client/Index::Hud", labels);
        Assert.Contains("Server/Index::Hud", labels);
    }

    [Fact]
    public async Task ATypeOfADependencyIsNamedAfterTheModuleItIsDeclaredIn()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", Config("all")),
            ("nebra_modules/widgets/nebra.toml", "name = \"widgets\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\noutput = \"out\"\n"),
            ("nebra_modules/widgets/src/widgets.d.neb", "declare module \"ui/Button\"\n    class Button\n    end\nend\n"),
            ("src/main.neb", "import { Button } from \"ui/Button\"\n\nprint(reflect.{|of|}Of(Button))\n"));

        await session.OpenAsync("src/main.neb");

        Assert.Contains("ui/Button::Button", await session.HoverAsync("of") ?? "");
    }
}
