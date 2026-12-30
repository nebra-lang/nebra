using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

public sealed class HoverTests
{
    [Fact]
    public async Task HoverOverALocalShowsItsType()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local answer: number = 42\nprint({|use|}answer)\n"));

        await session.OpenAsync("src/main.neb");
        var hover = await session.HoverAsync("use");

        Assert.NotNull(hover);
        Assert.Contains("number", hover);
    }

    [Fact]
    public async Task HoverOverAParameterTypedByTheExpectedFunctionShowsThatType()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local function on(callback: (number) -> nil): nil\n    callback(1)\nend\n\non(function(delta)\n    print({|use|}delta)\nend)\n"));

        await session.OpenAsync("src/main.neb");
        var hover = await session.HoverAsync("use");

        Assert.NotNull(hover);
        Assert.Contains("number", hover);
    }

    [Fact]
    public async Task ParametersWithoutATypeAreShownToTakeAnything()
    {
        const string source = "local function {|function|}log(text: string, ...): nil\n    print(text, ...)\nend\nclass Box\n    constructor(...)\n    end\n    function {|method|}add(...): nil\n    end\n    static function {|static|}make(...): nil\n    end\nend\ninterface Sink\n    method {|interface|}write(...)\nend\nlocal {|value|}count = function(...) end\nlog(\"a\", 1)\n{|call|}log(\"a\")\n{|new|}new {|class|}Box(1)\ncount()\n";
        await using var session = await LspSession.StartAsync(("src/main.neb", source));
        await session.OpenAsync("src/main.neb");

        foreach (var marker in (string[])["function", "method", "static", "interface", "value", "call"])
        {
            var hover = await session.HoverAsync(marker);
            Assert.True(hover?.Contains("...: any)") == true, $"{marker}: {hover}");
        }

        Assert.DoesNotContain("any[]", await session.HoverAsync("class") ?? "");
    }

    [Fact]
    public async Task HoverOverAFunctionCallShowsItsSignature()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb",
                "local function add(a: number, b: number): number\n    return a + b\nend\n\nprint({|call|}add(1, 2))\n"));

        await session.OpenAsync("src/main.neb");
        var hover = await session.HoverAsync("call");

        Assert.NotNull(hover);
        Assert.Contains("add", hover);
        Assert.Contains("a: number", hover);
    }

    [Fact]
    public async Task HoverOverAMethodShowsItsSignature()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb",
                "class Counter\n    value: number = 0\n\n    function bump(by: number): number\n        self.value = self.value + by\n        return self.value\n    end\nend\n\nlocal counter = new Counter()\nprint(counter:{|method|}bump(2))\n"));

        await session.OpenAsync("src/main.neb");
        var hover = await session.HoverAsync("method");

        Assert.NotNull(hover);
        Assert.Contains("bump", hover);
        Assert.Contains("by: number", hover);
    }

    [Fact]
    public async Task HoverOverAnImportedFunctionShowsItsSignature()
    {
        await using var session = await LspSession.StartAsync(
            ("src/lib.neb", "export function greet(name: string): string\n    return \"hi \" .. name\nend\n"),
            ("src/main.neb", "import { greet } from \"lib\"\n\nprint({|call|}greet(\"ada\"))\n"));

        await session.OpenAsync("src/main.neb");
        var hover = await session.HoverAsync("call");

        Assert.NotNull(hover);
        Assert.Contains("name: string", hover);
    }

    [Fact]
    public async Task HoverSeesUnsavedChangesInAnImportedFile()
    {
        await using var session = await LspSession.StartAsync(
            ("src/lib.neb", "export function greet(name: string): string\n    return \"hi \" .. name\nend\n"),
            ("src/main.neb", "import { greet } from \"lib\"\n\nprint({|call|}greet(\"ada\"))\n"));

        await session.OpenAsync("src/lib.neb");
        await session.OpenAsync("src/main.neb");
        session.SendChange("src/lib.neb", "export function greet(name: string, punctuation: string = \"!\"): string\n    return \"hi \" .. name .. punctuation\nend\n", 2);

        var hover = await session.HoverAsync("call");

        Assert.NotNull(hover);
        Assert.Contains("punctuation", hover);
    }

    [Fact]
    public async Task HoverOverAnEnumMemberShowsItsValue()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "enum Test\n    Krass\n    Mega = 5\n    Ultra\nend\n\nprint(Test.{|first|}Krass, Test.{|last|}Ultra)\n"));

        await session.OpenAsync("src/main.neb");

        Assert.Contains("Test.Krass = 0", await session.HoverAsync("first"));
        Assert.Contains("Test.Ultra = 6", await session.HoverAsync("last"));
    }

    [Fact]
    public async Task HoverOverAnEnumListsItsMembersWithTheirValues()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "enum State\n    Active = \"ACTIVE\"\n    Idle = \"IDLE\"\nend\n\nprint({|enum|}State.Active)\n"));

        await session.OpenAsync("src/main.neb");
        var hover = await session.HoverAsync("enum");

        Assert.Contains("Active = \"ACTIVE\"", hover);
        Assert.Contains("Idle = \"IDLE\"", hover);
    }

    [Fact]
    public async Task HoverOverAClassListsItsPublicMembersAndItsDocumentation()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", """
                --- A player in the game.
                class Player
                    health: number = 100
                    protected secret: string = "x"

                    function heal(amount: number): number
                        return self.health + amount
                    end
                end

                local player = new {|class|}Player()
                print({|local|}player)
                """));

        await session.OpenAsync("src/main.neb");
        var hover = await session.HoverAsync("class");

        Assert.Contains("health: number", hover);
        Assert.Contains("function heal(amount: number): number", hover);
        Assert.DoesNotContain("secret", hover);
        Assert.DoesNotContain("self", hover);
        Assert.Contains("A player in the game.", hover);
        Assert.Contains("local player: Player", await session.HoverAsync("local"));
    }

    [Fact]
    public async Task HoverOverAMemberShowsItsDocumentationWhereItIsUsedAndDeclared()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", """
                class Player
                    --- Heals the player.
                    --- @param amount number how much to heal
                    function {|declared|}heal(amount: number): number
                        return amount
                    end
                end

                local player = new Player()
                print(player:{|used|}heal(5))
                """));

        await session.OpenAsync("src/main.neb");

        foreach (var marker in new[] { "declared", "used" })
        {
            var hover = await session.HoverAsync(marker);
            Assert.Contains("function Player:heal(amount: number): number", hover);
            Assert.Contains("Heals the player.", hover);
            Assert.Contains("how much to heal", hover);
        }
    }

    [Fact]
    public async Task HoverOverALibraryFunctionShowsItsDocumentationAndSide()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", "name = \"lps-test\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\noutput = \"out\"\nglobals = [\"types\"]\n"),
            ("types/api.d.neb", "--- Kicks a player from the server.\n@side(server)\ndeclare function kick(reason: string): nil\n"),
            ("src/main.neb", "{|call|}kick(\"bye\")\n"));

        await session.OpenAsync("src/main.neb");
        var hover = await session.HoverAsync("call");

        Assert.Contains("declare function kick(reason: string): nil", hover);
        Assert.Contains("runs on the **server**", hover);
        Assert.Contains("Kicks a player from the server.", hover);
    }

    [Fact]
    public async Task HoverTellsFunctionMembersFromMethods()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "print(string.{|function|}upper(\"x\"))\n"));

        await session.OpenAsync("src/main.neb");

        var hover = await session.HoverAsync("function");

        Assert.Contains("function StringLib.upper(s: string): string", hover);
        Assert.Contains("Returns a copy with every lowercase letter turned uppercase.", hover);
    }

    [Fact]
    public async Task HoverShowsTheDocumentationOfStandardLibraryMethods()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb", "local file = io.open(\"data.txt\")\nif file ~= nil then\n    print(file:{|method|}read(\"a\"))\nend\n"));

        await session.OpenAsync("src/main.neb");
        var hover = await session.HoverAsync("method");

        Assert.DoesNotContain("method IoFile:read(...: any): any", hover);
        Assert.Contains("method IoFile:read(format: \"a\" | \"*a\"): string", hover);
        Assert.Contains("Reads everything that is left from the file.", hover);
    }

    [Fact]
    public async Task TheSideLeavesTheHoverWhenSideMarkersAreOff()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", "name = \"lps-test\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\noutput = \"out\"\nglobals = [\"types\"]\n"),
            ("types/api.d.neb", "@side(server)\ndeclare function kick(reason: string): nil\n"),
            ("src/main.neb", "{|call|}kick(\"bye\")\n"));

        await session.OpenAsync("src/main.neb");
        Assert.Contains("runs on the **server**", await session.HoverAsync("call"));

        session.ChangeSettings(Newtonsoft.Json.Linq.JObject.Parse("{ \"sideMarkers\": \"off\" }"));

        for (var attempt = 0; attempt < 50 && (await session.HoverAsync("call"))!.Contains("runs on"); attempt++)
        {
            await Task.Delay(100);
        }

        Assert.DoesNotContain("runs on", await session.HoverAsync("call"));
    }

    [Fact]
    public async Task HoverOverAStaticFieldReachedByNameShowsItsType()
    {
        await using var session = await LspSession.StartAsync(
            ("src/main.neb",
                "class Registry\n    static count: number = 0\n\n    static function next(): number\n        return {|use|}count + 1\n    end\nend\n\nprint(Registry.next())\n"));

        await session.OpenAsync("src/main.neb");
        var hover = await session.HoverAsync("use");

        Assert.NotNull(hover);
        Assert.Contains("count", hover);
        Assert.Contains("number", hover);
    }

    [Fact]
    public async Task HoverOverAClassOrInterfaceListsEveryOverload()
    {
        await using var session = await LspSession.StartAsync(("src/main.neb",
            """
            class {|class|}Box
                function put(a: number): nil print(a) end
                function put(a: string, b: string): nil print(a, b) end
                static function make(a: number): nil print(a) end
                static function make(a: string): nil print(a) end
            end
            interface {|interface|}Runner
                method go(a: number): nil
                method go(a: string): nil
            end
            """));
        await session.OpenAsync("src/main.neb");

        var box = await session.HoverAsync("class");
        foreach (var line in new[] { "    function put(a: number): nil", "    function put(a: string, b: string): nil", "    static function make(a: number): nil", "    static function make(a: string): nil" })
            Assert.Contains(line, box);

        var runner = await session.HoverAsync("interface");
        Assert.Contains("    method go(a: number): nil", runner);
        Assert.Contains("    method go(a: string): nil", runner);
    }
}
