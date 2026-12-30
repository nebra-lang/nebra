using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The messages, the help texts and the Lua for a class itself that was kept somewhere without a declared type.</summary>
public sealed class ClassValueMessageTests
{
    private const string Types = "class Box\n    size: number = 1\n    static count: number = 0\n    function area(): number return self.size end\n    operator +(other: Box): number return self.size + other.size end\nend\nabstract class Base\nend\nextend Box\n    function doubled(): number return self.size * 2 end\n    get half(): number return self.size / 2 end\nend\nlocal function take(box: Box): number return box.size end\nlocal kept = Box\nlocal kinds = { box = Box, base = Base }\n";

    private const string Host = "@overrideInherit(\"$base.Inherit($name)\")\n@overrideCtor(\"$class($args)\")\n@overrideIs(\"$value:IsA($class)\")\ndeclare class Prop\n    static count: number\n    constructor(location: number)\nend\nclass Crate extends Prop\nend\n";

    private static Diagnostic Only(string source) => Assert.Single(ProjectBuild.Run(null, ("src/main.neb", Types + source)).Compiler.Diagnostics.Diagnostics);

    [Theory]
    [InlineData("print(take(Box))\n", "Box", "class Box", "'Box' is the class itself, not an instance of it; 'new Box(...)' creates one")]
    [InlineData("print(take(kept))\n", "Box", "class Box", "this is the class 'Box' itself, not an instance of it; 'new kept(...)' creates one")]
    [InlineData("print(take(kinds.box))\n", "Box", "class Box", "this is the class 'Box' itself, not an instance of it")]
    [InlineData("local base: Base = kinds.base\nprint(base)\n", "Base", "class Base", "this is the class 'Base' itself, not an instance of it; create an object of a class extending it")]
    [InlineData("print(kept + new Box())\n", "Box", "class Box", "this is the class 'Box' itself, not an instance of it; 'new kept(...)' creates one")]
    [InlineData("print(kept())\n", "function", "class Box", "an instance is created with 'new kept(...)'")]
    public void AClassIsNoInstanceWhereverItComesFrom(string source, string expected, string given, string help)
    {
        var error = Only(source);

        Assert.Equal(DiagnosticCode.ErrTypeMismatch, error.Code);
        Assert.Equal($"expected '{expected}', but got '{given}'", error.Message);
        Assert.Equal(help, error.Help);
    }

    [Theory]
    [InlineData("print(kept.size)\n", "'size' is a field of the instances of 'Box', the class itself does not have it")]
    [InlineData("print(kinds.box.size)\n", "'size' is a field of the instances of 'Box', the class itself does not have it")]
    [InlineData("print(kept:doubled())\n", "'doubled' is a method of the instances of 'Box', the class itself does not have it")]
    [InlineData("print(Box:doubled())\n", "'doubled' is a method of the instances of 'Box', the class itself does not have it")]
    [InlineData("print(kept.half)\n", "'half' is a property of the instances of 'Box', the class itself does not have it")]
    public void AMemberOfTheInstancesIsNotOneOfTheClass(string source, string message)
    {
        var error = Only(source);

        Assert.Equal(DiagnosticCode.ErrInstanceMemberOfClass, error.Code);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void AMissingMethodOfTheClassIsDeclaredStatic()
    {
        var error = Only("print(kept:nothing())\n");

        Assert.Equal(DiagnosticCode.ErrNoSuchMethod, error.Code);
        Assert.Equal("type 'Box' has no method 'nothing'", error.Message);
        Assert.Equal("check the method name for a typo, or declare it in 'Box' as 'static function nothing()'", error.Help);
    }

    [Theory]
    [InlineData("kept.count = 2\nkept.count++\nprint(Box.count)\n")]
    [InlineData("print(kept is Box, kept instanceof Box, kept == Box, kept == new Box())\n")]
    [InlineData("local current = Base\ncurrent = Box\nprint(current)\n", "extends Base")]
    [InlineData("local counted: { count: number } = kept\nlocal any: table = kept\nprint(counted, any)\n")]
    public void WhatAClassCanDoIsNotReported(string source, string extended = "")
    {
        var types = extended == "" ? Types : "abstract class Base\nend\nclass Box extends Base\nend\n";

        Assert.Empty(ProjectBuild.Run(null, ("src/main.neb", types + source)).Compiler.Diagnostics.Diagnostics);
    }

    [Fact]
    public void AVariableHoldingAHostClassCreatesItsObjectsLikeTheClass()
    {
        var build = ProjectBuild.Run(null, ("src/main.neb", Host + "local prop = Prop\nlocal crate = Crate\nprint(new prop(1), new crate(2), prop.count)\n"));

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
        Assert.Contains("print(prop(1), crate(2), prop.count)", build.Lua("src/main.neb"));
    }

    [Fact]
    public void AnEnumOfAModuleKeptInAVariableHasItsMembers()
    {
        var build = ProjectBuild.Run(null,
            ("src/shapes.neb", "export enum Color\n    Red\n    Green\nend\n"),
            ("src/main.neb", "import * as shapes from \"shapes\"\nimport { Color } from \"shapes\"\nlocal same = shapes\nlocal color: Color = same.Color.Red\nprint(color)\n"));

        Assert.Empty(build.Compiler.Diagnostics.Diagnostics);
    }
}
