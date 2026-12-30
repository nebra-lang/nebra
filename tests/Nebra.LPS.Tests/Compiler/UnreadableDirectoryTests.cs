using Nebra.LPS.Tests.Tooling;

namespace Nebra.LPS.Tests.Compiler;

/// <summary>A directory that cannot be read is not an empty one: a command says so and leaves alone what earlier builds made.</summary>
public sealed class UnreadableDirectoryTests : IDisposable
{
    private const UnixFileMode Closed = UnixFileMode.None;
    private const UnixFileMode ListedOnly = UnixFileMode.UserRead;
    private const UnixFileMode Open = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly CommandLineProject _project = new(
        ("nebra.toml", "name = \"app\"\n\n[assets]\n\"files\" = \"files\"\n\"note.txt\" = \"note.txt\"\n"),
        ("src/main.neb", "print(\"main\")\n"),
        ("src/part/inner/module.neb", "export function run() end\n"),
        ("files/inner/data.txt", "data"),
        ("note.txt", "note"),
        ("tests/more/other_test.neb", "import { test } from \"nebra:test\"\ntest(\"fails\", function() error(\"no\") end)\n"),
        ("tests/first_test.neb", "import { test } from \"nebra:test\"\ntest(\"works\", function() end)\n"));

    public void Dispose()
    {
        foreach (var directory in Directory.GetFileSystemEntries(_project.Root, "*", SearchOption.TopDirectoryOnly)) MakeReadable(directory);
        _project.Dispose();
    }

    private static bool PermissionsHold => !OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess;

    private static void MakeReadable(string path)
    {
        if (OperatingSystem.IsWindows() || new FileInfo(path).LinkTarget != null) return;

        File.SetUnixFileMode(path, Open);
        if (!Directory.Exists(path)) return;
        foreach (var entry in Directory.GetFileSystemEntries(path)) MakeReadable(entry);
    }

    private void SetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_project.PathOf(path), mode);
    }

    private static string[] FilesIn(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    [Theory]
    [InlineData("build", "src/part", Closed)]
    [InlineData("build", "src/part", ListedOnly)]
    [InlineData("build", "src/part/inner", Closed)]
    [InlineData("build", "files", Closed)]
    [InlineData("build", "files/inner", Closed)]
    [InlineData("build", "files/inner", ListedOnly)]
    [InlineData("build", "files/inner/data.txt", Closed)]
    [InlineData("build", "note.txt", Closed)]
    [InlineData("run", "src/part", Closed)]
    [InlineData("docs", "src/part", Closed)]
    [InlineData("compile", "src/part", Closed)]
    [InlineData("test", "src/part", Closed)]
    [InlineData("test", "tests/more", Closed)]
    [InlineData("migrate --dry-run", "src/part", Closed)]
    public void IsAnError(string command, string path, UnixFileMode mode)
    {
        if (!PermissionsHold) return;

        Assert.Equal(0, _project.Run("build").ExitCode);
        Assert.Equal(0, _project.Run("docs").ExitCode);
        var before = FilesIn(_project.PathOf("out")).Concat(FilesIn(_project.PathOf("docs"))).ToArray();
        SetMode(path, mode);

        var result = _project.Run(command.Split(' '));

        Assert.True(result.ExitCode == 1, result.Output + result.Errors);
        Assert.Contains(_project.PathOf(path), result.Errors);
        Assert.Equal(before, FilesIn(_project.PathOf("out")).Concat(FilesIn(_project.PathOf("docs"))));
    }

    [Fact]
    public void AnAssetThatIsALinkToNothingIsAnError()
    {
        if (!PermissionsHold) return;

        Assert.Equal(0, _project.Run("build").ExitCode);
        File.CreateSymbolicLink(_project.PathOf("files/broken"), "nowhere");

        var result = _project.Run("build");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("asset 'files' cannot be read: 'broken' is a link to a file that does not exist", result.Errors);
        Assert.True(_project.Exists("out/files/inner/data.txt"));
    }

    [Fact]
    public void LinksOfAssetsThatLeadBackAreLeftOut()
    {
        if (!PermissionsHold) return;

        Directory.CreateSymbolicLink(_project.PathOf("files/inner/up"), "..");
        Directory.CreateDirectory(_project.PathOf("other"));
        Directory.CreateSymbolicLink(_project.PathOf("other/files"), "../files");
        Directory.CreateSymbolicLink(_project.PathOf("files/other"), "../other");

        Assert.Equal(0, _project.Run("build").ExitCode);

        Assert.False(Directory.Exists(_project.PathOf("out/files/inner/up")));
        Assert.False(Directory.Exists(_project.PathOf("out/files/other/files")));
        Assert.True(Directory.Exists(_project.PathOf("out/files/other")));
    }
}
