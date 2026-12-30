namespace Nebra.LPS.Tests.Harness;

/// <summary>The files of the VS Code extension in this repository.</summary>
internal static class ExtensionFiles
{
    private static readonly string Repository = RepositoryRoot();
    private static readonly string Root = Path.Combine(Repository, "vscode-nebra");

    public static string Read(string path) => File.ReadAllText(Path.Combine(Root, path));

    public static IEnumerable<string> Sources() => Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.ts").Select(File.ReadAllText);

    /// <summary>The Nebra files the repository itself is written in: the tests of the language and the standard library.</summary>
    public static IEnumerable<string> NebraSources()
    {
        string[] directories = [Path.Combine(Repository, "test", "src"), Path.Combine(Repository, "compiler", "stdlib")];
        return directories.SelectMany(directory => Directory.EnumerateFiles(directory, "*.neb", SearchOption.AllDirectories));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Nebra.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("The tests do not run from within the repository.");
    }
}
