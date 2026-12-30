using System.Text;
using Nebra.Runtime.Bindings;

namespace Nebra.Runtime.Library;

[NebraExport("fs")]
public sealed class FS
{
    /// <summary>
    /// Returns the content of a file as it is, so one that holds no text comes back unchanged. A
    /// file that starts with a byte order mark is text, which is returned as UTF-8 without the mark.
    /// </summary>
    [NebraExport("readFile")]
    public static byte[] ReadFile(string path)
    {
        FilePath.RequireFile(path);
        var bytes = File.ReadAllBytes(path);
        if (!HasByteOrderMark(bytes)) return bytes;

        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Encoding.UTF8.GetBytes(reader.ReadToEnd());
    }

    private static bool HasByteOrderMark(byte[] bytes)
    {
        return bytes is [0xEF, 0xBB, 0xBF, ..] or [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];
    }

    [NebraExport("writeFile")]
    public static void WriteFile(string path, byte[] content)
    {
        FilePath.PrepareFile(path);
        File.WriteAllBytes(path, content);
    }

    [NebraExport("appendFile")]
    public static void AppendFile(string path, byte[] content)
    {
        FilePath.PrepareFile(path);
        File.AppendAllBytes(path, content);
    }

    [NebraExport("exists")]
    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    [NebraExport("isFile")]
    public static bool IsFile(string path) => File.Exists(path);

    [NebraExport("isDir")]
    public static bool IsDir(string path) => Directory.Exists(path);

    [NebraExport("mkdir")]
    public static void Mkdir(string path) => FilePath.CreateDirectory(path);

    [NebraExport("remove")]
    public static void Remove(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        else if (File.Exists(path) || IsLink(path)) File.Delete(path);
    }

    [NebraExport("copy")]
    public static void Copy(string source, string destination)
    {
        FilePath.Require(destination);
        if (Directory.Exists(source))
        {
            DirectoryTree.Of(source).CopyTo(destination);
            return;
        }

        if (IsSameFile(source, destination)) throw new IOException($"'{source}' and '{destination}' are the same file");
        FilePath.RequireFile(source);
        if (!File.Exists(source)) throw new FileNotFoundException($"'{source}' does not exist");
        FilePath.PrepareFile(destination);
        File.Copy(source, destination, overwrite: true);
    }

    /// <summary>
    /// Renames a file or directory. A link is renamed itself, so it may go into the directory it
    /// leads to, but not take the place of the file it leads to: nothing would be left of that.
    /// </summary>
    [NebraExport("move")]
    public static void Move(string source, string destination)
    {
        FilePath.Require(source);
        FilePath.Require(destination);
        var isDirectory = Directory.Exists(source);
        if (!isDirectory) FilePath.RequireFile(source);
        var isLink = IsLink(source);
        if (!Exists(source) && !isLink) throw new FileNotFoundException($"'{source}' does not exist");
        FilePath.RequireParent(destination);
        if (!isDirectory)
        {
            FilePath.RequireFile(destination);
            if (isLink && IsSameFile(source, destination) && new FileInfo(destination).LinkTarget == null)
                throw new IOException($"'{source}' is a link to '{destination}' and cannot replace it");
            File.Move(source, destination, overwrite: true);
            return;
        }

        if (!isLink && DirectoryTree.IsInside(DirectoryTree.RealPath(destination), DirectoryTree.RealPath(source)))
            throw new IOException($"the directory '{source}' cannot be moved into itself, to '{destination}'");
        Directory.Move(source, destination);
    }

    private static bool IsLink(string path) => path.Length > 0 && new FileInfo(FilePath.WithoutEnd(path)).LinkTarget != null;

    private static bool IsSameFile(string source, string destination)
    {
        return File.Exists(source) && File.Exists(destination) && DirectoryTree.RealPath(source) == DirectoryTree.RealPath(destination);
    }

    [NebraExport("listFiles")]
    public static List<object?> ListFiles(string path, string pattern = "*")
    {
        if (!Directory.Exists(path)) return [];
        return Directory.EnumerateFiles(path, pattern).Select(p => (object?)p).ToList();
    }

    [NebraExport("listDirs")]
    public static List<object?> ListDirs(string path)
    {
        if (!Directory.Exists(path)) return [];
        return Directory.EnumerateDirectories(path).Select(p => (object?)p).ToList();
    }

    [NebraExport("cwd")]
    public static string Cwd() => Environment.CurrentDirectory;

    [NebraExport("join")]
    public static string Join(string a, string b) => Path.Combine(a, b);

    [NebraExport("basename")]
    public static string Basename(string path) => Path.GetFileName(FilePath.WithoutEnd(path));

    [NebraExport("dirname")]
    public static string Dirname(string path) => Path.GetDirectoryName(FilePath.WithoutEnd(path)) ?? "";

    [NebraExport("extname")]
    public static string Extname(string path) => Path.GetExtension(FilePath.WithoutEnd(path));
}
