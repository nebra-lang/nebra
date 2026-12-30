using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>Nothing written in an annotation or in the declaration of one is left out without a word.</summary>
public sealed class MisplacedAnnotationArgumentTests
{
    [Theory]
    [InlineData("{ tragets = { \"Class\" } }", 29, "the `annotation` table has no entry `tragets`; it takes `targets`, `target`, `params`")]
    [InlineData("{ [\"tragets\"] = { \"Class\" } }", 30, "the `annotation` table has no entry `tragets`; it takes `targets`, `target`, `params`")]
    [InlineData("{ targets = { \"Class\" }, \"Class\" }", 52, "every entry of the `annotation` table needs one of the names `targets`, `target`, `params`")]
    [InlineData("{ targets = { \"Class\" }, targets = { \"Class\" } }", 52, "the `annotation` table has the entry `targets` twice")]
    [InlineData("{ targets = { \"Class\" }, params = { size = { defalt = 1, required = false } } }", 72, "the parameter 'size' has no entry `defalt`; it takes `type`, `default`, `required`")]
    [InlineData("{ targets = { \"Class\" }, params = { size = { \"number\", required = false } } }", 72, "every entry of the parameter 'size' needs one of the names `type`, `default`, `required`")]
    [InlineData("{ targets = { \"Class\" }, params = { size = { default = 1, default = 2 } } }", 85, "the parameter 'size' has the entry `default` twice")]
    public void AnEntryThatMeansNothingIsReportedAtItsName(string annotation, int column, string problem)
    {
        var build = ProjectBuild.Run(config => config.Annotations = ["annotations"],
            ("annotations/Mark.neb", $"export local annotation = {annotation}\nexport function apply(target, args)\n    return target\nend\n"), ("src/main.neb", "print(1)\n"));
        var error = Assert.Single(build.Errors);

        Assert.Equal((DiagnosticCode.ErrAnnotationMetaInvalid, 1, column), (error.Code, error.Span.StartLn, error.Span.StartCol));
        Assert.EndsWith(problem, error.Message);
    }

    [Fact]
    public void AnEntryMayHaveItsNameInBrackets()
    {
        var build = ProjectBuild.Run(config => config.Annotations = ["annotations"],
            ("annotations/Mark.neb", "export local annotation = { [\"targets\"] = { \"Class\" }, [\"params\"] = { [\"size\"] = { [\"type\"] = \"number\" } } }\nexport function apply(target, args)\n    return { target, ir.localDecl(\"size\", ir.numberLiteral(args.size)) }\nend\n"),
            ("src/main.neb", "@Mark(size = 3)\nclass Box\nend\nprint(new Box(), size)\n"));

        Assert.Empty(build.Errors);
        Assert.Contains("local size = 3", build.Lua("src/main.neb"));
    }

    [Theory]
    [InlineData("@range(min = 1, 5)", "number", 21, DiagnosticCode.ErrAnnotationArgRepeated, "is given the argument 'min' twice")]
    [InlineData("@range(5, min = 2)", "number", 15, DiagnosticCode.ErrAnnotationArgRepeated, "is given the argument 'min' twice")]
    [InlineData("@range(1, max = 2, max = 3)", "number", 24, DiagnosticCode.ErrAnnotationArgRepeated, "is given the argument 'max' twice")]
    [InlineData("@length(3, min = 5)", "string", 16, DiagnosticCode.ErrAnnotationArgRepeated, "is given the argument 'min' twice")]
    [InlineData("@range(1, 2, 3)", "number", 18, DiagnosticCode.ErrAnnotationArgUnknown, "does not accept more than 2 arguments")]
    [InlineData("@length(maximum = 5)", "string", 13, DiagnosticCode.ErrAnnotationArgUnknown, "does not accept argument 'maximum'")]
    [InlineData("@pattern(text = \"a\")", "string", 14, DiagnosticCode.ErrAnnotationArgUnknown, "does not accept argument 'text'")]
    [InlineData("@pattern(\"a\", \"b\")", "string", 19, DiagnosticCode.ErrAnnotationArgUnknown, "does not accept more than one argument")]
    public void AnArgumentOfARuleThatHasNoPlaceIsReported(string rule, string type, int column, DiagnosticCode code, string message)
    {
        var error = Assert.Single(ProjectBuild.Run(null, ("src/main.neb", $"contract T\n    {rule}\n    value: {type}\nend\n")).Errors);

        Assert.Equal((code, 2, column), (error.Code, error.Span.StartLn, error.Span.StartCol));
        Assert.EndsWith(message, error.Message);
    }

    [Theory]
    [InlineData("@overrideCtor(\"a\", \"b\")", DiagnosticCode.ErrAnnotationArgUnknown, "does not accept more than one argument")]
    [InlineData("@overrideCtor(\"a\", template = \"b\")", DiagnosticCode.ErrAnnotationArgRepeated, "is given the argument 'template' twice")]
    [InlineData("@overrideCtor(\"a\") @overrideCtor(\"b\")", DiagnosticCode.ErrAnnotationArgRepeated, "is given the argument 'template' twice")]
    [InlineData("@reflectable(1)", DiagnosticCode.ErrAnnotationArgUnknown, "does not accept arguments")]
    public void AnArgumentOfABuiltinAnnotationThatHasNoPlaceIsReported(string annotation, DiagnosticCode code, string message)
    {
        var error = Assert.Single(ProjectBuild.Run(null, ("src/main.neb", $"{annotation}\ndeclare class Box\nend\n")).Errors);

        Assert.Equal(code, error.Code);
        Assert.EndsWith(message, error.Message);
    }

    [Theory]
    [InlineData("\"Host.Extend($name)\", \"read\", \"write\"")]
    [InlineData("index = \"read\", newindex = \"write\", template = \"Host.Extend($name)\"")]
    [InlineData("newindex = \"write\", \"Host.Extend($name)\", \"read\"")]
    public void ArgumentsOfABuiltinAnnotationCountInAnyOrder(string arguments)
    {
        var build = ProjectBuild.Run(null, ("src/main.neb",
            $"@overrideInherit({arguments})\ndeclare class Host\nend\nclass Box extends Host\n    operator [](key: string): number return 1 end\n    operator []=(key: string, value: number): nil end\nend\nprint(Box)\n"));

        Assert.Empty(build.Errors);
        var lua = build.Lua("src/main.neb");
        Assert.Contains("Host.Extend(\"Box\")", lua);
        Assert.Contains("read", lua);
        Assert.Contains("write", lua);
    }
}
