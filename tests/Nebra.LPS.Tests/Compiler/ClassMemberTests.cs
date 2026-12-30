using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class ClassMemberTests
{
    private static List<Diagnostic> Check(string source, bool strictNil = false)
    {
        var root = Directory.CreateTempSubdirectory("nebra-members").FullName;
        var config = new Config { ProjectRoot = root, Source = "src" };
        config.Rules.StrictNil = strictNil;
        var compiler = new NebraCompiler { Config = config };
        compiler.AddSource(Path.Combine(root, "src", "main.neb"), source);
        compiler.Check();
        return compiler.Diagnostics.Diagnostics.Where(diagnostic => diagnostic.Level == DiagnosticLevel.Error).ToList();
    }

    private const string Counter = """
        class Counter
            local count: number = 0

            local function bump(by: number): number
                self.count = self.count + by
                return self.count
            end

            function add(by: number): number
                return self:bump(by)
            end
        end

        """;

    [Fact]
    public void LocalMembersArePrivateMembersOfTheInstance()
    {
        Assert.Empty(Check(Counter + "local counter = new Counter()\nprint(counter:add(2))\n"));
        Assert.Contains(Check(Counter.Replace("self.count = self.count + by", "self.count = \"many\"")), error => error.Code == DiagnosticCode.ErrTypeMismatch);
    }

    [Theory]
    [InlineData("local counter = new Counter()\nprint(counter:bump(1))\n")]
    [InlineData("local counter = new Counter()\nprint(counter.count)\n")]
    [InlineData("class Sub extends Counter\n    function peek(): number\n        return self.count\n    end\nend\n\nprint(Sub)\n")]
    public void PrivateMembersAreUnreachableOutsideTheirClass(string use)
    {
        Assert.Equal(DiagnosticCode.ErrPrivateAccess, Assert.Single(Check(Counter + use)).Code);
    }

    [Fact]
    public void AFieldTheClassDoesNotDeclareIsReported()
    {
        var errors = Check("class Date\n    constructor(value: number? = nil)\n        self.epoch = value\n    end\nend\n\nlocal date = new Date()\nprint(date.year)\n");

        var missing = errors.Where(error => error.Code == DiagnosticCode.ErrNoSuchField).Select(error => error.Message).ToList();
        Assert.Equal(2, missing.Count);
        Assert.Contains(missing, message => message.Contains("'epoch'"));
        Assert.Contains(missing, message => message.Contains("'year'"));
    }

    [Fact]
    public void ADeclaredFieldIsCheckedOnAssignment()
    {
        var errors = Check("class Date\n    epoch: number = 0\n\n    constructor(value: number? = nil)\n        self.epoch = value\n    end\nend\n\nprint(new Date())\n", strictNil: true);

        Assert.Equal(DiagnosticCode.ErrTypeMismatch, Assert.Single(errors).Code);
    }

    [Fact]
    public void SelfInAStaticFunctionSaysWhy()
    {
        var error = Assert.Single(Check("class Box\n    static function make(): nil\n        print(self)\n    end\nend\n\nprint(Box)\n"));

        Assert.Equal(DiagnosticCode.ErrSelfOutsideInstance, error.Code);
        Assert.Contains("a static function", error.Message);
    }

    private const string Registry = """
        class Registry
            local static prefix: string = "id-"
            static count: number = 0

            static function next(): string
                count = count + 1
                return prefix .. tostring(count)
            end

            function label(): string
                return next()
            end
        end

        """;

    [Fact]
    public void StaticMembersAreReachableByNameInsideTheirClass()
    {
        Assert.Empty(Check(Registry + "local registry = new Registry()\nprint(Registry.next() .. registry:label())\n"));
        Assert.Contains(Check(Registry.Replace("count = count + 1", "count = \"many\"")), error => error.Code == DiagnosticCode.ErrTypeMismatch);
        Assert.Equal(DiagnosticCode.ErrPrivateAccess, Assert.Single(Check(Registry + "print(Registry.prefix)\n")).Code);
    }

    [Fact]
    public void AnAnnotatedTopLevelLocalKeepsItsTypeInsideAClass()
    {
        var errors = Check("local fallback: string = \"none\"\n\nclass Box\n    function size(): number\n        return fallback\n    end\nend\n\nprint(Box)\n");

        Assert.Equal(DiagnosticCode.ErrTypeMismatch, Assert.Single(errors).Code);
    }

    [Theory]
    [InlineData("method kick(): nil", "a method of a class is declared with `function`; the word `method` belongs to interfaces")]
    [InlineData("method kick(reason: string): nil", "a method of a class is declared with `function`; the word `method` belongs to interfaces")]
    [InlineData("gett name(): nil", null)]
    public void AnUnknownWordBeforeAMemberIsReportedOnce(string head, string? help)
    {
        var error = Assert.Single(Check($"class Player\n    {head}\n    end\nend\nprint(Player)\n"));

        Assert.Equal(DiagnosticCode.ErrInvalidAccessor, error.Code);
        Assert.Equal(help, error.Help);
    }

    [Theory]
    [InlineData("class A\n    x: number = 1\nend\nclass B extends A\n    function x(): nil\n    end\nend\n", 5,
        "'x' is a field of 'A', so 'B' cannot declare a method of that name")]
    [InlineData("class A\n    x: number = 1\nend\nclass B extends A\n    x: string = \"\"\nend\n", 5,
        "Field 'x' on class 'B' is 'string', but class 'A' declares 'number'")]
    [InlineData("interface A\n    function f(): nil\nend\nclass B implements A\n    function f(): nil\n    end\nend\n", 5,
        "'f' is declared with 'function' in the interface 'A', so 'B' has to implement it as a static function")]
    [InlineData("class A\n    x: number = 1\nend\nprint(A.x)\n", 4,
        "'x' is a field of the instances of 'A', the class itself does not have it")]
    [InlineData("class A\n    static function f(): nil\n    end\nend\nA:f()\n", 5,
        "'f' of 'A' is declared with 'static' and receives no 'self', so it is called with '.'")]
    [InlineData("class A\n    static function f(): nil\n    end\nend\nclass B extends A\n    static function g(): nil\n        super:f()\n    end\nend\n", 7,
        "'super:f()' can only be used in a method of a class that extends another")]
    public void AMistakeWithAMemberIsExplained(string source, int line, string message)
    {
        var error = Assert.Single(Check(source));

        Assert.Equal(line, error.Span.StartLn);
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData("a >= a", "'A' has no 'operator <=', which 'a >= b' calls as 'b <= a'")]
    [InlineData("a <= a", "'A' has no 'operator <='")]
    [InlineData("a + 1", "'A' has no 'operator +'")]
    [InlineData("a .. \"text\"", "'A' has no 'operator ..'")]
    public void AnOperatorTheClassLacksIsNamed(string expression, string help)
    {
        var error = Assert.Single(Check($"class A\n    operator <(other: A): boolean return true end\nend\nlocal a = new A()\nprint({expression})\n"));

        Assert.Equal(DiagnosticCode.ErrTypeMismatch, error.Code);
        Assert.Equal(help, error.Help);
    }

    [Theory]
    [InlineData("class A\nend\nprint(A.new())\n", DiagnosticCode.ErrNoSuchField, "create an instance with 'new A(...)'")]
    [InlineData("class A\nend\nprint(A:new())\n", DiagnosticCode.ErrNoSuchMethod, "create an instance with 'new A(...)'")]
    [InlineData("class A\n    x: number = 1\n    function f(): number return this.x end\nend\n", DiagnosticCode.ErrUndeclaredSymbol, "a method reaches its instance through 'self'")]
    [InlineData("class A\n    x: any = self\nend\n", DiagnosticCode.ErrSelfOutsideInstance, "give the field its value in the constructor")]
    [InlineData("class A\n    x: any = function() return self end\nend\n", DiagnosticCode.ErrSelfOutsideInstance, "give the field its value in the constructor")]
    public void AHabitOfOtherLanguagesIsExplained(string source, DiagnosticCode code, string help)
    {
        var error = Assert.Single(Check(source));

        Assert.Equal((code, help), (error.Code, error.Help));
    }
}
