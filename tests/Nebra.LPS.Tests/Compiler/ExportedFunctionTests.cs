using Nebra.Runtime;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>An exported function belongs to its module and reaches others through an import only.</summary>
public sealed class ExportedFunctionTests
{
    [Fact]
    public void AnExportedFunctionIsNoGlobal()
    {
        var build = ProjectBuild.Run(null, ("src/main.neb",
            "export function outer(): string\n    return inner()\nend\n\nexport function inner(): string\n    return \"inner\"\nend\n\nassert(outer() == \"inner\")\n"));

        Assert.Empty(build.Errors);
        using var runtime = new NebraRuntime();
        Assert.Null(runtime.LoadAndRun(build.Lua("src/main.neb"), "main"));
        Assert.Null(runtime.LoadAndRun("assert(_G.outer == nil and _G.inner == nil)", "check"));
    }

    [Fact]
    public void OverloadsOfAnExportedFunctionAreNoGlobals()
    {
        var build = ProjectBuild.Run(null, ("src/main.neb",
            "export function pick(value: number): string\n    return \"number\"\nend\n\nexport function pick(value: string): string\n    return \"string\"\nend\n\nassert(pick(1) == \"number\" and pick(\"\") == \"string\")\n"));

        Assert.Empty(build.Errors);
        using var runtime = new NebraRuntime();
        Assert.Null(runtime.LoadAndRun(build.Lua("src/main.neb"), "main"));
        Assert.Null(runtime.LoadAndRun("assert(_G.pick == nil)", "check"));
    }

    [Fact]
    public void AFunctionThatIsNotExportedStaysGlobal()
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", "function shared(): number\n    return 1\nend\n"));

        using var runtime = new NebraRuntime();
        Assert.Null(runtime.LoadAndRun(build.Lua("src/main.neb"), "main"));
        Assert.Null(runtime.LoadAndRun("assert(shared() == 1)", "check"));
    }

    [Fact]
    public void AnAnnotationMayExportALocalApplyFunction()
    {
        var build = ProjectBuild.Run(config => config.Annotations = ["annotations"],
            ("annotations/Keep.neb", "export local annotation = { target = \"Class\" }\n\nexport local function apply(target, args)\n    return target\nend\n"),
            ("src/main.neb", "@Keep\nclass Point\nend\n\nprint(new Point())\n"));

        Assert.Empty(build.Errors);
    }
}
