namespace Nebra.LPS.Tests.Harness;

/// <summary>The files of the VS Code extension in this repository.</summary>
internal static class ExtensionFiles
{
    private static readonly string Root = Path.Combine(RepositoryRoot(), "vscode-nebra");

    public static string Read(string path) => File.ReadAllText(Path.Combine(Root, path));

    public static IEnumerable<string> Sources() => Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.ts").Select(File.ReadAllText);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Nebra.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("The tests do not run from within the repository.");
    }
}
