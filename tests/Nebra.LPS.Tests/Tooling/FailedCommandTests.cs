namespace Nebra.LPS.Tests.Tooling;

/// <summary>A command that writes several files and fails leaves none of them, so that it can be run again.</summary>
public sealed class FailedCommandTests
{
    private static string[] Listing(CommandLineProject project) =>
        Directory.GetFileSystemEntries(project.Root, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(project.Root, path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();

    [Theory]
    [InlineData("src")]
    [InlineData("out")]
    public void InitWritesNothingWhenAFileIsInTheWay(string file)
    {
        using var project = new CommandLineProject((file, "text"));

        var failed = project.Run("init");

        Assert.Equal((1, $"error: '{project.PathOf(file)}' is a file, not a directory\n"), (failed.ExitCode, failed.Errors.Replace("\r\n", "\n")));
        Assert.Equal([file], Listing(project));

        File.Delete(project.PathOf(file));
        Assert.Equal(0, project.Run("init").ExitCode);
        Assert.Equal([".gitignore", "nebra.toml", "out", "src"], Listing(project));
    }

    [Fact]
    public void InitWritesNothingWhenTheGitignoreCannotBeWritten()
    {
        using var project = new CommandLineProject(("src/main.neb", "print(1)\n"));
        Directory.CreateDirectory(project.PathOf(".gitignore"));

        Assert.Equal(1, project.Run("init").ExitCode);

        Assert.Equal([".gitignore", "src", "src/main.neb"], Listing(project));
    }

    [Fact]
    public void CreateDeletesTheDirectoriesItMade()
    {
        using var project = new CommandLineProject(("template/setup.lua", "fs.writeFile('src/main.neb', 'print(1)')\nerror('no')\n"), ("games/readme.md", "games\n"));
        var before = Listing(project);

        Assert.Equal(1, project.Run("create", "./template", "new/deep/game").ExitCode);
        Assert.Equal(1, project.Run("create", "./template", "games/new/game").ExitCode);

        Assert.Equal(before, Listing(project));
    }

    [Fact]
    public void CreateKeepsAnEmptyDirectoryThatWasThere()
    {
        using var project = new CommandLineProject(("template/setup.lua", "fs.writeFile('main.neb', 'print(1)')\nerror('no')\n"));
        Directory.CreateDirectory(project.PathOf("new/game"));
        var before = Listing(project);

        Assert.Equal(1, project.Run("create", "./template", "new/game").ExitCode);

        Assert.Equal(before, Listing(project));
    }

    [Theory]
    [InlineData("name = ")]
    [InlineData("target = \"6.0\"\n")]
    [InlineData("output = 5\n")]
    [InlineData("extends = \"missing.toml\"\n")]
    public void MigrateNeedsAConfigurationItCanRead(string configuration)
    {
        using var project = new CommandLineProject(("lux.toml", configuration), ("src/main.lux", "print('a.lux')"));
        var before = Listing(project);

        foreach (var arguments in new string[][] { ["migrate"], ["migrate", "--dry-run"], ["migrate", "--no-backup"] })
        {
            var result = project.Run(arguments);

            Assert.Equal(1, result.ExitCode);
            Assert.DoesNotContain("Migration complete", result.Output);
            Assert.Contains("lux.toml", result.Errors);
            Assert.EndsWith("Nothing written.", result.Errors.TrimEnd());
        }

        Assert.Equal(before, Listing(project));
        Assert.Equal("print('a.lux')", project.Read("src/main.lux"));
    }

    [Theory]
    [InlineData]
    [InlineData("--no-backup")]
    public void MigrateUndoesWhatItChangedWhenItFails(params string[] arguments)
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;

        using var project = new CommandLineProject(("lux.toml", "name = \"app\"\n"), ("a/first.lux", "print('a.lux')"), ("b/second.lux", "print('b.lux')"));
        var before = Listing(project);
        File.SetUnixFileMode(project.PathOf("b"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var result = project.Run(["migrate", .. arguments]);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("Migration stopped: ", result.Errors);
            Assert.EndsWith("The project is as it was before.\n", result.Errors);
        }
        finally
        {
            File.SetUnixFileMode(project.PathOf("b"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.Equal(before, Listing(project));
        Assert.Equal("print('a.lux')", project.Read("a/first.lux"));
        Assert.Equal(0, project.Run("migrate").ExitCode);
        Assert.Equal("print('b.neb')", project.Read("b/second.neb"));
    }
}
