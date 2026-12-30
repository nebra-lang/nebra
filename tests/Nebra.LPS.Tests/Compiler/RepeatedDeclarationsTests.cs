using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>
/// The declarations generated for a package repeat what its exports use of the declaration files it
/// was built with. A project that has these files too knows every one of them once.
/// </summary>
public sealed class RepeatedDeclarationsTests : IDisposable
{
    private const string Host = """
        declare class Entity
            id: number
            constructor()
        end
        declare enum Color
            Red = 1
        end
        declare interface Vector
            x: number
            method length(): number
        end
        declare module "engine"
            class Body
                mass: number
            end
            enum Kind
                A = 1
            end
            interface Shape
                area: number
            end
            function make(): Body
            VERSION: string
        end
        """;

    private const string Program = """
        import { use_first, First } from "first"
        import { Body, Kind, Shape, make, VERSION } from "engine"
        local entity: Entity = nil as any
        local body: Body = make()
        local function go(vector: Vector, shape: Shape)
            local all: number = use_first(entity, Color.Red, vector, body, shape, Kind.A) + vector:length()
            local version: string = VERSION
            print(all, version, First)
        end
        """;

    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void APackageMayBringTheFilesItWasBuiltWith()
    {
        var first = Build("first", withHost: true);

        Assert.Empty(BuildProgram(Program, first).Errors);
        Assert.Contains("E2001", FailWith(Program.Replace("Color.Red", "1 as string"), first));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PackagesForTheSameHostWorkTogether(bool projectHasHost)
    {
        var first = Build("first", withHost: false);
        var second = Build("second", withHost: false);
        if (projectHasHost) _workspace.Write("app/src/host.d.neb", Host);
        const string both = Program + "\nimport { use_second } from \"second\"\nlocal function pass(vector: Vector, shape: Shape) use_second(entity, Color.Red, vector, body, shape, Kind.A) end\n";

        Assert.Empty(BuildProgram(both, first, second).Errors);
        Assert.Contains("E2001", FailWith(both.Replace("use_second(entity", "use_second(1"), first, second));
    }

    [Fact]
    public void FilesWrittenByHandStillCollide()
    {
        var first = Build("first", withHost: true);
        _workspace.Write("app/src/host.d.neb", Host);

        Assert.Contains("E1001", FailWith(Program, first));
    }

    [Fact]
    public void ASourceDirectoryThatIsTheOutputKeepsItsDeclarationFiles()
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\nsource = \".\"\noutput = \".\"\n");
        _workspace.Write("app/host.d.neb", Host);
        _workspace.Write("app/init.neb", "export function id(entity: Entity): number return entity.id end\n");

        _workspace.Succeed("app", "build");
        Assert.Empty(_workspace.Succeed("app", "build").Errors);
    }

    [Theory]
    [InlineData(".", "[]")]
    [InlineData("./types/..", "[\"types\"]")]
    [InlineData("types", "[\"./types/../types\", \"types/host.d.neb\"]")]
    public void AFileIsReadOnceHoweverItsPathIsWritten(string source, string globals)
    {
        _workspace.Write("app/nebra.toml", $"name = \"app\"\nsource = \"{source}\"\ntypes_only = true\nglobals = {globals}\n");
        _workspace.Write("app/types/host.d.neb", Host);

        Assert.Empty(_workspace.Succeed("app", "build").Errors);
    }

    /// <summary>Builds a package and leaves what is shipped of it, without its sources.</summary>
    private string Build(string name, bool withHost)
    {
        _workspace.Write($"{name}/nebra.toml", $"name = \"{name}\"\nsource = \".\"\noutput = \".\"\nglobals = [\"types\"]\n");
        _workspace.Write($"{name}/types/host.d.neb", Host);
        _workspace.Write($"{name}/init.neb", $$"""
            import { Body, Kind, Shape } from "engine"
            export class {{char.ToUpperInvariant(name[0])}}{{name[1..]}} extends Entity end
            export function use_{{name}}(e: Entity, c: Color, v: Vector, b: Body, s: Shape, k: Kind): number return 1 end
            """);
        _workspace.Succeed(name, "build");
        File.Delete(_workspace.PathOf($"{name}/init.neb"));
        if (!withHost) Directory.Delete(_workspace.PathOf($"{name}/types"), true);
        return name;
    }

    private CommandLineWorkspace.Result BuildProgram(string program, params string[] packages)
    {
        Install(program, packages);
        return _workspace.Succeed("app", "build");
    }

    private string FailWith(string program, params string[] packages)
    {
        Install(program, packages);
        return _workspace.Fail("app", "build").Errors;
    }

    private void Install(string program, string[] packages)
    {
        _workspace.Write("app/nebra.toml", "name = \"app\"\n[dependencies]\n" + string.Concat(packages.Select(package => $"{package} = \"file:../{package}\"\n")));
        _workspace.Write("app/src/main.neb", program);
        _workspace.Succeed("app", "install");
    }
}
