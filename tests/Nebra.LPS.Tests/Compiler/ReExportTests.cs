using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Names that reach a module through the re-exports of other modules.</summary>
public sealed class ReExportTests
{
    private const string Model = "export class Model\n    id: number = 7\nend\n\nexport interface Shape\n    area: number\nend\n\nexport enum Color\n    Red\n    Green\nend\n";
    private const string Describe = "export function describe(value: number): string\n    return \"n\"\nend\n\nexport function describe(value: string): boolean\n    return true\nend\n";

    private static ProjectBuild Build(params (string Name, string Source)[] files) => ProjectBuild.Run(null, files);

    [Theory]
    [InlineData("a", "b", "c")]
    [InlineData("c", "b", "a")]
    [InlineData("b", "c", "a")]
    public void TypesArriveWhateverOrderTheFilesAreReadIn(string first, string second, string third)
    {
        var files = new Dictionary<string, (string Name, string Source)>
        {
            ["a"] = ("src/model.neb", Model),
            ["b"] = ("src/inner.neb", "export { Model, Shape as Form, Color } from \"model\"\n"),
            ["c"] = ("src/outer.neb", "export { Model as Entity, Form, Color } from \"inner\"\n"),
        };
        var main = ("src/main.neb", "import { Entity, Form, Color } from \"outer\"\n\nclass Player extends Entity\nend\n\nlocal entity: Entity = new Player()\nlocal shape: Form = { area = 2 }\nlocal color: Color = Color.Green\nprint(entity instanceof Entity, entity.id, shape.area, color)\n");

        Assert.Empty(Build(main, files[first], files[second], files[third]).Errors);
        Assert.Empty(Build(files[first], files[second], files[third], main).Errors);
    }

    [Fact]
    public void EveryOverloadArrives()
    {
        var build = Build(
            ("src/main.neb", "import { tell } from \"outer\"\n\nlocal text: string = tell(1)\nlocal flag: boolean = tell(\"x\")\nlocal wrong: number = tell(\"x\")\nprint(text, flag, wrong)\n"),
            ("src/outer.neb", "export { describe as tell } from \"inner\"\n"),
            ("src/inner.neb", "export { describe } from \"describe\"\n"),
            ("src/describe.neb", Describe));

        var error = Assert.Single(build.Errors);
        Assert.Equal(DiagnosticCode.ErrTypeMismatch, error.Code);
        Assert.Equal(5, error.Span.StartLn);
    }

    [Fact]
    public void AnInterfaceUnderAnotherNameIsNotLookedUpAtRuntime()
    {
        var build = Build(
            ("src/main.neb", "import { Shape as Form } from \"outer\"\n\nlocal shape: Form = { area = 2 }\nprint(shape.area)\n"),
            ("src/outer.neb", "export { Shape, Model } from \"model\"\n"),
            ("src/model.neb", Model));

        Assert.Empty(build.Errors);
        Assert.DoesNotContain("Form", build.Lua("src/main.neb"));
        Assert.DoesNotContain("Shape", build.Lua("src/outer.neb"));
        Assert.Contains("Model", build.Lua("src/outer.neb"));
    }

    [Theory]
    [InlineData("import { Model } from \"model\"\nexport { Model } from \"model\"\n")]
    [InlineData("export { Model } from \"model\"\nimport { Model } from \"./model\"\n")]
    [InlineData("import type { Model } from \"model\"\nexport { Model } from \"model\"\n")]
    public void ANameImportedAndPassedOnIsReadOnce(string imports)
    {
        var build = Build(("src/main.neb", imports + "print(new Model())\n"), ("src/model.neb", Model));

        Assert.Empty(build.Errors);
        Assert.StartsWith("local Model = require(\"model\").Model\nprint(Model.new())\nreturn {", build.Lua("src/main.neb"));
    }

    [Fact]
    public void ADeclaredModuleCanImportAndPassOnAName()
    {
        const string declared = "declare module \"inner\"\n    class Item\n        size: number\n    end\nend\ndeclare module \"outer\"\n    import type { Item } from \"inner\"\n    export { Item } from \"inner\"\n    function make(): Item\nend\n";
        var build = ProjectBuild.Run(config => config.Globals = ["types"], ("types/outer.d.neb", declared),
            ("src/main.neb", "import { make, Item } from \"outer\"\nlocal item: Item = make()\nlocal wrong: string = item.size\nprint(wrong)\n"));

        Assert.Equal([(DiagnosticCode.ErrTypeMismatch, 3)], build.Errors.Select(error => (error.Code, error.Span.StartLn)));
    }
}
