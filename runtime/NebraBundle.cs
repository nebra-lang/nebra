using System.Text;

namespace Nebra.Runtime;

/// <summary>A Lua file of a standalone binary.</summary>
/// <param name="Path">Where <c>nebra run</c> would find it, relative to the project and with <c>/</c>.</param>
/// <param name="Source">Its bytes.</param>
/// <param name="SourceName">The Nebra file it was generated from, or an empty text.</param>
/// <param name="Lines">The line of the Nebra file every line of it was generated from.</param>
public sealed record BundledFile(string Path, byte[] Source, string SourceName, int[] Lines);

/// <summary>
/// The program inside a standalone binary. Its modules are found the way <c>nebra run</c> finds
/// them on disk: for the same names, in the same order.
/// </summary>
/// <param name="name">The name of the program, which its errors begin with.</param>
/// <param name="entry">The path of the file the program starts with.</param>
/// <param name="roots">The directories modules are searched in, in this order.</param>
/// <param name="files">Every Lua file of the program.</param>
/// <param name="package">The name of a package its own modules, those of the first root, are loaded below as well, or an empty text.</param>
/// <param name="target">The version of Lua the program is compiled for, as <c>nebra.toml</c> writes it.</param>
public sealed class NebraBundle(string name, string entry, IReadOnlyList<string> roots, IReadOnlyList<BundledFile> files, string package = "", string target = "5.4")
{
    private readonly Dictionary<string, BundledFile> _files = files.ToDictionary(file => file.Path, StringComparer.Ordinal);

    /// <summary>Runs the program and returns its exit code. An error that ends it is written to <paramref name="errors"/>.</summary>
    public int Run(IReadOnlyList<string> arguments, TextWriter errors)
    {
        var locations = new SourceLocations();
        foreach (var file in files.Where(file => file.Lines.Length > 0)) locations.Add(file.Path, file.SourceName, file.Lines);

        using var runtime = new NebraRuntime();
        runtime.AddGlobalsOf(target);
        runtime.AddModuleLoader(module => Find(module) is { } file ? ModuleOf(file) : null);
        runtime.SetArguments(name, arguments);

        var error = runtime.Evaluate(ModuleOf(_files[entry])).Error;
        if (error == null) return 0;

        runtime.FinishOutput();
        errors.WriteLine($"{name}: {locations.Translate(error)}");
        return 1;
    }

    private static LuaModule ModuleOf(BundledFile file) => new(WithoutPreamble(file.Source), "@" + file.Path);

    /// <summary>
    /// Finds the file <c>require</c> loads for <paramref name="module"/>. As in Lua a dot separates
    /// directories, so a relative name such as <c>./util</c> begins with empty ones.
    /// </summary>
    private BundledFile? Find(string module)
    {
        if (package.Length > 0 && NebraRuntime.PathInPackage(package, module) is { } own) return FindBelow(roots.Take(1), own);

        return FindBelow(roots, module);
    }

    private BundledFile? FindBelow(IEnumerable<string> directories, string module)
    {
        var path = string.Join('/', module.Replace('.', '/').Split('/', StringSplitOptions.RemoveEmptyEntries));
        return directories.SelectMany(root => new[] { $"{root}/{path}.lua", $"{root}/{path}/init.lua" })
            .Select(candidate => _files.GetValueOrDefault(candidate))
            .FirstOrDefault(file => file != null);
    }

    /// <summary>
    /// Removes what Lua skips at the start of a file but not of a text: the byte order mark and a
    /// first line beginning with <c>#</c>.
    /// </summary>
    private static byte[] WithoutPreamble(byte[] source)
    {
        var start = source.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        if (start == source.Length || source[start] != '#') return source[start..];

        var end = Array.IndexOf(source, (byte)'\n', start);
        return end < 0 ? [] : source[end..];
    }

    #region Storage

    public void Save(Stream stream)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(name);
        writer.Write(entry);
        writer.Write(package);
        writer.Write(target);
        writer.Write(roots.Count);
        foreach (var root in roots) writer.Write(root);
        writer.Write(files.Count);
        foreach (var file in files)
        {
            writer.Write(file.Path);
            writer.Write(file.Source.Length);
            writer.Write(file.Source);
            writer.Write(file.SourceName);
            writer.Write(file.Lines.Length);
            foreach (var line in file.Lines) writer.Write7BitEncodedInt(line);
        }
    }

    public static NebraBundle Load(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var (name, entry, package, target) = (reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadString());
        var roots = ReadMany(reader, reader.ReadString);
        var files = ReadMany(reader, () =>
            new BundledFile(reader.ReadString(), reader.ReadBytes(reader.ReadInt32()), reader.ReadString(), ReadMany(reader, reader.Read7BitEncodedInt)));
        return new NebraBundle(name, entry, roots, files, package, target);
    }

    private static T[] ReadMany<T>(BinaryReader reader, Func<T> read)
    {
        var items = new T[reader.ReadInt32()];
        for (var index = 0; index < items.Length; index++) items[index] = read();
        return items;
    }

    #endregion
}
