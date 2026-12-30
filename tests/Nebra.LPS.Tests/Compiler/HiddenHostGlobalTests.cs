using Nebra.Configuration;
using Nebra.LPS.Tests.Programs;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Imports that go through a global of the host while the file has a variable of the same name.</summary>
public sealed class HiddenHostGlobalTests
{
    private const string Manifest = "name = \"orm\"\nversion = \"0.1.0\"\nsource = \"src\"\nruntime_global = \"";

    private const string Library = """
        export class Orm
            id: number = 4
        end
        local unit = " years"
        export interface Named
            name: string
            method hi(): string return self.name .. unit end
        end
        export local version = "1"
        """;

    /// <summary>What the host does before the program runs. The package sets its global with the first import only.</summary>
    private const string Host = """
        package.path = "./?.lua;" .. package.path
        local class = { new = function() return { id = 4 } end }
        local exports = { Orm = class, version = "1", __default_Named_hi = function(self) return self.name .. " years" end }
        GLOBAL = exports
        Package = { Require = function(name) return name == "orm" and exports or require(name) end }
        require("program")
        """;

    public static TheoryData<LuaVersion, string> Outputs()
    {
        var outputs = new TheoryData<LuaVersion, string>();
        foreach (var target in Enum.GetValues<LuaVersion>())
        {
            foreach (var variant in new[] { "plain", "mangled", "minified" }) outputs.Add(target, variant);
        }

        return outputs;
    }

    [Theory]
    [MemberData(nameof(Outputs))]
    public void AClassNamedLikeTheGlobalOfItsPackageLeavesItToLaterImports(LuaVersion target, string variant)
    {
        AssertPrints("4\t1\nx years\n1\n", Run(target, variant, "Orm", "Orm", """
            import { Orm } from "orm"
            import { version, Named } from "orm"
            print(new Orm().id, version)
            class Person implements Named
                name: string = "x"
            end
            print(new Person():hi())
            local function read(): string
                import { version as again } from "orm"
                return again
            end
            print(read())
            """));
    }

    [Theory]
    [MemberData(nameof(Outputs))]
    public void AVariableOfTheFileHidesNoGlobal(LuaVersion target, string variant)
    {
        AssertPrints("own\t1\nx years\n", Run(target, variant, "Studio.Orm", "Studio = {} Studio.Orm", """
            local Studio = "own"
            import { version, Named } from "orm"
            print(Studio, version)
            class Person implements Named
                name: string = "x"
            end
            print(new Person():hi())
            """));
    }

    [Theory]
    [MemberData(nameof(Outputs))]
    public void TheGlobalMayBeSetAfterTheFileHasStarted(LuaVersion target, string variant)
    {
        AssertPrints("1\tlocal\n", Run(target, variant, "Late", "_G.exports", """
            declare exports: any
            declare function rawset(table: any, key: any, value: any): any
            rawset(_G, "Late", exports)
            local function read(): string
                import { version } from "orm"
                return version
            end
            local Late = "local"
            print(read(), Late)
            """));
    }

    [Theory]
    [MemberData(nameof(Outputs))]
    public void ANameUsedByTheImportStatementIsNotHiddenEither(LuaVersion target, string variant)
    {
        var build = Compile(target, variant, config => config.Code.ImportStatement = "Package.Require(%s)",
            ("src/program.neb", """
                import { Package } from "./module"
                import { value, Named } from "./module"
                print(new Package().id, value)
                class Person implements Named
                    name: string = "x"
                end
                print(new Person():hi())
                local function read(): number
                    import { value as again } from "./module"
                    return again
                end
                print(read())
                """),
            ("src/module.neb", """
                export class Package
                    id: number = 4
                end
                export local value = 5
                export interface Named
                    name: string
                    method hi(): string return self.name .. value end
                end
                """));

        AssertPrints("4\t5\nx5\n5\n", Run(build, target, "Orm"));
    }

    [Theory]
    [MemberData(nameof(Outputs))]
    public void NorIsOneTheRootModuleOfAPackageExportsItselfWith(LuaVersion target, string variant)
    {
        const string module = """
            export class Package
                id: number = 4
            end
            export local _G = "own"
            """;
        var exported = Compile(target, variant, config => (config.RuntimeGlobal, config.RuntimeExport) = ("Own", "Package.Export(%name, %value)"),
            ("src/init.neb", module), ("src/program.neb", "print(Package.exported == \"Own\")\ndeclare Package: any\n"));
        var assigned = Compile(target, variant, config => config.RuntimeGlobal = "Own.Orm",
            ("src/init.neb", module), ("src/program.neb", "declare Own: any\nprint(Own.Orm._G)\n"));

        const string host = "Package.Export = function(name, value) Package.exported = name assert(value.Package) end require(\"init\") ";
        AssertPrints("true\n", Run(exported, target, "Orm", host));
        AssertPrints("own\n", Run(assigned, target, "Orm", host));
    }

    [Fact]
    public void OneImportReadsTheGlobalAsItIs()
    {
        var build = Compile(LuaVersion.Lua54, "plain", null, Package("Orm", "import { Orm } from \"orm\"\nprint(new Orm().id)\n"));

        Assert.StartsWith("local _mod0 = Orm or error(\"the package 'orm' is not loaded: the global Orm is missing\", 0)\nlocal Orm = _mod0.Orm\n", build.Lua("src/program.neb"));
    }

    [Fact]
    public void AGlobalFunctionOfTheFileIsTheLoader()
    {
        var build = Compile(LuaVersion.Lua54, "plain", config => config.Code.ImportStatement = "load_module(%s)",
            ("src/program.neb", "function load_module(name: string): any\n    return { value = name }\nend\nimport { value } from \"./module\"\nprint(value)\n"),
            ("src/module.neb", "export local value = \"\"\n"));

        AssertPrints("module\n", Run(build, LuaVersion.Lua54, "Orm"));
    }

    /// <summary>Compares the output, unless there is no interpreter of the version on this machine.</summary>
    private static void AssertPrints(string expected, string? output)
    {
        if (output != null) Assert.Equal(expected, output);
    }

    private static string? Run(LuaVersion target, string variant, string global, string assigned, string program) =>
        Run(Compile(target, variant, null, Package(global, program)), target, assigned);

    private static (string, string)[] Package(string global, string program) =>
        [("nebra_modules/orm/nebra.toml", Manifest + global + "\"\n"), ("nebra_modules/orm/src/init.neb", Library), ("src/program.neb", program)];

    private static ProjectBuild Compile(LuaVersion target, string variant, Action<Config>? configure, params (string, string)[] files)
    {
        var build = ProjectBuild.Run(config =>
        {
            config.Target = target;
            config.Reflection.Mode = ReflectionMode.None;
            config.Minify = variant == "minified";
            if (variant == "mangled") config.Mangle = new MangleSection { Enabled = true, MangleTopLevel = true, KeepFunctionNames = false };
            configure?.Invoke(config);
        }, files);
        Assert.Empty(build.Errors);
        return build;
    }

    /// <summary>What the program prints, with <paramref name="global"/> set to the exports of the package.</summary>
    private static string? Run(ProjectBuild build, LuaVersion target, string global, string before = "")
    {
        var directory = Path.Combine(build.Root, "run");
        Directory.CreateDirectory(directory);
        foreach (var source in Directory.EnumerateFiles(Path.Combine(build.Root, "src")))
            File.WriteAllText(Path.Combine(directory, Path.GetFileNameWithoutExtension(source) + ".lua"), build.Lua(Path.Combine("src", Path.GetFileName(source))));
        File.WriteAllText(Path.Combine(directory, "main.lua"), Host.Replace("GLOBAL", global).Replace("require(\"program\")", before + "require(\"program\")"));
        return LuaInterpreter.Run(target, directory);
    }
}
