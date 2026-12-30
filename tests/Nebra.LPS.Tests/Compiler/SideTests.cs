using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Uses of symbols and members of another side, in a file of the client unless said otherwise.</summary>
public sealed class SideTests
{
    private const string Host = """
        @side(server)
        declare class Database
            name: string
        end
        @side(server)
        declare interface Storage
            size: number
        end
        @side(server)
        declare function save(id: number): number
        @side(client, server)
        declare function log(text: string): nil

        declare class Player
            @side(server)
            health: number
            @side(server)
            Secret: string
            Name: string
            @side(server)
            constructor(id: number)
            @side(server)
            function kick(reason: string): nil
            @side(server)
            static function all(): number
        end
        """;

    [Fact]
    public void ASymbolOfAnotherSideHasACodeOfItsOwn()
    {
        var build = ProjectBuild.Run(config => { config.Globals = ["host.d.neb"]; config.Sides["src/client/**"] = ["client"]; },
            ("host.d.neb", Host), ("src/client/main.neb", "print(Database)\n"));

        Assert.Equal([DiagnosticCode.ErrSymbolWrongSide], build.Errors.Select(error => error.Code));
    }

    private static List<string> Errors(string source, string name = "src/client/main.neb", params (string Name, string Source)[] others)
    {
        var build = ProjectBuild.Run(config =>
        {
            config.Globals = ["host.d.neb"];
            config.Sides["src/logic/**"] = ["shared"];
            config.Sides["src/client/**"] = ["client", "shared"];
            config.Sides["src/server/**"] = ["server", "shared"];
        }, [("host.d.neb", Host), (name, source), .. others]);
        return build.Errors.Select(error => $"{error.Span.StartLn}: {error.Message}").ToList();
    }

    private static void ReportsOnly(string symbol, string source)
    {
        var errors = Errors(source);
        Assert.Contains($"Symbol '{symbol}' is server-side only", Assert.Single(errors));
        Assert.Empty(Errors(source, "src/server/main.neb"));
    }

    [Theory]
    [InlineData("local function test(value: any): boolean\n    return value instanceof Database\nend\nprint(test(1))\n")]
    [InlineData("local function test<T extends Database>(value: T): nil\n    print(value.name)\nend\nprint(test)\n")]
    [InlineData("class Cache<T extends Database>\nend\nprint(new Cache())\n")]
    [InlineData("interface Cache<T extends Database>\n    value: T\nend\n")]
    [InlineData("class Box\n    function put<T extends Database>(value: T): nil\n        print(value.name)\n    end\nend\nprint(new Box())\n")]
    [InlineData("interface Cache<T>\n    value: T?\nend\nclass Impl implements Cache<Database>\n    value: Database?\nend\nprint(new Impl())\n", 2)]
    [InlineData("local list: Database[] = {}\nprint(#list)\n")]
    [InlineData("local text = match 1 as number | Database\n    case value: Database then value.name\n    case _ then \"\"\nend\nprint(text)\n", 2)]
    public void ATypeOfTheServerIsReportedWhereverItIsNamed(string source, int count = 1)
    {
        var errors = Errors(source);

        Assert.Equal(count, errors.Count);
        Assert.All(errors, error => Assert.Contains("Symbol 'Database' is server-side only", error));
    }

    [Theory]
    [InlineData("class Counter\n    get value(): number\n        return save(1)\n    end\nend\nprint(new Counter().value)\n")]
    [InlineData("class Counter\n    set value(next: number)\n        save(next)\n    end\nend\nprint(new Counter())\n")]
    [InlineData("class Counter\n    operator +(other: number): number\n        return save(other)\n    end\nend\nprint(new Counter() + 1)\n")]
    [InlineData("interface Counter\n    method count(): number\n        return save(1)\n    end\nend\n")]
    [InlineData("extend number\n    function store(): number\n        return save(self)\n    end\nend\nprint((1):store())\n")]
    [InlineData("local function count(start: number = save(1)): number\n    return start\nend\nprint(count())\n")]
    [InlineData("enum Kind\n    A = 1\nend\ntry\n    print(Kind.A)\ncatch (problem)\n    print(save(1), problem)\nend\n")]
    public void AFunctionOfTheServerIsReportedInEveryBody(string source) => ReportsOnly("save", source);

    [Theory]
    [InlineData("kick", "local function test(player: Player): nil\n    player:kick(\"\")\nend\nprint(test)\n")]
    [InlineData("kick", "local function test(player: Player?): nil\n    if player ~= nil then\n        player:kick(\"\")\n    end\nend\nprint(test)\n")]
    [InlineData("kick", "local function test<T extends Player>(player: T): nil\n    player:kick(\"\")\nend\nprint(test)\n")]
    [InlineData("kick", "class Guest extends Player\n    override function kick(reason: string): nil\n        super:kick(reason)\n    end\nend\nprint(Guest)\n")]
    [InlineData("kick", "extend Player\n    function out(): nil\n        self:kick(\"\")\n    end\nend\n")]
    [InlineData("Secret", "local function test(player: Player): string\n    return player[\"Secret\"]\nend\nprint(test)\n")]
    [InlineData("Secret", "local function test(player: Player): nil\n    player[\"Secret\"] = \"\"\nend\nprint(test)\n")]
    [InlineData("health", "local function test(player: Player): nil\n    player.health = 1\nend\nprint(test)\n")]
    [InlineData("health", "local function test(player: Player): nil\n    player.health++\nend\nprint(test)\n")]
    [InlineData("health", "class View\n    player: Player?\n    get life(): number\n        return self.player!.health\n    end\nend\nprint(new View())\n")]
    [InlineData("all", "print(Player.all())\n")]
    [InlineData("constructor", "print(new Player(1))\n")]
    [InlineData("constructor", "class Guest extends Player\n    constructor()\n        super(1)\n    end\nend\nprint(Guest)\n")]
    public void AMemberOfTheServerIsReported(string member, string source) => ReportsOnly($"Player.{member}", source);

    [Theory]
    [InlineData("+", "print(point + point)\n")]
    [InlineData("<", "print(point < point)\n")]
    [InlineData("<", "print(point > point)\n")]
    [InlineData("#", "print(#point)\n")]
    [InlineData("[]", "print(point[1])\n")]
    [InlineData("[]=", "point[1] = 2\n")]
    [InlineData("()", "print(point(1))\n")]
    public void AnOperatorOfTheServerIsReported(string symbol, string use)
    {
        const string Point = """
            class Point
                @side(server)
                operator +(other: Point): Point
                    return other
                end
                @side(server)
                operator <(other: Point): boolean
                    return other ~= self
                end
                @side(server)
                operator #(): number
                    return 1
                end
                @side(server)
                operator [](key: number): number
                    return key
                end
                @side(server)
                operator []=(key: number, value: number)
                    print(key, value)
                end
                @side(server)
                operator ()(value: number): number
                    return value
                end
            end
            local point = new Point()

            """;

        ReportsOnly($"Point.operator {symbol}", Point + use);
    }

    [Fact]
    public void TheHalvesOfAPropertyHaveSidesOfTheirOwn()
    {
        const string Source = """
            class Guest
                get name(): string
                    return "a"
                end
                @side(server)
                set name(value: string)
                    print(value)
                end
            end
            local player = new Guest()
            print(player.name)
            player.name = "b"
            """;

        Assert.StartsWith("12: Symbol 'Guest.name' is server-side only", Assert.Single(Errors(Source)));
    }

    [Fact]
    public void AMemberOfAnImportedModuleIsReported()
    {
        const string Library = "@side(server)\nexport function store(): number\n    return 1\nend\n";

        Assert.Contains("Symbol 'store' is server-side only", Assert.Single(Errors("import { store } from \"library\"\nprint(store())\n", others: ("src/library.neb", Library))));
    }

    [Theory]
    [InlineData("src/client/main.neb")]
    [InlineData("src/server/main.neb")]
    [InlineData("src/logic/main.neb")]
    [InlineData("src/main.neb")]
    public void ASymbolOfBothSidesCanBeUsedEverywhere(string name) => Assert.Empty(Errors("log(\"\")\n", name));

    [Theory]
    [InlineData("@side()")]
    [InlineData("@side(clinet)")]
    [InlineData("@side(\"clinet\")")]
    public void ASideThatDoesNotExistIsReported(string annotation) => Assert.Single(Errors($"{annotation}\nlocal function f(): nil\nend\nprint(f)\n"));

    [Fact]
    public void ASideMayBeWrittenAsText() =>
        Assert.Single(Errors("@side(\"server\")\nlocal function f(): nil\nend\nprint(f)\n"));
}
