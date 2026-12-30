using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>An annotation file is compiled like any other, and what is wrong with it is reported where it is.</summary>
public sealed class AnnotationFileTests
{
    private const string Main = "@Mark\nclass Box\nend\n\nprint(new Box(), marked)\n";
    private const string Meta = "export local annotation = { targets = { \"Class\" } }\n";
    private const string Apply = "export function apply(target, args)\n    return { target, ir.localDecl(\"marked\", ir.boolLiteral(true)) }\nend\n";

    private static ProjectBuild Build(params (string Name, string Source)[] annotations) => BuildWith(Main, annotations);

    private static ProjectBuild BuildWith(string main, params (string Name, string Source)[] annotations) =>
        ProjectBuild.Run(config => config.Annotations = ["annotations"], annotations.Select(file => ("annotations/" + file.Name, file.Source)).Append(("src/main.neb", main)).ToArray());

    private static Diagnostic SingleError(ProjectBuild build, string file, int line)
    {
        var error = Assert.Single(build.Errors);
        Assert.Equal(Path.Combine(build.Root, "annotations", file), error.Span.File);
        Assert.Equal(line, error.Span.StartLn);
        return error;
    }

    [Theory]
    [InlineData("export function apply(target, args)\n    local size: number = \"text\"\n    return target\nend\n", 3, DiagnosticCode.ErrTypeMismatch)]
    [InlineData("export function apply(target, args)\n    return ir.stringLiteral(5)\nend\n", 3, DiagnosticCode.ErrTypeMismatch)]
    [InlineData("export function apply(target, args)\n    return ir.stringLitteral(\"text\")\nend\n", 3, DiagnosticCode.ErrNoSuchMember)]
    [InlineData("export function apply(target, args)\n    return targt\nend\n", 3, DiagnosticCode.ErrUndeclaredSymbol)]
    [InlineData("export function apply(target, args)\n    print(args.message)\n    return target\nend\n", 3, DiagnosticCode.ErrNoSuchKey)]
    public void AMistakeInTheCodeIsReportedWhereItIs(string apply, int line, DiagnosticCode code) =>
        Assert.Equal(code, SingleError(Build(("Mark.neb", Meta + apply)), "Mark.neb", line).Code);

    [Fact]
    public void ASyntaxErrorIsReportedWhereItIs() => SingleError(Build(("Mark.neb", Meta + "export function apply(target, args)\n    return = 5\nend\n")), "Mark.neb", 3);

    [Fact]
    public void AMistakeInAnImportedModuleIsReportedThere()
    {
        var build = Build(("Mark.neb", "import { shout } from \"./text\"\n" + Meta + Apply.Replace("true", "shout(\"a\") == \"A\"")), ("text.neb", "export function shout(text: string): string\n    return 5\nend\n"));

        SingleError(build, "text.neb", 2);
    }

    [Theory]
    [InlineData("export local annotation = { targets = { \"Clas\" } }\n", "unknown target 'Clas'")]
    [InlineData("export local annotation = { targets = { 5 } }\n", "a target is a string")]
    [InlineData("export local annotation = { targets = {} }\n", "names no target")]
    [InlineData("export local annotation = { targets = { \"Class\" }, params = \"text\" }\n", "`params` has to be a table")]
    [InlineData("export local annotation = { targets = { \"Class\" }, params = { \"text\" } }\n", "a parameter is declared as")]
    [InlineData("export local annotation = { targets = { \"Class\" }, params = { text = { type = \"text\" } } }\n", "the type of the parameter 'text' has to be one of")]
    [InlineData("export local annotation = { targets = { \"Class\" }, params = { text = { type = \"string\", default = 5 } } }\n", "the default of the parameter 'text' has to be a string, but is a number")]
    [InlineData("export local annotation = { targets = { \"Class\" }, params = { text = { default = print } } }\n", "has to be a constant literal")]
    [InlineData("export local annotation = { targets = { \"Class\" }, params = { text = { required = \"no\" } } }\n", "`required` of the parameter 'text' has to be true or false")]
    [InlineData("export local annotation = { targets = { \"Class\" }, params = { text = { required = false }, text = { required = false } } }\n", "the parameter 'text' is declared twice")]
    [InlineData("export local annotation = 5\n", "has to be a table")]
    [InlineData("local other = 5\n", "missing `export local annotation")]
    public void AMistakeInTheDeclarationIsReportedWhereItIs(string meta, string problem)
    {
        var error = SingleError(Build(("Mark.neb", meta + Apply)), "Mark.neb", 1);

        Assert.Equal(DiagnosticCode.ErrAnnotationMetaInvalid, error.Code);
        Assert.Contains(problem, error.Message);
    }

    [Fact]
    public void AFileWithoutApplyIsReported() => Assert.Equal(DiagnosticCode.ErrAnnotationMissingApply, SingleError(Build(("Mark.neb", Meta)), "Mark.neb", 1).Code);

    [Fact]
    public void AnAnnotationInAnAnnotationFileIsReported() =>
        Assert.Equal(DiagnosticCode.ErrAnnotationInAnnotationFile, SingleError(Build(("Mark.neb", Meta + "@Mark\nlocal function helper(): nil\nend\nhelper()\n" + Apply)), "Mark.neb", 2).Code);

    [Fact]
    public void TwoFilesOfOneNameAreBothNamed()
    {
        var error = SingleError(Build(("Mark.neb", Meta + Apply), ("more/Mark.neb", Meta + Apply)), "more/Mark.neb", 1);

        Assert.Equal("The annotation 'Mark' is defined in 'annotations/Mark.neb' and in 'annotations/more/Mark.neb'", error.Message);
    }

    [Theory]
    [InlineData("if target.name ~= nil then error(\"no way\") end", "annotations/Mark.neb:4: no way")]
    [InlineData("local missing: any = nil\n    print(missing.name)", "annotations/Mark.neb:5: attempt to index")]
    [InlineData("fail()", "annotations/text.neb:2: from the helper")]
    public void AnErrorWhileRunningNamesTheLineItIsRaisedIn(string code, string expected)
    {
        var build = Build(("Mark.neb", "import { fail } from \"./text\"\n" + Meta + "export function apply(target, args)\n    " + code + "\n    if #target.fields > 0 then fail() end\n    return target\nend\n"),
            ("text.neb", "export function fail(): nil\n    error(\"from the helper\")\nend\n"));

        var error = build.Errors[0];
        Assert.Equal(DiagnosticCode.ErrAnnotationRuntimeError, error.Code);
        Assert.Contains(expected, error.Message);
        Assert.Equal(Path.Combine(build.Root, "src/main.neb"), error.Span.File);
    }

    [Fact]
    public void AnAnnotationIsWrittenTwiceOnOneTarget()
    {
        var build = BuildWith("@Mark(\"a\")\n@Mark(\"b\")\nclass Box\nend\nprint(new Box(), a, b)\n",
            ("Mark.neb", "export local annotation = { targets = { \"Class\" }, params = { name = { type = \"string\" } } }\nexport function apply(target, args)\n    return { target, ir.localDecl(args.name, ir.boolLiteral(true)) }\nend\n"));

        Assert.Empty(build.Errors);
    }

    [Fact]
    public void AnAnnotationThatNeverEndsIsStopped()
    {
        var build = BuildWith("@Mark\nclass Box\nend\nprint(new Box())\n", ("Mark.neb", Meta + "export function apply(target, args)\n    local count = 0\n    while true do\n        count = count + 1\n    end\nend\n"));

        Assert.Contains("runs for more than 5 seconds", Assert.Single(build.Errors).Message);
    }

    [Theory]
    [InlineData("5.1")]
    [InlineData("jit")]
    public void AnAnnotationRunsOnLua54WhateverTheProjectTargets(string target)
    {
        var build = ProjectBuild.Run(config =>
        {
            config.Annotations = ["annotations"];
            config.Target = target == "jit" ? LuaVersion.LuaJIT : LuaVersion.Lua51;
            config.Code.IndexBase = 0;
            config.Minify = true;
        }, ("annotations/Mark.neb", Meta + "export function apply(target, args)\n    local whole = 7 // 2\n    return { target, ir.localDecl(\"marked\", ir.stringLiteral(tostring(math.type(whole)) .. (whole << 1) .. target.fields[1].name.name)) }\nend\n"),
            ("src/main.neb", "@Mark\nclass Box\n    size: number = 1\nend\n\nprint(new Box(), marked)\n"));

        Assert.Empty(build.Errors);
        Assert.Contains("integer6size", build.Lua("src/main.neb"));
    }

    [Fact]
    public void AnAnnotationPathThatDoesNotExistIsReported()
    {
        var error = Assert.Single(ProjectBuild.Run(config => config.Annotations = ["annotations"], ("src/main.neb", "print(1)\n")).Errors);

        Assert.Equal(DiagnosticCode.ErrAnnotationPathNotFound, error.Code);
        Assert.Contains("'annotations'", error.Message);
    }

    [Fact]
    public void TwoAnnotationsOfOneNameAreReported()
    {
        var error = Assert.Single(Build(("Mark.neb", Meta + Apply), ("more/Mark.neb", Meta + Apply)).Errors);

        Assert.Equal(DiagnosticCode.ErrAnnotationDuplicateName, error.Code);
        Assert.Contains("Mark.neb", error.Message);
        Assert.Contains(Path.Combine("more", "Mark.neb"), error.Message);
    }

    [Fact]
    public void AnAnnotationFileThatCannotBeReadIsReported()
    {
        var readable = ProjectBuild.Run(config => config.Annotations = ["annotations"], ("annotations/Mark.neb", Meta + Apply), ("src/main.neb", "print(1)\n"));
        if (readable.WithUnreadable("annotations/Mark.neb") is not { } build) return;

        var error = Assert.Single(build.Errors);
        Assert.Equal(DiagnosticCode.ErrAnnotationFileUnreadable, error.Code);
        Assert.Contains("Mark.neb", error.Message);
    }

    [Fact]
    public void AMistakeInAFileOfGlobalsIsTheOnlyOneReported()
    {
        var build = ProjectBuild.Run(config =>
        {
            config.Annotations = ["annotations"];
            config.Globals = ["types"];
        }, ("annotations/Mark.neb", Meta + Apply), ("annotations/Other.neb", Meta + Apply), ("types/host.d.neb", "declare function f(): { a: string, [\"...\"]: any }\n"), ("src/main.neb", Main));

        var error = Assert.Single(build.Errors);
        Assert.Equal(DiagnosticCode.ErrUnexpectedToken, error.Code);
        Assert.Equal(Path.Combine(build.Root, "types/host.d.neb"), error.Span.File);
    }

    [Fact]
    public void AnAnnotationKnowsNothingOfTheHost()
    {
        var build = ProjectBuild.Run(config =>
        {
            config.Annotations = ["annotations"];
            config.Globals = ["types"];
        }, ("annotations/Mark.neb", Meta + "export function apply(target, args)\n    hostFunction()\n    return target\nend\n"), ("types/host.d.neb", "declare function hostFunction(): nil\n"), ("src/main.neb", Main));

        Assert.Equal(DiagnosticCode.ErrUndeclaredSymbol, SingleError(build, "Mark.neb", 3).Code);
    }

    [Fact]
    public void AClassWithOneConstructorHasItByName()
    {
        const string logged = "export function apply(target, args)\n    table.insert(target.constructor.body, ir.exprStmt(ir.call(\"print\", { ir.stringLiteral(\"made\") })))\n    return target\nend\n";
        var build = BuildWith("@Mark\nclass Box\n    constructor()\n        print(1)\n    end\nend\n\nprint(new Box())\n", ("Mark.neb", Meta + logged));

        Assert.Empty(build.Errors);
        Assert.Contains("print(\"made\")", build.Lua("src/main.neb"));
    }
}
