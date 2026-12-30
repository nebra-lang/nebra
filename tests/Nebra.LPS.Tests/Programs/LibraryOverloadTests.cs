using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// The overloads of a library are found by the names of their Lua functions, which a project using
/// it has to know for the ones that are not named after their parameter types.
/// </summary>
public sealed class LibraryOverloadTests
{
    [Theory]
    [InlineData("overloads", "5.1", false)]
    [InlineData("overloads", "5.1", true)]
    [InlineData("overloads", "5.4", false)]
    [InlineData("overloads", "5.4", true)]
    [InlineData("inherited", "5.1", false)]
    [InlineData("inherited", "5.1", true)]
    [InlineData("inherited", "5.4", false)]
    [InlineData("inherited", "5.4", true)]
    public void EveryOverloadIsReachedWithTheSourcesAndWithTheDeclarations(string name, string target, bool mangled)
    {
        using var project = new LibraryProject(target, mangled);
        Assert.Empty(project.Reported(project.Library));

        var program = LibraryProject.Fixture($"{name}.neb");
        Assert.Empty(project.Reported(project.Use(program, true)));
        Assert.Empty(project.Reported(project.Use(program, false)));

        if (project.Run(true) is not { } output) return;

        Assert.Equal(LibraryProject.Fixture($"{name}.txt"), output);
        Assert.Equal(output, project.Run(false));
    }

    /// <summary>
    /// The library is compiled without the classes of the project, and the project may import only
    /// one of two classes the library gives the same name.
    /// </summary>
    [Theory]
    [InlineData("first", true)]
    [InlineData("first", false)]
    [InlineData("store", true)]
    [InlineData("store", false)]
    public void AClassOfTheLibraryIsToldFromOneOfTheSameName(string name, bool fromSource)
    {
        using var project = new LibraryProject("5.4", false);
        var (import, type) = name == "first" ? ("import { Item as Theirs } from \"toolbox/same/first\"", "Item") : ("import { Store as Theirs } from \"toolbox/overloads\"", "Store");
        var program = $$"""
            {{import}}
            class {{type}} end
            class Derived extends Theirs end
            function whose(value: {{type}}): string return "own" end
            function whose(value: Theirs): string return "library" end
            local values: any[] = { new {{type}}(), new Theirs(), new Derived() }
            for _, value in ipairs(values) do print(whose(value), value instanceof {{type}}, value instanceof Theirs) end

            """;

        Assert.Empty(project.Reported(project.Use(program, fromSource)));
        if (project.Run(fromSource) is not { } output) return;

        Assert.Equal("own\ttrue\tfalse\nlibrary\tfalse\ttrue\nlibrary\tfalse\ttrue\n", output.Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData("overloads")]
    [InlineData("inherited")]
    public void OnlyNamesTheTypesDoNotGiveAreWrittenDown(string name)
    {
        using var project = new LibraryProject("5.4", false);
        var declarations = project.Declarations[project.Declarations.IndexOf($"declare module \"toolbox/{name}\"", StringComparison.Ordinal)..];
        Assert.Equal(LibraryProject.Fixture($"{name}.d.txt"), declarations[..(declarations.IndexOf("\nend\n", StringComparison.Ordinal) + 5)]);
    }

    [Fact]
    public void AMemberCannotTakeTheNameOfAnInheritedOverload()
    {
        using var project = new LibraryProject("5.4", false);
        const string program = "import { Box } from \"toolbox/overloads\"\nclass Crate extends Box<number>\n    hold__T: number = 1\nend\nprint(new Crate())\n";

        var error = Assert.Single(project.Use(program, false).Diagnostics.Diagnostics);

        Assert.Equal((DiagnosticCode.ErrMemberNamedLikeOverload, 3), (error.Code, error.Span.StartLn));
        Assert.Equal("'hold__T' is the name of the Lua function holding an overload of 'Box'", error.Message);
    }
}
