using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>What an annotation can be written on, what it may answer there, and the arguments it takes.</summary>
public sealed class AnnotationTargetTests
{
    private const string AllTargets = "\"Function\", \"LocalFunction\", \"Variable\", \"Parameter\", \"Enum\", \"EnumMember\", \"Class\", \"ClassMethod\", \"ClassField\", \"ClassConstructor\", \"ClassAccessor\", \"Interface\", \"InterfaceMethod\", \"InterfaceField\", \"Extend\", \"ExtensionMethod\"";

    private static string Definition(string apply, string parameters = "", string targets = AllTargets) =>
        $"export local annotation = {{\n    targets = {{ {targets} }},\n    params = {{ {parameters} }}\n}}\n\nexport function apply(target, args)\n    {apply}\nend\n";

    private static ProjectBuild Build(string main, params (string Name, string Source)[] annotations) => ProjectBuild.Run(config =>
    {
        config.Annotations = ["annotations"];
        config.Reflection.Mode = Configuration.ReflectionMode.None;
        config.Code.StripUnused = false;
    }, annotations.Select(file => ("annotations/" + file.Name + ".neb", file.Source)).Append(("src/main.neb", main)).ToArray());

    private static string Lua(ProjectBuild build)
    {
        Assert.True(build.Errors.Count == 0, string.Join("\n", build.Errors.Select(error => error.Message)));
        return build.Lua("src/main.neb");
    }

    private const string Rename = "local name = target.name\n    if target.__kind == \"FunctionDecl\" then name = target.namePath[1] end\n    if target.__kind == \"LocalDecl\" then name = target.variables[1].name end\n    name.name = \"renamed\"\n    return target";

    [Theory]
    [InlineData("@Rename\nfunction work(): nil\nend\n", "function renamed()")]
    [InlineData("@Rename\nlocal function work(): nil\nend\nrenamed()\n", "local function renamed()")]
    [InlineData("@Rename\nlocal value = 1\nprint(renamed)\n", "local renamed = 1")]
    [InlineData("function work(@Rename value: number): nil\n    print(renamed)\nend\n", "function work(renamed)")]
    [InlineData("local work = function(@Rename value: number): nil\n    print(renamed)\nend\nwork(1)\n", "function(renamed)")]
    [InlineData("@Rename\nenum Color\n    Red\nend\nprint(renamed.Red)\n", "renamed")]
    [InlineData("enum Color\n    @Rename\n    Red\nend\nprint(Color.renamed)\n", "renamed = 0")]
    [InlineData("@Rename\nclass Box\nend\nprint(new renamed())\n", "renamed.new()")]
    [InlineData("class Box\n    @Rename\n    function open(): nil\n    end\nend\nnew Box():renamed()\n", ":renamed()")]
    [InlineData("class Box\n    @Rename\n    size: number = 1\nend\nprint(new Box().renamed)\n", "renamed = 1")]
    [InlineData("class Box\n    function open(@Rename value: number): nil\n        print(renamed)\n    end\nend\nnew Box():open(1)\n", "open(renamed)")]
    [InlineData("class Box\n    constructor(@Rename value: number)\n        print(renamed)\n    end\nend\nprint(new Box(1))\n", "(renamed)")]
    [InlineData("class Box\n    @Rename\n    get size(): number\n        return 1\n    end\nend\nprint(new Box().renamed)\n", "renamed")]
    [InlineData("@Rename\ninterface Shape\n    method area(): number\n        return 1\n    end\nend\nclass Box implements renamed\nend\nprint(new Box():area())\n", "renamed")]
    [InlineData("interface Shape\n    @Rename\n    method area(): number\n        return 1\n    end\nend\nclass Box implements Shape\nend\nprint(new Box():renamed())\n", ":renamed()")]
    [InlineData("interface Shape\n    @Rename\n    size: number\nend\nlocal shape: Shape = { renamed = 1 }\nprint(shape.renamed)\n", "shape.renamed")]
    [InlineData("extend number\n    @Rename\n    function twice(): number\n        return self * 2\n    end\nend\nprint((1):renamed())\n", "renamed")]
    [InlineData("extend number\n    function times(@Rename factor: number): number\n        return self * renamed\n    end\nend\nprint((1):times(2))\n", "* renamed")]
    public void AnAnnotationRewritesEveryKindOfTarget(string main, string expected) => Assert.Contains(expected, Lua(Build(main, ("Rename", Definition(Rename)))));

    [Theory]
    [InlineData("class Box\n    @Log\n    constructor()\n        print(\"body\")\n    end\nend\nprint(new Box())\n")]
    [InlineData("class Box\n    @Log\n    constructor()\n        print(\"body\")\n    end\n    constructor(size: number)\n        print(size)\n    end\nend\nprint(new Box())\n")]
    [InlineData("extend number\n    @Log\n    function show(): nil\n        print(\"body\")\n    end\nend\n(1):show()\n")]
    [InlineData("extend number\n    @Log\n    get half(): number\n        return self / 2\n    end\nend\nprint((1).half)\n")]
    [InlineData("class Box\n    @Log\n    operator +(other: Box): Box\n        return other\n    end\nend\nprint(new Box() + new Box())\n")]
    [InlineData("class Box\n    @Log\n    set size(value: number)\n        print(\"body\")\n    end\nend\nlocal box = new Box()\nbox.size = 1\n")]
    public void AnAnnotationAddsToTheBodyOfAMember(string main) =>
        Assert.Contains("print(\"logged\")", Lua(Build(main, ("Log", Definition("table.insert(target.body, 1, ir.exprStmt(ir.call(\"print\", { ir.stringLiteral(\"logged\") })))\n    return target")))));

    [Theory]
    [InlineData("do\n    TARGET\nend\n")]
    [InlineData("while true do\n    TARGET\n    break\nend\n")]
    [InlineData("repeat\n    TARGET\nuntil true\n")]
    [InlineData("for index = 1, 2 do\n    TARGET\nend\n")]
    [InlineData("for _, value in ipairs({ 1 }) do\n    TARGET\nend\n")]
    [InlineData("if #arg > 1 then\n    print(1)\nelseif #arg > 2 then\n    TARGET\nend\n")]
    [InlineData("if #arg > 1 then\n    print(1)\nelse\n    TARGET\nend\n")]
    [InlineData("try\n    TARGET\ncatch (problem)\n    print(problem)\nend\n")]
    [InlineData("try\n    print(1)\ncatch (problem)\n    TARGET\nend\n")]
    [InlineData("try\n    print(1)\nfinally\n    TARGET\nend\n")]
    [InlineData("function outer(): nil\n    defer do\n        TARGET\n    end\nend\n")]
    [InlineData("local work = function(): nil\n    TARGET\nend\nwork()\n")]
    [InlineData("print(pcall(function()\n    TARGET\nend))\n")]
    [InlineData("return function()\n    TARGET\nend\n")]
    [InlineData("export function outer(): nil\n    TARGET\nend\n")]
    [InlineData("class Box\n    constructor()\n        TARGET\n    end\nend\nprint(new Box())\n")]
    [InlineData("class Box\n    get size(): number\n        TARGET\n        return 1\n    end\nend\nprint(new Box().size)\n")]
    [InlineData("class Box\n    function open(): nil\n        local callback = function(): nil\n            TARGET\n        end\n        callback()\n    end\nend\nnew Box():open()\n")]
    [InlineData("extend number\n    function show(): nil\n        TARGET\n    end\nend\n(1):show()\n")]
    [InlineData("interface Shape\n    method show(): nil\n        TARGET\n    end\nend\nclass Box implements Shape\nend\nnew Box():show()\n")]
    public void ATargetIsFoundWhereverItIsNested(string main)
    {
        const string target = "@Mark local function inner(): nil print(1) end inner()";
        Assert.Contains("local marked = true", Lua(Build(main.Replace("TARGET", target), ("Mark", Definition("return { ir.localDecl(\"marked\", ir.boolLiteral(true)), target }")))));
    }

    [Theory]
    [InlineData("@Remove\nfunction work(): nil\nend\nprint(1)\n")]
    [InlineData("@Remove\nlocal work = 1\nprint(1)\n")]
    [InlineData("@Remove\nexport class work\nend\nprint(1)\n")]
    [InlineData("class Box\n    @Remove\n    work: number = 1\nend\nprint(new Box())\n")]
    [InlineData("class Box\n    @Remove\n    function work(): nil\n    end\nend\nprint(new Box())\n")]
    [InlineData("class Box\n    @Remove\n    get work(): number\n        return 1\n    end\nend\nprint(new Box())\n")]
    [InlineData("enum Color\n    Red\n    @Remove\n    work\nend\nprint(Color.Red)\n")]
    [InlineData("function show(@Remove work: number): nil\nend\nshow()\n")]
    public void AnEmptyTableRemovesTheTarget(string main) => Assert.DoesNotContain("work", Lua(Build(main, ("Remove", Definition("return {}")))));

    [Fact]
    public void AMemberIsReplacedBySeveral()
    {
        const string twice = "local copy = {}\n    for key, value in pairs(target) do copy[key] = value end\n    copy.name = { name = target.name.name .. \"Copy\" }\n    return { target, copy }";
        var lua = Lua(Build("class Box\n    @Twice\n    size: number = 1\n    @Twice\n    function open(): string\n        return \"open\"\n    end\nend\nlocal box = new Box()\nprint(box.sizeCopy, box:openCopy())\n", ("Twice", Definition(twice))));

        Assert.Contains("sizeCopy = 1", lua);
        Assert.Contains("openCopy()", lua);
    }

    [Fact]
    public void AnExportedDeclarationStaysExported()
    {
        var lua = Lua(Build("@Mark\nexport function work(): number\n    return 1\nend\n", ("Mark", Definition("return { ir.localDecl(\"marked\", ir.boolLiteral(true)), target }"))));

        Assert.Contains("local marked = true", lua);
        Assert.Contains("work = work", lua);
    }

    [Theory]
    [InlineData("print(target.__kind)", "returned nothing")]
    [InlineData("return 5", "returned a number instead of a node")]
    [InlineData("return \"target\"", "returned a string instead of a node")]
    [InlineData("return { name = \"x\" }", "neither a node nor a list of nodes")]
    [InlineData("return { target, 5 }", "has to be a statement, but is a number")]
    [InlineData("return { { name = \"x\" } }", "without a `__kind`")]
    [InlineData("return { __kind = \"Nope\" }", "there is no node of the kind `Nope`")]
    [InlineData("return ir.stringLiteral(\"x\")", "has to be a statement, but is a StringLiteralExpr")]
    [InlineData("return { target, { __kind = \"ExprStmt\" } }", "`expression` of a ExprStmt is missing")]
    [InlineData("return { target, { __kind = \"ExprStmt\", expression = \"print\" } }", "`expression` of a ExprStmt has to be an expression, but is a string")]
    [InlineData("return { target, { __kind = \"WhileStmt\", condition = ir.boolLiteral(true), body = ir.returnStmt({}) } }", "`body` of a WhileStmt has to be a list, but is a table")]
    [InlineData("return { target, { __kind = \"LocalDecl\", variables = { { name = \"not a name\" } } } }", "cannot be `not a name`, which is no name")]
    [InlineData("return { target, ir.exprStmt({ __kind = \"UnaryExpr\", op = \"Twice\", operand = ir.nilLiteral() }) }", "`op` of a UnaryExpr has to be one of Negate, LogicalNot, Length, BitwiseNot")]
    [InlineData("table.insert(target.body, 1, ir.returnStmt({}))\n    return target", "has code after a `return`")]
    public void AnAnswerThatIsNoProgramIsExplained(string apply, string problem)
    {
        var error = Assert.Single(Build("@Odd\nfunction work(): nil\n    print(1)\nend\n", ("Odd", Definition(apply))).Errors);

        Assert.Equal(DiagnosticCode.ErrAnnotationMalformedResult, error.Code);
        Assert.Contains(problem, error.Message);
        Assert.Equal(1, error.Span.StartLn);
    }

    [Theory]
    [InlineData("class Box\n    @Odd\n    size: number = 1\nend\nprint(new Box())\n", "a ClassFieldNode")]
    [InlineData("enum Color\n    @Odd\n    Red\nend\nprint(Color.Red)\n", "a EnumMember")]
    [InlineData("function work(@Odd size: number): nil\nend\n", "a Parameter")]
    public void AMemberIsOnlyReplacedByItsKind(string main, string expected)
    {
        var error = Assert.Single(Build(main, ("Odd", Definition("return ir.localDecl(\"x\", ir.nilLiteral())"))).Errors);

        Assert.Equal(DiagnosticCode.ErrAnnotationMalformedResult, error.Code);
        Assert.Contains($"has to be {expected}, but is a LocalDecl", error.Message);
    }

    [Fact]
    public void ANextAnnotationNeedsATargetOfTheSameKind()
    {
        var annotations = new[] { ("Replace", Definition("return ir.localDecl(\"other\", ir.nilLiteral())")), ("Keep", Definition("return target")) };

        Assert.Empty(Build("@Keep\n@Replace\nfunction work(): nil\nend\nprint(other)\n", annotations).Errors);
        var error = Assert.Single(Build("@Replace\n@Keep\nfunction work(): nil\nend\nprint(other)\n", annotations).Errors);
        Assert.Contains("none of the functions the next annotation '@Keep' runs on", error.Message);
    }

    [Theory]
    [InlineData("declare function work(): nil\n@Keep\ndeclare function other(): nil\n", DiagnosticCode.ErrAnnotationTargetMismatch)]
    [InlineData("@Missing\ndeclare function work(): nil\n", DiagnosticCode.ErrUnknownAnnotation)]
    [InlineData("@Missing\nfunction work(): nil\nend\n", DiagnosticCode.ErrUnknownAnnotation)]
    [InlineData("class Box\n    @Missing\n    size: number = 1\nend\nprint(new Box())\n", DiagnosticCode.ErrUnknownAnnotation)]
    [InlineData("print(function(@Missing value) print(value) end)\n", DiagnosticCode.ErrUnknownAnnotation)]
    [InlineData("@OnClass\nfunction work(): nil\nend\n", DiagnosticCode.ErrAnnotationTargetMismatch)]
    public void AnAnnotationThatCannotRunIsReportedOnce(string main, DiagnosticCode code)
    {
        var build = Build(main, ("Keep", Definition("return target")), ("OnClass", Definition("return target", targets: "\"Class\"")));

        Assert.Equal(code, Assert.Single(build.Errors).Code);
    }

    private const string Show = "local function text(value: any): string\n        if type(value) ~= \"table\" then return math.type(value) == \"float\" and \"float \" .. tostring(value) or tostring(value) end\n        local parts: string[] = {}\n        for _, item in ipairs(value) do parts[#parts + 1] = text(item) end\n        if value.key ~= nil then parts[#parts + 1] = \"key=\" .. text(value.key) end\n        return \"{\" .. table.concat(parts, \",\") .. \"}\"\n    end\n    return { target, ir.localDecl(\"shown\", ir.stringLiteral(text(args.value))) }";

    [Theory]
    [InlineData("(\"text\")", "text")]
    [InlineData("(value = \"text\")", "text")]
    [InlineData("(12)", "12")]
    [InlineData("(-12)", "-12")]
    [InlineData("(0x10)", "16")]
    [InlineData("(1.5)", "float 1.5")]
    [InlineData("(1e3)", "float 1000.0")]
    [InlineData("(true)", "true")]
    [InlineData("(nil)", "fallback")]
    [InlineData("", "fallback")]
    [InlineData("()", "fallback")]
    [InlineData("({})", "{}")]
    [InlineData("({ 1, \"two\", { false } })", "{1,two,{false}}")]
    [InlineData("({ key = \"named\" })", "{key=named}")]
    [InlineData("({ [\"key\"] = 5 })", "{key=5}")]
    public void EveryLiteralIsAnArgument(string arguments, string expected) =>
        Assert.Contains($"local shown = \"{expected}\"", Lua(Build($"@Show{arguments}\nfunction work(): nil\nend\nprint(shown)\n", ("Show", Definition(Show, "value = { type = \"any\", default = \"fallback\" }")))));

    [Theory]
    [InlineData("(1, 2, 3)", DiagnosticCode.ErrAnnotationArgUnknown)]
    [InlineData("(1, size = 2, other = 3)", DiagnosticCode.ErrAnnotationArgUnknown)]
    [InlineData("()", DiagnosticCode.ErrAnnotationArgMissing)]
    [InlineData("(nil)", DiagnosticCode.ErrAnnotationArgMissing)]
    [InlineData("(\"one\")", DiagnosticCode.ErrAnnotationArgTypeMismatch)]
    [InlineData("(1, size = true)", DiagnosticCode.ErrAnnotationArgTypeMismatch)]
    [InlineData("(1, value = 2)", DiagnosticCode.ErrAnnotationArgRepeated)]
    [InlineData("(some)", DiagnosticCode.ErrAnnotationArgNotLiteral)]
    [InlineData("(1 + 1)", DiagnosticCode.ErrAnnotationArgNotLiteral)]
    [InlineData("({ some })", DiagnosticCode.ErrAnnotationArgNotLiteral)]
    [InlineData("({ 1, key = 2 })", DiagnosticCode.ErrAnnotationArgNotLiteral)]
    public void AWrongArgumentIsReportedOnce(string arguments, DiagnosticCode code)
    {
        var annotation = Definition("return target", "value = { type = \"number\" }, size = { type = \"number\", required = false }");
        Assert.Equal(code, Assert.Single(Build($"@Sized{arguments}\nfunction work(): nil\nend\n", ("Sized", annotation)).Errors).Code);
    }

    [Theory]
    [InlineData("@side\nfunction work(): nil\nend\n", DiagnosticCode.ErrAnnotationArgMissing)]
    [InlineData("@side(nope)\nfunction work(): nil\nend\n", DiagnosticCode.ErrUnknownSideName)]
    [InlineData("@side(5)\nfunction work(): nil\nend\n", DiagnosticCode.ErrAnnotationArgTypeMismatch)]
    [InlineData("@overrideCtor\ndeclare class Box\nend\n", DiagnosticCode.ErrAnnotationArgMissing)]
    [InlineData("@overrideCtor(5)\ndeclare class Box\nend\n", DiagnosticCode.ErrAnnotationArgTypeMismatch)]
    [InlineData("@overrideIs(\"a\", \"b\")\ndeclare class Box\nend\n", DiagnosticCode.ErrAnnotationArgUnknown)]
    [InlineData("@overrideCtor(\"$class($args)\")\nfunction work(): nil\nend\n", DiagnosticCode.ErrAnnotationTargetMismatch)]
    [InlineData("class Box\n    @reflectable\n    size: number = 1\nend\nprint(new Box())\n", DiagnosticCode.ErrAnnotationTargetMismatch)]
    [InlineData("@reflectable(1)\nclass Box\nend\nprint(new Box())\n", DiagnosticCode.ErrAnnotationArgUnknown)]
    public void ABuiltinAnnotationIsCheckedLikeAnyOther(string main, DiagnosticCode code) => Assert.Equal(code, Assert.Single(Build(main, ("Keep", Definition("return target"))).Errors).Code);
}
