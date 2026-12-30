using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.LPS.Tests.Harness;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>That the path an import asks for at runtime gives the module it means.</summary>
public sealed class ModuleLoadingTests : IDisposable
{
    private const string Value = "export local value = 1\n";
    private readonly CommandLineWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData(LuaVersion.Lua51, "_G coroutine debug io math os package string table", "bit32 utf8 bit jit ffi json")]
    [InlineData(LuaVersion.Lua52, "math bit32", "utf8 bit jit ffi")]
    [InlineData(LuaVersion.Lua53, "math bit32 utf8", "bit jit ffi")]
    [InlineData(LuaVersion.Lua54, "math utf8", "bit32 bit jit ffi")]
    [InlineData(LuaVersion.LuaJIT, "math bit jit ffi", "bit32 utf8")]
    public void AModuleNamedLikeALibraryOfLuaIsReported(LuaVersion target, string hidden, string free)
    {
        foreach (var name in $"{hidden} {free}".Split(' '))
        {
            var build = ProjectBuild.Run(config => config.Target = target,
                ($"src/{name}.neb", Value), ($"src/sub/{name}.neb", Value),
                ("src/main.neb", $"import {{ value }} from \"{name}\"\nimport {{ value as again }} from \"./{name}\"\nimport {{ value as below }} from \"sub/{name}\"\nprint(value, again, below)\n"));

            var expected = hidden.Split(' ').Contains(name) ? [(DiagnosticCode.ErrModuleHiddenByLibrary, 1), (DiagnosticCode.ErrModuleHiddenByLibrary, 2)] : Array.Empty<(DiagnosticCode, int)>();
            Assert.Equal(expected, build.Errors.Select(error => (error.Code, error.Span.StartLn)));
        }
    }

    [Fact]
    public void TheErrorSaysWhatToDo()
    {
        var error = Assert.Single(ProjectBuild.Run(_ => { }, ("src/math.neb", Value), ("src/main.neb", "import \"math\"\n")).Errors);

        Assert.Equal("'math' cannot be imported: require(\"math\") returns the library of Lua that has this name", error.Message);
        Assert.Equal("rename the file or move it into a directory", error.Help);
    }

    [Theory]
    [InlineData("Package.Require(%s)", "", "root")]
    [InlineData("import_module(%s)", "", "root")]
    [InlineData("require(\"src/\" .. %s)", "", "root")]
    [InlineData("require(%s)", ".lua", "root")]
    [InlineData("require(%s)", "", "package")]
    public void AnotherLoaderOrPathIsNotAffected(string statement, string extension, string path)
    {
        var build = ProjectBuild.Run(config => (config.Name, config.Code.ImportStatement, config.Code.ImportExtension, config.Code.ImportPath) = ("app", statement, extension, path),
            ("src/math.neb", Value), ("src/main.neb", "import { value } from \"math\"\nprint(value)\n"));

        Assert.Empty(build.Errors);
    }

    [Theory]
    [InlineData("src/math.neb", "import type { Shape } from \"math\"\nlocal shape: Shape = { size = 1 }\nprint(shape)\n", "export interface Shape\n    size: number\nend\n")]
    [InlineData("src/math.d.neb", "import * as math from \"math\"\nprint(math.half(2))\n", "declare module \"math\"\n    function half(value: number): number\nend\n")]
    public void TypesAndDeclarationsOfTheLibraryAreFine(string file, string main, string module)
    {
        Assert.Empty(ProjectBuild.Run(_ => { }, (file, module), ("src/main.neb", main)).Errors);
    }

    [Fact]
    public void WhatNebraRunsItselfAlsoKnowsTheLibrariesOfItsInterpreter()
    {
        _workspace.Write("app/nebra.toml", "target = \"5.1\"\n");
        _workspace.Write("app/src/utf8.neb", Value);
        _workspace.Write("app/src/main.neb", "import { value } from \"utf8\"\nprint(value)\n");
        _workspace.Write("app/tests/utf8.test.neb", "import { test } from \"nebra:test\"\nimport { value } from \"../src/utf8\"\ntest(\"value\", function()\n    print(value)\nend)\n");

        _workspace.Succeed("app", "build");
        Assert.Contains("Nebra runs the code with Lua 5.4", _workspace.Fail("app", "run").Errors);
        Assert.Contains("E3005", _workspace.Fail("app", "test").Errors);
    }

    [Theory]
    [InlineData("name = \"math\"\n", "init.neb", Value)]
    [InlineData("name = \"math\"\n", "math.d.neb", "declare module \"math\"\n    value: number\nend\n")]
    public void APackageNamedLikeALibraryIsReported(string manifest, string file, string source)
    {
        var build = ProjectBuild.Run(_ => { }, ("nebra_modules/math/nebra.toml", manifest), ($"nebra_modules/math/{file}", source),
            ("nebra_modules/math/init.lua", "return { value = 1 }"), ("src/main.neb", "import { value } from \"math\"\nprint(value)\n"));

        var error = Assert.Single(build.Errors);
        Assert.Equal((DiagnosticCode.ErrModuleHiddenByLibrary, "install the package under another name, by its key in [dependencies]"), (error.Code, error.Help));
    }

    [Fact]
    public void ALibraryThatWouldBeHiddenInItsConsumersIsReportedInItsOwnBuild()
    {
        _workspace.Write("lib/nebra.toml", "name = \"string\"\n[code]\nimport_path = \"package\"\n");
        _workspace.Write("lib/src/init.neb", Value);

        var errors = _workspace.Fail("lib", "build").Errors;
        Assert.Contains("'string' cannot be imported", errors);
        Assert.Contains("nebra.toml:1:1", errors);
        Assert.Contains("give the package another name", errors);
    }

    [Theory]
    [InlineData("root", "require(\"lib/sub/init.lua\")", "require(\"lib/one.lua\")")]
    [InlineData("package", "require(\"@me/app/lib/sub/init.lua\")", "require(\"@me/app/lib/one.lua\")")]
    [InlineData("relative", "require(\"./lib/sub/init.lua\")", "require(\"./lib/one.lua\")")]
    public void APathWithAnExtensionNamesTheFile(string importPath, string directory, string file)
    {
        var build = ProjectBuild.Run(config => (config.Name, config.Code.ImportPath, config.Code.ImportExtension) = ("@me/app", importPath, ".lua"),
            ("src/lib/sub/init.neb", Value), ("src/lib/one.neb", Value),
            ("src/main.neb", "import { value } from \"./lib/sub\"\nimport { value as again } from \"./lib/sub/init\"\nimport { value as one } from \"./lib/one\"\nprint(value, again, one)\n"));

        Assert.Empty(build.Errors);
        var lua = build.Lua("src/main.neb");
        Assert.Contains($"local value = {directory}.value\nlocal again = {directory}.value\nlocal one = {file}.value\n", lua);
    }

    [Theory]
    [InlineData("MODULES[%s]", "MODULES[\"b\"]")]
    [InlineData("require(%s) or error(\"x\")", "require(\"b\") or error(\"x\")")]
    [InlineData("(rawget)(_G, \"require\")(%s)", "(rawget)(_G, \"require\")(\"b\")")]
    [InlineData("require(%s)()", "require(\"b\")()")]
    public void AStatementThatIsNoPlainCallIsBoundToALocal(string statement, string loaded)
    {
        var build = ProjectBuild.Run(config => config.Code.ImportStatement = statement,
            ("src/b.neb", Value), ("src/main.neb", "import { value } from \"b\"\nimport \"b\"\nprint(value)\n"));

        Assert.Empty(build.Errors);
        Assert.Equal($"local _mod0 = {loaded}\nlocal value = _mod0.value\nlocal _mod1 = {loaded}\nprint(value)\n", build.Lua("src/main.neb"));
    }

    [Fact]
    public void AStatementThatEndsInACommentLoadsTheModuleOfADefaultMethod()
    {
        var build = ProjectBuild.Run(config => config.Code.ImportStatement = "require(%s) -- loaded",
            ("src/shown.neb", "local word = \"shown\"\nexport interface Shown\n    method show(): string return word end\nend\n"),
            ("src/main.neb", "import type { Shown } from \"shown\"\nclass Box implements Shown end\nprint(new Box():show())\n"));

        Assert.Empty(build.Errors);
        Assert.Contains("return (require(\"shown\") -- loaded\n).", build.Lua("src/main.neb"));
        Assert.DoesNotContain("loaded)", build.Lua("src/main.neb"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheInitOfADirectoryIsLoadedOnce(bool hasSources)
    {
        _workspace.Write("lib/nebra.toml", "name = \"lib\"\ngenerate_declarations = true\n[code]\nimport_path = \"package\"\n");
        _workspace.Write("lib/src/init.neb", "import { Thing } from \"./sub\"\nexport function make(): Thing\n    return new Thing()\nend\n");
        _workspace.Write("lib/src/sub/init.neb", "print(\"sub runs\")\nexport class Thing\nend\n");
        _workspace.Succeed("lib", "build");
        foreach (var file in (string[])["init", "sub/init"])
        {
            _workspace.Write($"app/nebra_modules/lib/{file}.lua", _workspace.Read($"lib/out/{file}.lua"));
            if (hasSources) _workspace.Write($"app/nebra_modules/lib/{file}.neb", _workspace.Read($"lib/src/{file}.neb"));
        }

        if (!hasSources) _workspace.Write("app/nebra_modules/lib/lib.d.neb", _workspace.Read("lib/out/lib.d.neb"));
        _workspace.Write("app/nebra_modules/lib/nebra.toml", "name = \"lib\"\n");
        _workspace.Write("app/nebra.toml", "name = \"app\"\n");
        _workspace.Write("app/src/main.neb", "import { make } from \"lib/init\"\nimport { Thing } from \"lib/sub/init\"\nimport { Thing as Same } from \"lib/sub\"\nprint(make() is Thing, make() is Same)\n");

        var output = _workspace.Succeed("app", "run").Output;
        Assert.Contains("true\ttrue", output);
        Assert.Equal(2, output.Split("sub runs").Length);
    }

    [Theory]
    [InlineData("Shapes", "Shapes or error(")]
    [InlineData("Own.Shapes", "Own and Own.Shapes or error(")]
    [InlineData("Own.Lib.Shapes", "Own and Own.Lib and Own.Lib.Shapes or error(")]
    public void APackageWithAGlobalIsImportedByItsGeneratedDeclaration(string global, string read)
    {
        var manifest = $"name = \"@me/shapes\"\nruntime_global = \"{global}\"\ngenerate_declarations = true\n";
        _workspace.Write("lib/nebra.toml", manifest);
        _workspace.Write("lib/src/init.neb", "export local size = 5\n");
        _workspace.Succeed("lib", "build");
        _workspace.Write("app/nebra_modules/@me/shapes/nebra.toml", manifest);
        _workspace.Write("app/nebra_modules/@me/shapes/shapes.d.neb", _workspace.Read("lib/out/shapes.d.neb"));
        _workspace.Write("app/nebra.toml", "name = \"app\"\n");
        _workspace.Write("app/src/main.neb", "import { size } from \"@me/shapes\"\nlocal double: number = size * 2\nprint(double)\n");
        _workspace.Succeed("app", "build");

        var consumer = _workspace.Read("app/out/main.lua");
        Assert.Contains(read, consumer);
        using var lua = new KeraLua.Lua();
        Assert.True(lua.DoString(consumer));
        Assert.EndsWith($"the package '@me/shapes' is not loaded: the global {global} is missing", lua.ToString(-1));
        lua.Pop(1);
        Assert.False(lua.DoString(_workspace.Read("lib/out/init.lua")), lua.ToString(-1));
        lua.Pop(1);
        Assert.False(lua.DoString(consumer), lua.ToString(-1));
    }

    [Theory]
    [InlineData("export local value = 1", "value")]
    [InlineData("local count = 1\nexport function run()\nend", "run")]
    [InlineData("export class Box\nend", "Box")]
    [InlineData("export enum Color\n    Red\nend", "Color")]
    [InlineData("export { value as other } from \"b\"", "other")]
    [InlineData("export extend string\n    function twice(): string\n        return self .. self\n    end\nend", "twice")]
    [InlineData("local unit = 2\nexport interface Sized\n    method size(): number\n        return unit\n    end\nend", "Sized")]
    public void ValuesExportedBesideAReturnAreReported(string exports, string name)
    {
        foreach (var returned in (string[])["return { size = 1 }", "return"])
        {
            var error = Assert.Single(ProjectBuild.Run(_ => { }, ("src/b.neb", Value), ("src/a.neb", $"{exports}\n{returned}\n")).Errors);
            Assert.Equal((DiagnosticCode.ErrReturnBesideExports, exports.Split('\n').Length + 1), (error.Code, error.Span.StartLn));
            Assert.Equal($"this file exports '{name}', which is lost when the file returns a value of its own", error.Message);
        }
    }

    [Theory]
    [InlineData("export interface Shape\n    size: number\nend\nreturn { size = 1 }")]
    [InlineData("export contract Shape\n    size: number\nend\nreturn { size = 1 }")]
    [InlineData("export { Shape } from \"b\"\nreturn 1")]
    [InlineData("export interface Sized\n    method size(): number\n        return 1\n    end\nend\nreturn 1")]
    [InlineData("export local value = 1\nif value > 1 then\n    return\nend\nprint(value)")]
    [InlineData("export local value = 1")]
    [InlineData("return 1")]
    public void TypesCanBeExportedBesideAReturn(string source)
    {
        Assert.Empty(ProjectBuild.Run(_ => { }, ("src/b.neb", "export interface Shape\n    size: number\nend\n"), ("src/a.neb", source + "\n")).Errors);
    }

    [Theory]
    [InlineData("Orm", "main.neb", "print(1)\n", "there is no 'init.neb' in the source directory 'src'")]
    [InlineData("Orm", "init.neb", "print(1)\n", "'init.neb' exports no value")]
    [InlineData("Orm", "init.neb", "export interface Shape\n    size: number\nend\n", "'init.neb' exports no value")]
    [InlineData("Orm", "init.neb", "return { size = 1 }\n", "'init.neb' returns a value instead of exporting names")]
    [InlineData("Orm", "init.neb", Value, null)]
    [InlineData(null, "init.neb", "print(1)\n", null)]
    public void AGlobalThatNothingSetsIsReported(string? global, string file, string source, string? reason)
    {
        var diagnostics = ProjectBuild.Run(config => config.RuntimeGlobal = global, ("src/" + file, source)).Compiler.Diagnostics.Diagnostics;

        if (reason == null) Assert.Empty(diagnostics);
        else Assert.Equal((DiagnosticCode.WrnRuntimeGlobalUnset, $"the runtime_global 'Orm' is never set: {reason}"), (Assert.Single(diagnostics).Code, diagnostics[0].Message));
    }
}
