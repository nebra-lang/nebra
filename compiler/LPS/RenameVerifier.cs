using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// Compiles a renamed program in memory and compares it with the original, name by name: every
/// name has to stand for the same declaration as before, and no new error may appear.
/// </summary>
internal static class RenameVerifier
{
    /// <summary>What applying <paramref name="edits"/> to the files of <paramref name="before"/> would change besides the name, or null when nothing.</summary>
    public static string? FindDifference(WorkspaceSnapshot before, IReadOnlyList<RenameEdit> edits, string oldName, string newName, CancellationToken cancellationToken)
    {
        var after = Rebuild(before, edits, cancellationToken);
        if (after.Failure != null) return $"the project cannot be compiled with '{newName}' in place of '{oldName}'";

        return NewError(before, after, newName) ?? ChangedMeaning(before, after, newName);
    }

    private static WorkspaceSnapshot Rebuild(WorkspaceSnapshot before, IReadOnlyList<RenameEdit> edits, CancellationToken cancellationToken)
    {
        var changed = edits.GroupBy(edit => edit.File.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => Apply(group.First().File.SourceText, group), StringComparer.OrdinalIgnoreCase);

        var config = before.Config.Clone();
        config.AnnotationFile = before.Config.AnnotationFile;
        config.SourceOverrides = before.Config.SourceOverrides.Where(entry => !changed.ContainsKey(entry.Key)).Concat(changed)
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);

        var documents = before.Documents.Select(document => changed.TryGetValue(document.Path, out var text) ? document with { Text = text } : document).ToList();
        var texts = documents.Where(document => !before.IsStale(document.Path)).ToDictionary(document => document.Path, document => document.Text, StringComparer.OrdinalIgnoreCase);
        foreach (var stale in documents.Where(document => before.IsStale(document.Path))) texts[stale.Path] = before.GetResult(stale.Path)!.File.Content;
        return WorkspaceSnapshot.Build(before.Version, config, documents, texts, before.IsWorkspace, cancellationToken);
    }

    /// <summary><paramref name="source"/> with <paramref name="edits"/> applied to it.</summary>
    public static string Apply(string source, IEnumerable<RenameEdit> edits)
    {
        var lines = source.Split('\n');
        foreach (var edit in edits.OrderByDescending(edit => edit.Span.StartLn).ThenByDescending(edit => edit.Span.StartCol))
        {
            var line = lines[edit.Span.StartLn - 1];
            lines[edit.Span.StartLn - 1] = line[..(edit.Span.StartCol - 1)] + edit.NewText + line[(edit.Span.EndCol - 1)..];
        }

        return string.Join('\n', lines);
    }

    private static string? NewError(WorkspaceSnapshot before, WorkspaceSnapshot after, string newName)
    {
        foreach (var path in after.SourcePaths)
        {
            var known = before.DiagnosticsFor(path).Where(IsError).GroupBy(Place).ToDictionary(group => group.Key, group => group.Count());
            foreach (var error in after.DiagnosticsFor(path).Where(IsError))
            {
                if (known.TryGetValue(Place(error), out var remaining) && remaining > 0)
                {
                    known[Place(error)] = remaining - 1;
                    continue;
                }

                return $"with the name '{newName}' the program has an error at {after.Describe(error.Span)}: {error.Message}";
            }
        }

        return null;
    }

    private static string? ChangedMeaning(WorkspaceSnapshot before, WorkspaceSnapshot after, string newName)
    {
        var originals = new Signatures(before);
        var renamed = new Signatures(after);
        for (var position = 0; position < originals.Count && position < renamed.Count; position++)
        {
            if (originals[position] != renamed[position])
            {
                return $"with the name '{newName}' the '{renamed.At(position).Name}' at {after.Describe(renamed.At(position).Written.Name.Span)} would mean something else";
            }
        }

        return originals.Count == renamed.Count ? null : $"with the name '{newName}' the program would have a different meaning";
    }

    private static bool IsError(Diagnostic diagnostic) => diagnostic.Level == DiagnosticLevel.Error;

    private static (DiagnosticCode, int) Place(Diagnostic diagnostic) => (diagnostic.Code, diagnostic.Span.StartLn);

    /// <summary>
    /// What each name of a program stands for, written without the names themselves: a declaration
    /// of the project is told by its position among all names, one outside by its place.
    /// </summary>
    private sealed class Signatures
    {
        private readonly WorkspaceSnapshot _snapshot;
        private readonly IReadOnlyList<Occurrence> _occurrences;
        private readonly Dictionary<NameRef, int> _positions = new(ReferenceEqualityComparer.Instance);

        public Signatures(WorkspaceSnapshot snapshot)
        {
            _snapshot = snapshot;
            _occurrences = snapshot.Occurrences.All;
            for (var position = 0; position < _occurrences.Count; position++) _positions[_occurrences[position].Written.Name] = position;
        }

        public int Count => _occurrences.Count;

        public Occurrence At(int position) => _occurrences[position];

        public string this[int position]
        {
            get
            {
                var occurrence = _occurrences[position];
                var isLabel = occurrence.Written.Role is WrittenRole.Label or WrittenRole.LabelUse;
                var chosen = !isLabel && occurrence.Written.Name.Sym != SymID.Invalid ? Of(_snapshot.Names.TargetOf(occurrence.Written.Name.Sym)) : "";
                return $"{occurrence.File.FilePath} {occurrence.Written.Role} {chosen} [{string.Join(" ", occurrence.Targets.Select(Of).Distinct().Order(StringComparer.Ordinal))}]";
            }
        }

        private string Of(NameTarget target)
        {
            return target switch
            {
                MemberTarget { Owner: StructType } => "field",
                PathTarget path => $"path {Declarations(new SymbolTarget(path.Root))} {path.Path.Count(character => character == '.')}",
                LabelTarget label => $"label {Place(label.Label.Name)}",
                UnknownMemberTarget => "unknown",
                _ => $"{target.GetType().Name} {Declarations(target)}",
            };
        }

        private string Declarations(NameTarget target)
        {
            return string.Join(",", _snapshot.Names.DeclarationsOf(target).Select(Place).Order(StringComparer.Ordinal));
        }

        private string Place(NameRef declaration)
        {
            return _positions.TryGetValue(declaration, out var position)
                ? position.ToString()
                : $"{declaration.Span.File}:{declaration.Span.StartLn}:{declaration.Span.StartCol}";
        }
    }
}
