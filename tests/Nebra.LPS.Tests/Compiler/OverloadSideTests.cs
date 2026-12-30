using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Calls of functions, methods and operators whose overloads exist on different sides.</summary>
public sealed class OverloadSideTests
{
    private const string Host = """
        declare class Unit
            constructor()
            @side(server) function move(distance: number): nil
            @side(client) function move(place: string): nil
            @side(server) static function find(id: number): nil
            @side(client) static function find(name: string): nil
            @side(server) async function load(id: number): number
            @side(client) async function load(name: string): number
            @side(client) operator +(name: string): number
            @side(server) operator +(count: number): number
            @side(server) function save(id: number): nil
            @side(server) function save(name: string): nil
        end
        declare class Door
            @side(server) function move(distance: number): nil
            @side(client) function move(place: string): nil
        end
        declare interface Movable
            @side(server) method move(distance: number): nil
            @side(client) method move(place: string): nil
        end
        @side(server) declare function spawn(id: number): nil
        @side(client) declare function spawn(name: string): nil
        declare unit: Unit
        declare maybe: Unit?
        declare either: Unit | Door
        declare movable: Movable
        """;

    private const string Library = """
        @side(server) export function show(id: number): nil
            print(id)
        end
        @side(client) export function show(name: string): nil
            print(name)
        end
        """;

    private static List<(DiagnosticCode Code, string Message)> Errors(string source, string side)
    {
        var build = ProjectBuild.Run(config =>
        {
            config.Globals = ["host.d.neb"];
            config.Sides["src/client/**"] = ["client", "shared"];
            config.Sides["src/server/**"] = ["server", "shared"];
        }, ("host.d.neb", Host), ("src/library.neb", Library), ("src/passed_on.neb", "export { show } from \"./library\"\n"), ($"src/{side}/main.neb", source + "\n"));
        return build.Errors.Select(error => (error.Code, error.Message)).ToList();
    }

    [Theory]
    [InlineData("unit:move($)", "Unit.move")]
    [InlineData("maybe!:move($)", "Unit.move")]
    [InlineData("either:move($)", "Unit.move")]
    [InlineData("movable:move($)", "Movable.move")]
    [InlineData("Unit.find($)", "Unit.find")]
    [InlineData("spawn($)", "spawn")]
    [InlineData("print(unit + $)", "Unit.operator +")]
    [InlineData("local async function run(): nil\n    print(await unit:load($))\nend\nrun()", "Unit.load")]
    [InlineData("local function run<T extends Unit>(value: T): nil\n    value:move($)\nend\nrun(unit)", "Unit.move")]
    [InlineData("class Car extends Unit\n    function run(): nil\n        super:move($)\n    end\nend\nnew Car():run()", "Unit.move")]
    [InlineData("class Car extends Unit\nend\nnew Car():move($)", "Unit.move")]
    [InlineData("import { show } from \"../library\"\nshow($)", "show")]
    [InlineData("import { show as display } from \"../passed_on\"\ndisplay($)", "display")]
    [InlineData("import * as library from \"../library\"\nlibrary.show($)", "show")]
    [InlineData("import * as passed from \"../passed_on\"\npassed.show($)", "show")]
    public void ACallTakesTheOverloadOfItsSide(string source, string name)
    {
        Assert.Empty(Errors(source.Replace("$", "\"a\""), "client"));
        Assert.Empty(Errors(source.Replace("$", "1"), "server"));

        var (code, message) = Assert.Single(Errors(source.Replace("$", "1"), "client"));
        Assert.Equal(DiagnosticCode.ErrSymbolWrongSide, code);
        Assert.Contains($"Symbol '{name}' is server-side only", message);

        (code, message) = Assert.Single(Errors(source.Replace("$", "\"a\""), "server"));
        Assert.Equal(DiagnosticCode.ErrSymbolWrongSide, code);
        Assert.Contains($"Symbol '{name}' is client-side only", message);
    }

    [Theory]
    [InlineData("unit:move(true)")]
    [InlineData("Unit.find(true)")]
    [InlineData("spawn(true)")]
    [InlineData("import * as library from \"../library\"\nlibrary.show(true)")]
    public void ArgumentsNoSideTakesAreReportedAsSuch(string source) =>
        Assert.Equal(DiagnosticCode.ErrNoMatchingOverload, Assert.Single(Errors(source, "client")).Code);

    [Fact]
    public void AMethodWithoutAnOverloadOnTheSideIsReportedOnce() =>
        Assert.Equal(DiagnosticCode.ErrSymbolWrongSide, Assert.Single(Errors("unit:save(1)", "client")).Code);
}
