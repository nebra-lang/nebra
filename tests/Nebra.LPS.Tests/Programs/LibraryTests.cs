namespace Nebra.LPS.Tests.Programs;

/// <summary>
/// A library is used the same way whether a project sees its sources or only the declarations
/// generated for it: the library in <c>test/library</c> has every kind of export, and the programs
/// beside it use all of them rightly and wrongly.
/// </summary>
public sealed class LibraryTests
{
    public static TheoryData<string, bool> Builds => new() { { "5.1", false }, { "5.1", true }, { "5.4", false }, { "5.4", true } };

    [Theory]
    [MemberData(nameof(Builds))]
    public void AProgramDoesTheSameWithTheSourcesAndWithTheDeclarations(string target, bool mangled)
    {
        using var project = new LibraryProject(target, mangled);
        Assert.Empty(project.Reported(project.Library));

        var program = LibraryProject.Fixture("consumer.neb");
        Assert.Empty(project.Reported(project.Use(program, true)));
        Assert.Empty(project.Reported(project.Use(program, false)));

        if (project.Run(true) is not { } output) return;

        Assert.Equal(LibraryProject.Fixture("consumer.txt"), output);
        Assert.Equal(output, project.Run(false));
    }

    [Fact]
    public void MistakesAreReportedTheSameWithTheSourcesAndWithTheDeclarations()
    {
        using var project = new LibraryProject("5.4", false);
        var program = LibraryProject.Fixture("mistakes.neb");

        var reported = project.Reported(project.Use(program, true));

        Assert.True(reported.Count > 80, string.Join("\n", reported));
        Assert.Equal(reported, project.Reported(project.Use(program, false)));
    }

    [Fact]
    public void TheDeclarationsAreTheSameForEveryBuild()
    {
        using var project = new LibraryProject("5.4", false);
        using var other = new LibraryProject("5.4", false);

        Assert.Equal(project.Declarations, LibraryProject.DeclarationsOf(project.Rebuild()));
        Assert.Equal(project.Declarations, other.Declarations);
    }
}
