using Nebra.Compiler;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Writes import statements the way the compiler reads them: module specifiers relative to the
/// importing file's directory or the source root, existing imports recognised by the file they
/// resolve to rather than by their text, and new names merged into an import of the same module.
/// </summary>
public static class ImportEdits
{
    /// <summary>
    /// The specifier that makes <paramref name="targetPath"/> importable from
    /// <paramref name="importerPath"/>: relative to the importer's directory when the target lies
    /// beneath it, otherwise relative to the project's source root.
    /// </summary>
    public static string ModuleSpecifier(string importerPath, string targetPath, string sourceRoot)
    {
        var importerDirectory = Path.GetDirectoryName(Path.GetFullPath(importerPath))!;
        var target = Path.GetFullPath(targetPath);
        var baseDirectory = IsBeneath(target, importerDirectory) || !IsBeneath(target, sourceRoot)
            ? importerDirectory
            : Path.GetFullPath(sourceRoot);

        var relative = Path.GetRelativePath(baseDirectory, target).Replace('\\', '/');
        foreach (var suffix in new[] { "/init.d.neb", "/init.neb", ".d.neb", ".neb" })
        {
            if (relative.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return relative[..^suffix.Length];
            }
        }

        return relative;
    }

    /// <summary>The file a module specifier written in <paramref name="importerPath"/> resolves to, if any.</summary>
    public static string? Resolve(string importerPath, string specifier, string sourceRoot)
    {
        if (!SourcePaths.CanNameFile(specifier)) return null;

        var module = specifier.EndsWith(".neb", StringComparison.OrdinalIgnoreCase) ? specifier[..^4] : specifier;
        var directories = new[] { Path.GetDirectoryName(Path.GetFullPath(importerPath))!, Path.GetFullPath(sourceRoot) };

        foreach (var directory in directories)
        {
            string[] candidates =
            [
                Path.Combine(directory, module + ".d.neb"),
                Path.Combine(directory, module + ".neb"),
                Path.Combine(directory, module, "init.d.neb"),
                Path.Combine(directory, module, "init.neb")
            ];

            var found = candidates.FirstOrDefault(File.Exists);
            if (found != null) return Path.GetFullPath(found);
        }

        return null;
    }

    /// <summary>
    /// The edit that imports <paramref name="name"/> from the module at <paramref name="targetPath"/>
    /// into <paramref name="result"/>: added to a named import already reaching that module, or
    /// written as a new import after the existing ones. Null when the name is already imported.
    /// </summary>
    public static TextEdit? AddImport(AnalysisResult result, string name, string targetPath)
    {
        var sourceRoot = SourceRoot(result);
        var target = Path.GetFullPath(targetPath);
        var existing = WrittenIn(result).FirstOrDefault(import => IsMergeable(import, false)
            && string.Equals(Resolve(result.FilePath, import.Module.Name, sourceRoot), target, SourcePaths.Comparison));

        return AddImport(result, existing, name, ModuleSpecifier(result.FilePath, target, sourceRoot), false);
    }

    /// <summary>
    /// The edit that imports <paramref name="export"/> of an installed package into
    /// <paramref name="result"/>, by the same rules as a name of the project.
    /// </summary>
    public static TextEdit? AddImport(AnalysisResult result, ImportableExport export)
    {
        var existing = WrittenIn(result).FirstOrDefault(import => IsMergeable(import, export.TypeOnly) && import.Module.Name == export.Module);

        return AddImport(result, existing, export.Name, export.Module, export.TypeOnly);
    }

    /// <summary>
    /// Adds imports of the types of other files the source of <paramref name="types"/> names, unless
    /// the file can name them already. Only the names are needed, so a module the file does not
    /// import yet is not loaded for them. The <paramref name="values"/>, each with the file declaring
    /// it, are imported to be used while the program runs.
    /// </summary>
    public static void AddTypes(SourceEdit edit, AnalysisResult result, IEnumerable<Type> types, IReadOnlyCollection<(string Name, string Origin)>? values = null)
    {
        var used = (values ?? []).OrderBy(value => value.Name, StringComparer.Ordinal).ToList();
        AddNames(edit, result, used, typeOnly: false);
        AddNames(edit, result, ForeignTypes(result, types).Where(type => !used.Exists(value => value.Name == type.Name)), typeOnly: true);
    }

    private static void AddNames(SourceEdit edit, AnalysisResult result, IEnumerable<(string Name, string Origin)> names, bool typeOnly)
    {
        var sourceRoot = SourceRoot(result);
        var imports = WrittenIn(result).Where(import => import is { Kind: ImportKind.Named, IsReExport: false }).ToList();
        var known = imports.SelectMany(import => import.Specifiers).Select(specifier => (specifier.Alias ?? specifier.Name).Name).ToHashSet(StringComparer.Ordinal);

        foreach (var module in names.Where(name => !known.Contains(name.Name)).GroupBy(name => ModuleOf(result, name.Name, name.Origin, sourceRoot)))
        {
            var target = Resolve(result.FilePath, module.Key, sourceRoot);
            var existing = imports.Where(import => typeOnly || !import.IsTypeImport).FirstOrDefault(import => import.Module.Name == module.Key
                || target != null && string.Equals(Resolve(result.FilePath, import.Module.Name, sourceRoot), target, SourcePaths.Comparison));

            if (existing == null) AddStatement(edit, result, $"import {(typeOnly ? "type " : "")}{{ {string.Join(", ", module.Select(name => name.Name))} }} from \"{module.Key}\"");
            else foreach (var name in module) AddName(edit, result, existing, name.Name);
        }
    }

    /// <summary>The types of other files the source of <paramref name="types"/> names, with the file declaring each.</summary>
    private static IEnumerable<(string Name, string Origin)> ForeignTypes(AnalysisResult result, IEnumerable<Type> types)
    {
        return types.SelectMany(TypeSyntax.NamedIn)
            .Select(type => (Name: TypeSyntax.NameOf(type)!, Origin: OriginOf(type)!))
            .Where(type => type.Origin != null && !string.Equals(Path.GetFullPath(type.Origin), Path.GetFullPath(result.FilePath), SourcePaths.Comparison))
            .Distinct()
            .OrderBy(type => type.Name, StringComparer.Ordinal);
    }

    private static string? OriginOf(Type type) => type switch
    {
        ClassType classType => classType.Origin,
        InterfaceType interfaceType => interfaceType.Origin,
        EnumType enumType => enumType.Origin,
        _ => null
    };

    /// <summary>The module to import <paramref name="name"/> from, which <paramref name="origin"/> declares.</summary>
    private static string ModuleOf(AnalysisResult result, string name, string origin, string sourceRoot)
    {
        var export = DeclaredModules.Find(result.Snapshot, name, origin) ?? DependencyExports.Find(result.Snapshot.Config, name, origin);
        return export?.Module ?? ModuleSpecifier(result.FilePath, Path.GetFullPath(origin), sourceRoot);
    }

    private static bool IsMergeable(ImportStmt import, bool typeOnly)
    {
        return import is { Kind: ImportKind.Named, IsReExport: false } && import.IsTypeImport == typeOnly;
    }

    private static TextEdit? AddImport(AnalysisResult result, ImportStmt? existing, string name, string module, bool typeOnly)
    {
        var edit = new SourceEdit(result);
        if (existing != null) AddName(edit, result, existing, name);
        else AddStatement(edit, result, $"{(typeOnly ? "import type" : "import")} {{ {name} }} from \"{module}\"");
        return edit.ToTextEdits().FirstOrDefault();
    }

    /// <summary>Adds a name to an import in the order of the names, laid out like the others, unless it is there already.</summary>
    private static void AddName(SourceEdit edit, AnalysisResult result, ImportStmt import, string name)
    {
        if (import.Specifiers.Any(specifier => (specifier.Alias ?? specifier.Name).Name == name)) return;

        var text = result.SourceText;
        var opening = text.IndexOf('{', SourceText.Range(text, import.Span).Start) + 1;
        if (import.Specifiers.Count == 0)
        {
            edit.Insert(opening, $" {name} ");
            return;
        }

        var start = SourceText.Range(text, import.Specifiers[0].Span).Start;
        var gap = text[opening..start];
        var separator = gap.Contains('\n') && string.IsNullOrWhiteSpace(gap) ? "," + gap : ", ";
        var next = import.Specifiers.FirstOrDefault(specifier => string.CompareOrdinal(Render(specifier), name) > 0);
        if (next == null) edit.Insert(SourceText.Range(text, import.Specifiers[^1].Span).End, separator + name);
        else edit.Insert(SourceText.Range(text, next.Span).Start, name + separator);
    }

    /// <summary>
    /// Adds an import after those the file starts with, or in front of its first statement: below
    /// the comments at the top, but above the documentation comment that belongs to the statement.
    /// </summary>
    private static void AddStatement(SourceEdit edit, AnalysisResult result, string import)
    {
        var context = RefactoringContext.Of(result);
        var text = result.SourceText;
        var lineBreak = SourceText.LineBreak(text);

        var leading = result.Hir.Body.SkipWhile(statement => statement is ImportStmt added && added.IsAutomatic)
            .TakeWhile(statement => statement is ImportStmt).LastOrDefault();
        if (leading != null)
        {
            var end = context.End(leading);
            var lineEnd = SourceText.LineEnd(text, end);
            var isLastOnLine = context.Tokens.All(token => token.End <= end || token.Start >= lineEnd || token.IsComment && token.End <= lineEnd);
            if (isLastOnLine) AddLineBelow(lineEnd);
            else edit.Insert(SourceText.LineStart(text, context.Start(leading)), import + lineBreak);
            return;
        }

        var code = context.Tokens.FirstOrDefault(token => !token.IsComment);
        var limit = code == null ? text.Length : context.LineAbove(code.Start);
        if (context.Tokens.LastOrDefault(token => token.IsComment && token.End <= limit) is { } comment) AddLineBelow(comment.End);
        else edit.Insert(0, import + lineBreak);

        void AddLineBelow(int offset)
        {
            var next = SourceText.NextLine(text, offset);
            edit.Insert(next, text[next - 1] == '\n' ? import + lineBreak : lineBreak + import);
        }
    }

    public static string SourceRoot(AnalysisResult result)
    {
        var config = result.Snapshot.Config;
        return Path.GetFullPath(Path.Combine(config.ProjectRoot, config.Source));
    }

    public static string Render(ImportSpecifier specifier)
    {
        return specifier.Alias == null ? specifier.Name.Name : $"{specifier.Name.Name} as {specifier.Alias.Name}";
    }

    /// <summary>The imports the file itself writes, those the project adds to every file left out.</summary>
    public static IEnumerable<ImportStmt> WrittenIn(AnalysisResult result)
    {
        return result.Hir.Body.OfType<ImportStmt>().Where(import => !import.IsAutomatic);
    }

    private static bool IsBeneath(string path, string directory)
    {
        var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(root, SourcePaths.Comparison);
    }
}
