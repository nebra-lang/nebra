using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The modules named in <c>[code] auto_imports</c>.</summary>
public sealed class AutomaticImportTests
{
    private const string Value = "export local value = 1\n";

    private static ProjectBuild Build(string[] modules, params (string Name, string Source)[] files) =>
        ProjectBuild.Run(config => config.Code.AutoImports = [.. modules], files);

    private static ProjectBuild BuildFrom(string manifest, params (string Name, string Source)[] files)
    {
        var directory = Directory.CreateTempSubdirectory("nebra-config").FullName;
        var path = Path.Combine(directory, "nebra.toml");
        File.WriteAllText(path, manifest);
        var loaded = Config.LoadFromFile(path)!;
        return ProjectBuild.Run(config => (config.Code, config.Files) = (loaded.Code, loaded.Files), files);
    }

    [Fact]
    public void SeveralModulesAreKnownInEveryFile()
    {
        var build = Build(["Shared", "Util"],
            ("src/Shared.neb", Value), ("src/Util.neb", Value),
            ("src/game/player.neb", "print(Shared.value + Util.value)\n"),
            ("src/main.neb", "import \"game/player\"\nprint(Shared.value, Util.value)\n"));

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
        Assert.StartsWith("local Shared = require(\"Shared\")\nlocal Util = require(\"Util\")\n", build.Lua("src/game/player.neb"));
    }

    [Fact]
    public void AModuleOfTheListAndWhatItLoadsGetNone()
    {
        var build = Build(["Shared"],
            ("src/Shared.neb", "import { base } from \"./values\"\nimport \"parts/*\"\nexport local value = base\n"),
            ("src/values.neb", "import { deepest } from \"./deep/est\"\nexport local base = deepest\n"),
            ("src/deep/est.neb", "export local deepest = 1\n"),
            ("src/parts/one.neb", Value),
            ("src/main.neb", "print(Shared.value)\n"));

        Assert.Empty(build.Errors);
        foreach (var name in (string[])["src/Shared.neb", "src/values.neb", "src/deep/est.neb", "src/parts/one.neb"])
            Assert.DoesNotContain("require(\"Shared\")", build.Lua(name));
    }

    [Fact]
    public void WhatAModuleOfTheListLoadsLaterStillGetsIt()
    {
        var build = Build(["Shared"],
            ("src/Shared.neb", "import type { Shape } from \"./shape\"\nexport local value = 1\nexport function late()\n    import \"./late\"\nend\nexport function of(shape: Shape): number\n    return shape.size\nend\n"),
            ("src/shape.neb", "export interface Shape\n    size: number\nend\nprint(Shared.value)\n"),
            ("src/late.neb", "print(Shared.value)\n"),
            ("src/main.neb", "import \"shape\"\nShared.late()\n"));

        Assert.Empty(build.Errors);
    }

    [Fact]
    public void ANameThatIsWithheldIsExplained()
    {
        var build = Build(["Shared", "Util"], ("src/Shared.neb", "import \"./values\"\n" + Value), ("src/Util.neb", Value), ("src/values.neb", "print(Util.value)\n"), ("src/main.neb", "print(1)\n"));

        var error = Assert.Single(build.Errors);
        Assert.Equal((DiagnosticCode.ErrUndeclaredSymbol, "a module of auto_imports needs this file, so 'Util' is not imported here; import it inside of the function that uses it"), (error.Code, error.Help));
    }

    [Theory]
    [InlineData("Shared", "src/Shared/init.neb")]
    [InlineData("Shared/init", "src/Shared/init.neb")]
    [InlineData("Shared/Index", "src/Shared/Index.neb")]
    [InlineData("./Shared.neb", "src/Shared.neb")]
    public void AModuleOfADirectoryIsKnownByTheDirectory(string entry, string file)
    {
        var build = Build([entry], (file, "import { base } from \"./values\"\nexport local value = base\n"),
            (Path.GetDirectoryName(file) + "/values.neb", "export local base = 1\n"), ("src/main.neb", "print(Shared.value)\n"));

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
        Assert.Contains($"local Shared = require(\"{file[4..^4]}\")\n", build.Lua("src/main.neb"));
    }

    [Fact]
    public void AFileOfTheSameNameElsewhereIsAnotherModule()
    {
        var build = Build(["Util"],
            ("src/Util.neb", "export local x = 1\n"),
            ("src/game/Util.neb", "print(Util.x)\nexport local mine = 2\n"),
            ("src/game/other.neb", "import { mine } from \"./Util\"\nimport { mine as again } from \"Util\"\nprint(Util.x, mine, again)\n"),
            ("src/main.neb", "import \"game/other\"\n"));

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
        Assert.Contains("local Util = require(\"Util\")\n", build.Lua("src/game/Util.neb"));
        Assert.Contains("local Util = require(\"Util\")\nlocal mine = require(\"game/Util\").mine\n", build.Lua("src/game/other.neb"));
    }

    [Theory]
    [InlineData("local Shared = 1\nprint(Shared + 1)\n")]
    [InlineData("print(Shared())\nfunction Shared(): number\n    return 1\nend\n")]
    [InlineData("class Shared\nend\nprint(new Shared())\n")]
    [InlineData("interface Shared\n    size: number\nend\nlocal shape: Shared = { size = 1 }\nprint(shape)\n")]
    [InlineData("import { value as Shared } from \"Shared\"\nprint(Shared + 1)\n")]
    [InlineData("import * as Shared from \"Shared\"\nprint(Shared.value)\n")]
    public void AnOwnDeclarationOfTheNameWins(string source)
    {
        var build = Build(["Shared"], ("src/Shared.neb", Value), ("src/main.neb", source));

        Assert.DoesNotContain(build.Errors, error => error.Code == DiagnosticCode.ErrRedeclaration);
    }

    [Theory]
    [InlineData("\"util/greet\", \"util/greet\"")]
    [InlineData("\"util/greet\", \"./util/greet\", \"util/greet.neb\"")]
    [InlineData("\"util/greet\", \"util/greet/init\", \" util\\\\greet \"")]
    public void AModuleNamedAgainIsImportedOnce(string modules)
    {
        var build = BuildFrom($"[code]\nauto_imports = [{modules}]\n", ("src/util/greet.neb", Value), ("src/main.neb", "print(greet.value)\n"));

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
        Assert.Contains("local greet = require(\"util/greet\")\n", build.Lua("src/main.neb"));
    }

    [Fact]
    public void ModulesOfOneNameInDifferentFilesAreReportedInTheConfiguration()
    {
        var directory = Directory.CreateTempSubdirectory("nebra-config").FullName;
        File.WriteAllText(Path.Combine(directory, "base.toml"), "[code]\nauto_imports = [\"Shared\", \"a/greet\"]\n");
        var path = Path.Combine(directory, "nebra.toml");

        File.WriteAllText(path, "extends = [\"base.toml\"]\n[code]\nauto_imports = [\"b/greet\"]\n");
        var exception = Assert.Throws<ConfigException>(() => ConfigLoader.LoadProject(path, out _));
        Assert.Equal((path, "(3,1): 'a/greet' and 'b/greet' are both known as 'greet', and a file can only have one of them"), (exception.File, exception.Message));

        File.WriteAllText(path, "extends = [\"base.toml\"]\n[code]\nauto_imports = [\"./a/greet\"]\n");
        Assert.Equal(3, ConfigLoader.LoadProject(path, out _).Code.AutoImports.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AModuleThatDoesNotExistIsReportedOnceForTheConfiguration(bool isEmitted)
    {
        var build = BuildFrom($"[code]\nauto_imports_emit = {(isEmitted ? "true" : "false")}\nauto_imports = [\"Shared\", \"Missing\"]\n",
            ("src/Shared.neb", Value), ("src/first.neb", "print(1)\n"), ("src/main.neb", "import \"first\"\nprint(Shared.value)\n"));

        var error = Assert.Single(build.Errors);
        Assert.Equal((DiagnosticCode.ErrModuleNotFound, "Module 'Missing' could not be found"), (error.Code, error.Message));
        Assert.Equal(("nebra.toml", 3, 1), (Path.GetFileName(error.Span.File), error.Span.StartLn, error.Span.StartCol));
    }

    [Fact]
    public void AModuleTheHostLoadsKeepsItsNameWhenNamesAreMangled()
    {
        var build = ProjectBuild.Run(config =>
            {
                (config.Code.AutoImports, config.Code.AutoImportsEmit) = (["Shared"], false);
                (config.Mangle.Enabled, config.Mangle.MangleTopLevel, config.Mangle.KeepFunctionNames) = (true, true, false);
                config.Reflection.Mode = ReflectionMode.None;
            },
            ("src/Shared.neb", Value),
            ("src/main.neb", "local count = 1\nprint(Shared.value + count)\n"));

        Assert.Empty(build.Errors);
        Assert.Contains("Shared.value + ", build.Lua("src/main.neb"));
        Assert.DoesNotContain("count", build.Lua("src/main.neb"));
    }

    [Fact]
    public void WithoutEmittingNothingIsLoadedAndTheModulesKnowEachOther()
    {
        var build = ProjectBuild.Run(config => (config.Code.AutoImports, config.Code.AutoImportsEmit) = (["Shared", "Util"], false),
            ("src/Shared.neb", "import { base } from \"./values\"\nexport local value = base\nexport function sum(): number\n    return Util.value + value\nend\n"),
            ("src/values.neb", "export local base = 1\nexport function again()\n    return Shared.value\nend\n"),
            ("src/Util.neb", Value),
            ("src/main.neb", "print(Shared.sum(), Util.value)\n"));

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
        Assert.DoesNotContain("require", build.Lua("src/main.neb"));
    }

    [Fact]
    public void ARelativePathStartsAtTheImportingFile()
    {
        var build = ProjectBuild.Run(config => (config.Code.AutoImports, config.Code.ImportPath) = (["shared/Shared"], "relative"),
            ("src/shared/Shared.neb", Value), ("src/game/player.neb", "print(Shared.value)\n"), ("src/main.neb", "print(Shared.value)\n"));

        Assert.Empty(build.Errors);
        Assert.Contains("require(\"../shared/Shared\")", build.Lua("src/game/player.neb"));
        Assert.Contains("require(\"./shared/Shared\")", build.Lua("src/main.neb"));
    }

    [Fact]
    public async Task TheEditorShowsTheMissingModuleInTheConfiguration()
    {
        await using var session = await LspSession.StartAsync(
            ("nebra.toml", "name = \"app\"\n[code]\nauto_imports = [\"Missing\"]\n"),
            ("src/main.neb", "local count: number = 1\nprint(count)\n"));

        Assert.Empty(await session.OpenAsync("src/main.neb"));
        var problem = Assert.Single(await session.PublishedDiagnostics("nebra.toml"));
        Assert.Contains("Module 'Missing' could not be found", problem.Message);
        Assert.Equal(2, problem.Range.Start.Line);
    }
}
