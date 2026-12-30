using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.LPS.Tests.Compiler;

public sealed class SharedLibraryTests
{
    private static NebraCompiler Check(params (string Name, string Source)[] files)
    {
        var root = Directory.CreateTempSubdirectory("nebra-library").FullName;
        var compiler = new NebraCompiler { Config = new Config { ProjectRoot = root, Source = "src" } };
        foreach (var (name, source) in files)
        {
            compiler.AddSource(Path.Combine(root, "src", name), source);
        }

        compiler.Check();
        return compiler;
    }

    [Fact]
    public void EveryPackageSeesTheLibrariesWhichAreLoadedOnce()
    {
        var compiler = Check(("a.neb", "print(string.upper(\"a\"))\n"), ("b.neb", "print(math.floor(1.5))\n"));

        Assert.False(compiler.Diagnostics.HasErrors, string.Join("\n", compiler.Diagnostics.Diagnostics));
        Assert.All(compiler.Packages.Values, package => Assert.DoesNotContain(package.Files, file => file.IsDeclarationFile));
        Assert.Contains(compiler.Library.Files, file => file.Filename == "<stdlib>/std.d.neb");
    }

    [Fact]
    public void ATopLevelTypeCannotTakeTheNameOfALibraryName()
    {
        var compiler = Check(("main.neb", "enum string\n    Red\nend\n"));

        var error = Assert.Single(compiler.Diagnostics.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCode.ErrRedeclaration);
        Assert.EndsWith("main.neb", error.Span.File);
        Assert.Contains("std.d.neb", error.Help);
    }

    [Fact]
    public void ADeclaredVariableReplacesTheOneOfTheLibrary()
    {
        var build = ProjectBuild.Run(_ => { },
            ("src/platform.d.neb", "declare interface PlatformText\n    function encode(value: number): string\nend\ndeclare utf8: PlatformText\n"),
            ("src/main.neb", "print(utf8.encode(5))\nprint(utf8.char(5))\n"));

        var error = Assert.Single(build.Errors);
        Assert.Equal((2, DiagnosticCode.ErrNoSuchMember), (error.Span.StartLn, error.Code));
    }

    [Fact]
    public void ATopLevelLocalHidesALibraryName()
    {
        var compiler = Check(("main.neb", "print(string.upper(\"a\"))\nlocal string = 5\nprint(string + 1)\n"));

        Assert.Empty(compiler.Diagnostics.Diagnostics);
    }

    [Theory]
    [InlineData("")]
    [InlineData("local ")]
    public void AFunctionReplacesALibraryFunctionOfTheSameName(string modifier)
    {
        var compiler = Check(("main.neb", $"{modifier}function print(value: number, label: string): nil\nend\n\nprint(1, \"one\")\nprint(\"plain\")\n"));

        var error = Assert.Single(compiler.Diagnostics.Diagnostics);
        Assert.Equal((DiagnosticCode.ErrFuncParamMismatch, 5), (error.Code, error.Span.StartLn));
    }
}
