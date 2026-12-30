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

    private const string OverloadedHost = """
        declare class Entity
            @side(server)
            constructor(id: number)
            @side(client)
            constructor(name: string)
        end
        """;

    private static List<string> ErrorsWithHost(string declarations, string source, string side)
    {
        var build = ProjectBuild.Run(config =>
        {
            config.Globals = ["types.d.neb"];
            config.Sides["src/client/**"] = ["client", "shared"];
            config.Sides["src/server/**"] = ["server", "shared"];
        }, ("types.d.neb", declarations), ($"src/{side}/main.neb", source));
        return build.Errors.Select(error => $"{error.Span.StartLn}: {error.Message}").ToList();
    }

    [Theory]
    [InlineData("client", "1", "server")]
    [InlineData("server", "\"a\"", "client")]
    public void EachOverloadOfAConstructorHasItsOwnSide(string side, string argument, string other)
    {
        var expected = $"Symbol 'Entity.constructor' is {other}-side only";
        var fitting = side == "client" ? "\"a\"" : "1";

        Assert.Empty(ErrorsWithHost(OverloadedHost, $"print(new Entity({fitting}))\n", side));
        Assert.Contains(expected, Assert.Single(ErrorsWithHost(OverloadedHost, $"print(new Entity({argument}))\n", side)));
        Assert.Contains("3: " + expected, Assert.Single(ErrorsWithHost(OverloadedHost, $"class Prop extends Entity\n    constructor()\n        super({argument})\n    end\nend\nprint(Prop)\n", side)));
        Assert.Contains(expected, Assert.Single(ErrorsWithHost(OverloadedHost, $"class Prop extends Entity\nend\nprint(new Prop({argument}))\n", side)));
    }

    private const string Extensions = """
        export class Box
            v: number = 1
        end
        export extend Box
            @side(server)
            function open(): number
                return self.v
            end
            @side(server)
            operator +(other: number): number
                return self.v + other
            end
            @side(server)
            operator #(): number
                return self.v
            end
        end
        @side(server)
        export extend string
            function crypt(): string
                return self
            end
            get secret(): string
                return self
            end
            @side(client)
            get shown(): string
                return self
            end
        end
        """;

    [Theory]
    [InlineData("Box.open", "print(new Box():open())")]
    [InlineData("Box.operator +", "print(new Box() + 1)")]
    [InlineData("Box.operator #", "print(#new Box())")]
    [InlineData("string.crypt", "print((\"a\"):crypt())")]
    [InlineData("string.secret", "print((\"a\").secret)")]
    public void AnExtensionMemberOfTheServerIsReported(string member, string use)
    {
        var source = $"import {{ Box }} from \"extensions\"\nprint(new Box(), (\"a\"):upper())\n{use}\n";

        Assert.Contains($"3: Symbol '{member}' is server-side only", Assert.Single(Errors(source, others: ("src/extensions.neb", Extensions))));
        Assert.Empty(Errors(source, "src/server/main.neb", ("src/extensions.neb", Extensions)));
    }

    [Fact]
    public void AnExtensionMemberMayHaveAnotherSideThanItsBlock() =>
        Assert.Empty(Errors("import { Box } from \"extensions\"\nprint(new Box(), (\"a\").shown)\n", others: ("src/extensions.neb", Extensions)));

    [Theory]
    [InlineData("@side(servr) declare function kick(): nil\n", DiagnosticCode.ErrUnknownSideName)]
    [InlineData("@side() declare class Lobby end\n", DiagnosticCode.ErrAnnotationArgMissing)]
    [InlineData("declare class Lobby\n    @side(servr)\n    name: string\nend\n", DiagnosticCode.ErrUnknownSideName)]
    [InlineData("declare module \"lobby\"\n    @side(servr)\n    function open(): nil\nend\n", DiagnosticCode.ErrUnknownSideName)]
    [InlineData("@nope declare class Lobby end\n", DiagnosticCode.ErrUnknownAnnotation)]
    [InlineData("@overrideIs(5) declare class Lobby end\n", DiagnosticCode.ErrAnnotationArgTypeMismatch)]
    public void AnnotationsInDeclarationFilesAreChecked(string declaration, DiagnosticCode code)
    {
        var build = ProjectBuild.Run(config => config.Globals = ["types.d.neb"], ("types.d.neb", declaration), ("src/main.neb", "print(1)\n"));

        var error = Assert.Single(build.Errors);
        Assert.Equal(code, error.Code);
        Assert.EndsWith("types.d.neb", error.Span.File);
    }

    [Fact]
    public void AnnotationsInDeclarationFilesOfPackagesConcernTheirAuthors()
    {
        var build = ProjectBuild.Run(config => config.Globals = ["nebra_modules/host/types.d.neb"],
            ("nebra_modules/host/types.d.neb", "@side(servr) declare function kick(): nil\n"), ("src/main.neb", "kick()\n"));

        Assert.Empty(build.Errors);
    }

    [Fact]
    public void ASideMayBeWrittenAsText() =>
        Assert.Single(Errors("@side(\"server\")\nlocal function f(): nil\nend\nprint(f)\n"));
}
