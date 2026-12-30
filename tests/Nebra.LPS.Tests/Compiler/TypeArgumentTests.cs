using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>The messages about type arguments, bounds and the operators on types, and where they point.</summary>
public sealed class TypeArgumentTests
{
    private const string Named = "interface Named\n    name: string\nend\n\nclass Cage<T extends Named>\n    pet: T\n\n    constructor(pet: T)\n        self.pet = pet\n    end\nend\n\n";

    private static List<Diagnostic> Errors(string source) => ProjectBuild.Run(null, ("src/main.neb", source)).Errors;

    private static string TextAt(string source, Diagnostic error)
    {
        Assert.Equal(error.Span.StartLn, error.Span.EndLn);
        return source.Split('\n')[error.Span.StartLn - 1][(error.Span.StartCol - 1)..(error.Span.EndCol - 1)];
    }

    [Theory]
    [InlineData("local function show<T extends Named>(value: T): string\n    return value.name\nend\n\nprint(show(5))\n", "5", "number")]
    [InlineData("local cage: Cage<number>? = nil\nprint(cage)\n", "number", "number")]
    [InlineData("class Kennel extends Cage<number> end\nprint(Kennel)\n", "number", "number")]
    [InlineData("local cages: { [string]: Cage<boolean>[] } = {}\nprint(cages)\n", "boolean", "boolean")]
    public void AnArgumentOutsideOfItsBoundIsReportedWhereItIsWritten(string source, string text, string argument)
    {
        var error = Assert.Single(Errors(Named + source));

        Assert.Equal(DiagnosticCode.ErrTypeParamBoundViolation, error.Code);
        Assert.Equal($"Type argument '{argument}' does not satisfy the constraint 'Named' of type parameter 'T'", error.Message);
        Assert.Equal(text, TextAt(Named + source, error));
    }

    [Theory]
    [InlineData("local names: strin[] = {}\nprint(names)\n", "strin")]
    [InlineData("local names: strin?[] = {}\nprint(names)\n", "strin")]
    [InlineData("local name: Named[\"nme\"] = \"x\"\nprint(name)\n", "\"nme\"")]
    [InlineData("local name: number[\"a\"] = 1\nprint(name)\n", "number")]
    public void AMistakeInATypeWithSuffixesIsMarkedWhereItIs(string source, string text)
    {
        Assert.Equal(text, TextAt(Named + source, Assert.Single(Errors(Named + source))));
    }

    [Fact]
    public void AFieldNameCannotBeInterpolated()
    {
        var error = Assert.Single(Errors("interface Entry\n    `field{1}`: number\nend\n"));

        Assert.Equal(DiagnosticCode.ErrInterpolatedLiteralType, error.Code);
    }

    [Fact]
    public void ATypeMadeOfItselfOverAndOverStaysSmall()
    {
        var source = "class Pair<A, B>\n    a: A\n    b: B\n\n    constructor(a: A, b: B)\n        self.a = a\n        self.b = b\n    end\nend\n\nlocal pair0 = new Pair(1, 2)\n"
                     + string.Concat(Enumerable.Range(1, 40).Select(level => $"local pair{level} = new Pair(pair{level - 1}, pair{level - 1})\n"))
                     + "local mistake: string = pair40.a.b.a.b\nprint(mistake)\n";

        Assert.Equal(DiagnosticCode.ErrTypeMismatch, Assert.Single(Errors(source)).Code);
    }

    [Fact]
    public void APredicateOnAnUnknownParameterIsReportedOnce()
    {
        Assert.Single(Errors("local function test(value: any): other is string\n    return type(value) == \"string\"\nend\n\nprint(test)\n"));
    }
}
