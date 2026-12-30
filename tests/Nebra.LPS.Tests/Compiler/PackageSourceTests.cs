using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Packages that are installed with their sources.</summary>
public sealed class PackageSourceTests
{
    private const string Manifest = "name = \"lib\"\nsource = \"src\"\n";
    private const string Player = "export class Player\n    name: string = \"a\"\nend\n";

    [Fact]
    public void AModuleOfAPackageImportsFromTheSourceDirectoryOfThePackage()
    {
        var build = ProjectBuild.Run(null,
            ("nebra_modules/lib/nebra.toml", Manifest),
            ("nebra_modules/lib/src/model/player.neb", Player),
            ("nebra_modules/lib/src/game/round.neb", "import { Player } from \"model/player\"\n\nexport function winner(): Player\n    return new Player()\nend\n"),
            ("src/model/player.neb", "export class Player\n    score: number = 0\nend\n"),
            ("src/main.neb", "import { winner } from \"lib/game/round\"\nlocal name: string = winner().name\nprint(name)\n"));

        Assert.Empty(build.Errors);
    }

    [Fact]
    public void AModuleOfAPackageDoesNotSeeTheSourcesOfTheProject()
    {
        var build = ProjectBuild.Run(null,
            ("nebra_modules/lib/nebra.toml", Manifest),
            ("nebra_modules/lib/src/init.neb", "import { secret } from \"own/module\"\n\nexport local value = secret\n"),
            ("src/own/module.neb", "export local secret = 1\n"),
            ("src/main.neb", "import { value } from \"lib\"\nprint(value)\n"));

        Assert.Contains(DiagnosticCode.ErrModuleNotFound, build.Errors.Select(error => error.Code));
    }

    [Fact]
    public void ReflectionKnowsATypeOfAPackageByTheNameItsOwnBuildRegisters()
    {
        var build = ProjectBuild.Run(null,
            ("nebra_modules/lib/nebra.toml", Manifest),
            ("nebra_modules/lib/src/model/player.neb", Player),
            ("nebra_modules/lib/model/player.lua", "return {}\n"),
            ("src/main.neb", "import { Player } from \"lib/model/player\"\n\nclass Keeper extends Player\nend\n\nprint(new Keeper(), reflect.get(\"model/player::Player\"), reflect.get(\"model/player::Missing\"), reflect.get(\"other::Player\"))\n"));

        Assert.Contains("\"model/player::Player\"", build.Lua("src/main.neb"));
        Assert.Equal(["No declaration is reflected under 'other::Player'"], build.Compiler.Diagnostics.Diagnostics.Select(diagnostic => diagnostic.Message));
    }

    [Fact]
    public void AProjectAroundItsPackagesKnowsTheirTypesByTheSameNames()
    {
        var build = ProjectBuild.Run(config => config.Source = ".",
            ("nebra_modules/lib/nebra.toml", "name = \"lib\"\nsource = \".\"\noutput = \".\"\n"),
            ("nebra_modules/lib/init.neb", "export interface Named\n    name: string\nend\n\nexport class Item implements Named\n    name: string = \"a\"\nend\n"),
            ("nebra_modules/lib/init.lua", "return {}\n"),
            ("src/main.neb", "import { Item, Named } from \"lib\"\n\nlocal item: any = new Item()\nprint(item is Named)\n"));

        Assert.Empty(build.Errors);
        Assert.Contains("\"init::Named\"", build.Lua("src/main.neb"));
    }

    [Theory]
    [InlineData("import { Named } from \"lib\"")]
    [InlineData("import type { Named } from \"lib\"")]
    public void AnImportedTypeHidesTheOneDeclaredForEveryFileOnlyWhereItIsImported(string import)
    {
        var build = ProjectBuild.Run(config => config.Globals = ["types"],
            ("types/host.d.neb", "declare interface Named\n    count: number\nend\n\ndeclare function current(): Named\n"),
            ("nebra_modules/lib/nebra.toml", Manifest),
            ("nebra_modules/lib/src/init.neb", "export interface Named\n    name: string\nend\n"),
            ("nebra_modules/lib/init.lua", "return {}\n"),
            ("src/main.neb", $"{import}\n\nlocal own: Named = {{ name = \"a\" }}\nlocal count: number = current().count\nprint(own.name, count)\n"),
            ("src/other.neb", "local host: Named = { count = 1 }\nprint(host.count)\n"),
            ("src/wrong.neb", "local host: Named = { name = \"a\" }\nprint(host)\n"));

        Assert.Equal(["wrong.neb"], build.Errors.Select(error => Path.GetFileName(error.Span.File)));
    }
}
