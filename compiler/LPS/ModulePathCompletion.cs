using Nebra.Compiler;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nebra.LPS;

/// <summary>
/// Completes the path in an import, one part of it at a time: the files and directories next to the
/// file and below the source directory, the installed packages with their modules, and the modules
/// described with <c>declare module</c>.
/// </summary>
public static class ModulePathCompletion
{
    /// <summary>The items for the path in the string at the cursor, which is at <paramref name="offset"/>.</summary>
    public static List<CompletionItem> Items(AnalysisResult result, CodeAtCursor code, int offset)
    {
        var text = result.SourceText;
        var written = text[Math.Min(code.WordStart + 1, offset)..offset];
        var parent = written[..(written.LastIndexOf('/') + 1)];

        var end = offset;
        while (end < code.WordEnd && text[end] is not ('/' or '"' or '\'' or '\r' or '\n')) end++;
        var goesOn = end < text.Length && text[end] == '/';
        var range = new Range(SourceText.PositionAt(text, offset - written.Length + parent.Length), SourceText.PositionAt(text, end));

        return OnDisk(result, parent).Concat(Named(result, parent))
            .GroupBy(part => part.Name, StringComparer.Ordinal)
            .Select(group => Item(group.Key, group.All(part => part.IsDirectory), range, goesOn))
            .ToList();
    }

    private static CompletionItem Item(string name, bool isDirectory, Range range, bool goesOn)
    {
        return new CompletionItem
        {
            Label = name,
            Kind = isDirectory ? CompletionItemKind.Folder : CompletionItemKind.File,
            TextEdit = new TextEditOrInsertReplaceEdit(new TextEdit { Range = range, NewText = isDirectory && !goesOn ? name + "/" : name })
        };
    }

    private static IEnumerable<(string Name, bool IsDirectory)> OnDisk(AnalysisResult result, string parent)
    {
        var directories = new[] { Path.GetDirectoryName(result.FilePath)!, ImportEdits.SourceRoot(result) }
            .Select(directory => new DirectoryInfo(Path.Combine(directory, parent)))
            .Where(directory => directory.Exists)
            .DistinctBy(directory => directory.FullName.TrimEnd(Path.DirectorySeparatorChar));

        foreach (var directory in directories)
        {
            foreach (var child in directory.EnumerateDirectories().Where(child => !child.Name.StartsWith('.') && child.Name != ProjectFiles.ModulesDirectory))
                yield return (child.Name, true);

            foreach (var file in directory.EnumerateFiles("*.neb").Where(file => !string.Equals(file.FullName, result.FilePath, SourcePaths.Comparison)))
                yield return (file.Name[..file.Name.LastIndexOf(file.Name.EndsWith(".d.neb", StringComparison.OrdinalIgnoreCase) ? ".d.neb" : ".neb", StringComparison.OrdinalIgnoreCase)], false);
        }
    }

    /// <summary>The next part of the modules an import finds by their name.</summary>
    private static IEnumerable<(string Name, bool IsDirectory)> Named(AnalysisResult result, string parent)
    {
        return DeclaredModules.Names(result.Snapshot).Concat(DependencyExports.ModuleNames(result.Snapshot.Config))
            .Where(name => name.Length > parent.Length && name.StartsWith(parent, StringComparison.Ordinal))
            .Select(name => name[parent.Length..])
            .Select(rest => (rest.Split('/')[0], rest.Contains('/')));
    }
}
