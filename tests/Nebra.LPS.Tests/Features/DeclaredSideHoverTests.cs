using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Features;

public sealed class DeclaredSideHoverTests
{
    private const string Config =
        "name = \"sided\"\nversion = \"0.1.0\"\ntarget = \"5.4\"\nsource = \"src\"\noutput = \"out\"\n\n[sides]\n\"src/client/**\" = [\"client\", \"shared\"]\n\"src/server/**\" = [\"server\"]\n\"src/shared/**\" = [\"shared\"]\n";

    private const string Server = """
        export function {|function|}save(count: number): number
            return count
        end

        export class {|class|}Store
            {|field|}size: number = 0

            function {|method|}put(): nil
            end

            get {|getter|}full(): boolean
                return true
            end

            static function {|static|}make(): nil
            end

            @side(client)
            function {|annotated|}show(): nil
            end
        end

        export interface {|interface|}Shape
            {|property|}width: number
            method {|signature|}draw()
        end

        export enum {|enum|}Level
            {|member|}Low
        end

        extend string
            function {|extension|}shout(): string
                return self
            end
        end

        local {|local|}count = 1
        print(count)
        """;

    private const string Main = """
        import { save, Store } from "./server/store"

        print({|usedFunction|}save(1))
        local store = new {|usedClass|}Store()
        store:{|usedMethod|}put()
        print(store.{|usedField|}size)
        """;

    private static Task<LspSession> Start() => LspSession.StartAsync(("nebra.toml", Config), ("src/server/store.neb", Server), ("src/main.neb", Main));

    [Theory]
    [InlineData("function")]
    [InlineData("class")]
    [InlineData("field")]
    [InlineData("method")]
    [InlineData("getter")]
    [InlineData("static")]
    [InlineData("interface")]
    [InlineData("property")]
    [InlineData("signature")]
    [InlineData("enum")]
    [InlineData("member")]
    [InlineData("extension")]
    public async Task ADeclarationShowsTheSideOfItsFile(string marker)
    {
        await using var session = await Start();
        await session.OpenAsync("src/server/store.neb");

        Assert.Contains("runs on the **server**", await session.HoverAsync(marker));
    }

    [Theory]
    [InlineData("usedFunction")]
    [InlineData("usedClass")]
    [InlineData("usedMethod")]
    [InlineData("usedField")]
    public async Task AUseShowsTheSideOfTheFileThatDeclaresIt(string marker)
    {
        await using var session = await Start();
        await session.OpenAsync("src/main.neb");

        Assert.Contains("runs on the **server**", await session.HoverAsync(marker));
    }

    [Fact]
    public async Task AnAnnotationWinsOverTheSideOfTheFile()
    {
        await using var session = await Start();
        await session.OpenAsync("src/server/store.neb");

        var hover = await session.HoverAsync("annotated");

        Assert.Contains("runs on the **client**", hover);
        Assert.DoesNotContain("server", hover);
    }

    [Fact]
    public async Task ALocalVariableShowsNoSide()
    {
        await using var session = await Start();
        await session.OpenAsync("src/server/store.neb");

        Assert.DoesNotContain("runs on", await session.HoverAsync("local"));
    }

    [Fact]
    public async Task AFileWithoutASideShowsNone()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config), ("src/plain.neb", "function {|go|}go(): nil\nend\n\ngo()\n"));
        await session.OpenAsync("src/plain.neb");

        Assert.DoesNotContain("runs on", await session.HoverAsync("go"));
    }

    [Fact]
    public async Task AFileOfTheClientThatMayUseSharedCodeRunsOnTheClient()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config), ("src/client/hud.neb", "function {|draw|}draw(): nil\nend\n\ndraw()\n"));
        await session.OpenAsync("src/client/hud.neb");

        Assert.Contains("runs on the **client**", await session.HoverAsync("draw"));
    }

    [Fact]
    public async Task EveryOverloadShowsItsOwnSide()
    {
        await using var session = await LspSession.StartAsync(("nebra.toml", Config), ("src/plain.neb", """
            @side(server)
            function {|onServer|}send(count: number): nil
            end

            @side(client)
            function {|onClient|}send(text: string): nil
            end
            """));
        await session.OpenAsync("src/plain.neb");

        Assert.Contains("**server**", await session.HoverAsync("onServer"));
        Assert.Contains("**client**", await session.HoverAsync("onClient"));
    }

    [Fact]
    public async Task TheSideIsLeftOutWhenTheMarkersAreOff()
    {
        await using var session = await Start();
        session.ChangeSettings(new Newtonsoft.Json.Linq.JObject { ["sideMarkers"] = "off" });
        await session.OpenAsync("src/server/store.neb");

        Assert.DoesNotContain("runs on", await session.HoverAsync("function"));
    }

    [Fact]
    public async Task AModuleGivesItsSideToItsMembers()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", Config),
            ("src/shared/api.d.neb", "@side(server)\ndeclare module \"store\"\n    export function save(count: number): number\n    export class Store\n        size: number\n    end\nend\n"),
            ("src/main.neb", "import { save, Store } from \"store\"\n\nprint({|save|}save(1))\nlocal store: {|class|}Store? = nil\nprint(store?.{|size|}size)\n"));
        await session.OpenAsync("src/main.neb");

        Assert.Contains("runs on the **server**", await session.HoverAsync("save"));
        Assert.Contains("runs on the **server**", await session.HoverAsync("class"));
        Assert.Contains("runs on the **server**", await session.HoverAsync("size"));
    }
}
