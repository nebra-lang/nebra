using Nebra.Compiler;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// Tidies a file's imports: names the file never uses are dropped, imports of one module that
/// follow each other are merged, and names and imports are sorted. Imports with other code or a
/// comment between them stay apart, and one sharing its line with something else stays where it is.
/// Importing a module runs it, so an import that ends up without names goes away only if running
/// the module does nothing, and modules that do something keep their order.
/// </summary>
public static class OrganizeImports
{
    /// <summary>
    /// The changes that organize the imports of <paramref name="result"/>, empty when they already are
    /// and while the file has syntax errors, as names it uses may seem unused then.
    /// </summary>
    public static SourceEdit Compute(AnalysisResult result)
    {
        if (result.HasSyntaxErrors) return new SourceEdit(result);

        var context = RefactoringContext.Of(result);
        var edit = new SourceEdit(result);
        var imports = WrittenImports(context);
        var unused = UnusedNames(context, imports);

        foreach (var run in Runs(context, imports))
        {
            if (IsAlone(context, run[0])) OrganizeRun(context, run, unused, edit);
            else Prune(context, run[0], unused, edit);
        }

        return edit.IsEmpty || EditCheck.KeepsMeaning(result, edit) ? edit : new SourceEdit(result);
    }

    private sealed record Entry(string Module, string Text, bool RunsCode);

    /// <summary>The import statements of the file, one for each that is written there.</summary>
    private static List<ImportStmt> WrittenImports(RefactoringContext context)
    {
        var starts = context.Tokens.Where(token => token.Type == NebraLexer.IMPORT).Select(token => token.Start).ToHashSet();
        return ImportEdits.WrittenIn(context.Result)
            .Where(import => starts.Contains(context.Start(import)))
            .DistinctBy(context.Start)
            .ToList();
    }

    /// <summary>
    /// The specifiers whose name the file does not use. A name the tree does not tell about counts
    /// as a use, one that stands for something else declared in the file does not.
    /// </summary>
    private static HashSet<ImportSpecifier> UnusedNames(RefactoringContext context, List<ImportStmt> imports)
    {
        var ranges = ImportEdits.WrittenIn(context.Result).Select(import => (Start: context.Start(import), End: context.End(import))).ToList();
        var used = context.Names
            .Where(name => name.IsReference && !ranges.Any(range => range.Start <= name.Token.Start && name.Token.Start < range.End))
            .Where(name => !IsDeclaredInFile(context.Result, name.Symbol))
            .Select(name => name.Name)
            .ToHashSet(StringComparer.Ordinal);

        return imports.SelectMany(import => import.Specifiers).Where(specifier => !used.Contains(LocalName(specifier))).ToHashSet();
    }

    private static bool IsDeclaredInFile(AnalysisResult result, SymID id)
    {
        if (!result.Syms.GetByID(id, out var symbol)) return false;
        if (symbol.Kind == SymbolKind.TypeParam) return true;
        return symbol.ImportedFrom == SymID.Invalid
            && result.Snapshot.TryGetNode(symbol.DeclaringNode, out var node, out var file) && node is not ImportStmt
            && string.Equals(Path.GetFullPath(file), Path.GetFullPath(result.FilePath), SourcePaths.Comparison);
    }

    private static string LocalName(ImportSpecifier specifier) => (specifier.Alias ?? specifier.Name).Name;

    /// <summary>The imports in groups that follow each other with nothing but blank lines between them.</summary>
    private static IEnumerable<List<ImportStmt>> Runs(RefactoringContext context, List<ImportStmt> imports)
    {
        var run = new List<ImportStmt>();
        foreach (var import in imports)
        {
            var follows = run.Count > 0 && IsAlone(context, run[^1]) && IsAlone(context, import)
                && context.Text[context.End(run[^1])..context.Start(import)].All(character => char.IsWhiteSpace(character) || character == ';');
            if (run.Count > 0 && !follows)
            {
                yield return run;
                run = [];
            }

            run.Add(import);
        }

        if (run.Count > 0) yield return run;
    }

    /// <summary>Whether the lines of an import hold nothing else, comments included.</summary>
    private static bool IsAlone(RefactoringContext context, ImportStmt import)
    {
        return context.OwnsLines(context.Start(import), context.End(import)) && !HoldsComment(context, import);
    }

    private static bool HoldsComment(RefactoringContext context, ImportStmt import)
    {
        return context.Tokens.Any(token => token.IsComment && token.Start >= context.Start(import) && token.End <= context.End(import));
    }

    private static void OrganizeRun(RefactoringContext context, List<ImportStmt> run, HashSet<ImportSpecifier> unused, SourceEdit edit)
    {
        var names = run.SelectMany(import => import.Specifiers).Where(specifier => !unused.Contains(specifier)).GroupBy(LocalName);
        if (names.Any(name => name.Select(specifier => specifier.Name.Name).Distinct().Count() > 1)) return;

        var entries = Sorted(Merged(context, run, unused));
        if (entries.Select(entry => entry.Text).SequenceEqual(run.Select(import => Written(context, import)))) return;

        var (start, end) = (SourceText.LineStart(context.Text, context.Start(run[0])), SourceText.LineEnd(context.Text, context.End(run[^1])));
        if (entries.Count > 0) edit.Replace(start, end, string.Join(SourceText.LineBreak(context.Text), entries.Select(entry => entry.Text)));
        else if (!context.ContinuesStatement(end)) edit.Remove(start, SourceText.NextLine(context.Text, end));
    }

    /// <summary>What remains of the imports of a run, those of the same names of the same module joined into the first of them.</summary>
    private static List<Entry> Merged(RefactoringContext context, List<ImportStmt> run, HashSet<ImportSpecifier> unused)
    {
        var sourceRoot = ImportEdits.SourceRoot(context.Result);
        var entries = new List<Entry>();
        foreach (var group in run.GroupBy(import => import.Kind == ImportKind.Named
                     ? (ImportEdits.Resolve(context.Result.FilePath, import.Module.Name, sourceRoot) ?? import.Module.Name, import.IsTypeImport)
                     : ("#" + context.Start(import), false)))
        {
            var first = group.First();
            var runsCode = !first.IsTypeImport && !ModuleEffects.LoadsSilently(context.Result, first.Module.Name);
            if (first.Kind != ImportKind.Named)
            {
                entries.Add(new Entry(first.Module.Name, Written(context, first), runsCode));
                continue;
            }

            var specifiers = group.SelectMany(import => import.Specifiers).Where(specifier => !unused.Contains(specifier))
                .Select(ImportEdits.Render).Distinct().Order(StringComparer.Ordinal).ToList();
            if (specifiers.Count == 0 && !runsCode) continue;

            var isUnchanged = group.Count() == 1 && first.Specifiers.Count == specifiers.Count
                && first.Specifiers.Select(ImportEdits.Render).SequenceEqual(specifiers);
            entries.Add(new Entry(first.Module.Name, isUnchanged ? Written(context, first) : Rendered(context, first, specifiers), runsCode));
        }

        return entries;
    }

    /// <summary>The imports by module, except that the modules that do something when loaded keep their order.</summary>
    private static List<Entry> Sorted(List<Entry> entries)
    {
        var inOrder = new Queue<Entry>(entries.Where(entry => entry.RunsCode));
        return entries
            .OrderBy(entry => entry.Module, StringComparer.Ordinal)
            .ToList()
            .ConvertAll(entry => entry.RunsCode ? inOrder.Dequeue() : entry);
    }

    /// <summary>The import as it is written, up to the end of its line.</summary>
    private static string Written(RefactoringContext context, ImportStmt import)
    {
        return context.Text[context.Start(import)..SourceText.LineEnd(context.Text, context.End(import))].TrimEnd();
    }

    private static string Rendered(RefactoringContext context, ImportStmt import, List<string> specifiers)
    {
        var (keywords, module, ending) = Parts(context, import);
        if (specifiers.Count == 0) return $"import {module}{ending}";
        if (!context.Text[context.Start(import)..context.End(import)].Contains('\n'))
            return $"{keywords} {{ {string.Join(", ", specifiers)} }} from {module}{ending}";

        var lineBreak = SourceText.LineBreak(context.Text);
        var indent = SourceText.IndentUnit(context.Text);
        return $"{keywords} {{{lineBreak}{string.Join("," + lineBreak, specifiers.Select(specifier => indent + specifier))}{lineBreak}}} from {module}{ending}";
    }

    /// <summary>The keywords an import starts with, its module with the quotes it is written in, and what follows it on the line.</summary>
    private static (string Keywords, string Module, string Ending) Parts(RefactoringContext context, ImportStmt import)
    {
        var tokens = context.Tokens.Where(token => token.Start >= context.Start(import) && token.End <= context.End(import)).ToList();
        var end = context.End(import);
        return (import.IsTypeImport ? "import type" : "import", tokens[^1].Text, context.Text[end..SourceText.LineEnd(context.Text, end)].TrimEnd());
    }

    /// <summary>Takes the unused names out of an import that has to stay where it is.</summary>
    private static void Prune(RefactoringContext context, ImportStmt import, HashSet<ImportSpecifier> unused, SourceEdit edit)
    {
        if (import.Kind != ImportKind.Named || HoldsComment(context, import) || !import.Specifiers.Any(unused.Contains)) return;

        var kept = import.Specifiers.Where(specifier => !unused.Contains(specifier)).Select(ImportEdits.Render).ToList();
        var (start, end) = (context.Start(import), context.End(import));
        if (kept.Count > 0)
        {
            edit.Replace(context.Start(import.Specifiers[0].Span), context.End(import.Specifiers[^1].Span), string.Join(", ", kept));
        }
        else if (!import.IsTypeImport && !ModuleEffects.LoadsSilently(context.Result, import.Module.Name))
        {
            edit.Replace(start, end, $"import {Parts(context, import).Module}");
        }
        else if (!context.ContinuesStatement(end))
        {
            while (end < context.Text.Length && context.Text[end] is ' ' or '\t' or ';') end++;
            edit.Remove(start, end);
        }
    }
}
