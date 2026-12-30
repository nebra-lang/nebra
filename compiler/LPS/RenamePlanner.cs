using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Antlr4.Runtime;
using Nebra.Compiler.Annotations;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>A place to write the new name at, in the file <paramref name="File"/>.</summary>
public sealed record RenameEdit(AnalysisResult File, TextSpan Span, string NewText);

/// <summary>The outcome of asking for a rename: the edits that carry it out, or the reason it cannot be done safely.</summary>
public sealed record RenamePlan(IReadOnlyList<RenameEdit> Edits, string? Refusal)
{
    public static RenamePlan Refuse(string reason) => new([], reason);
}

/// <summary>
/// Works out what renaming the thing under the cursor takes. The edits cover every occurrence the
/// <see cref="OccurrenceIndex"/> knows, and the renamed program is compiled in memory and compared
/// with the original before they are handed out: every name in it has to stand for what it stood
/// for before. What cannot be renamed without a chance of changing what the program does is refused
/// with a reason. The tags of documentation comments that describe the renamed name follow it.
/// </summary>
public sealed partial class RenamePlanner(WorkspaceSnapshot snapshot)
{
    private readonly OccurrenceIndex _index = snapshot.Occurrences;

    /// <summary>
    /// The occurrence a rename at the one-based position would start from, or null with the reason
    /// in <paramref name="refusal"/> when there is nothing there that can be renamed. The reason is
    /// null when the position is not on a name at all.
    /// </summary>
    public Occurrence? Find(AnalysisResult file, int line, int col, out string? refusal)
    {
        refusal = null;
        if (_index.At(file, line, col) is not { } occurrence) return null;

        refusal = WhyFixed(occurrence);
        return refusal == null ? occurrence : null;
    }

    /// <summary>Plans renaming what stands at the one-based position to <paramref name="newName"/>.</summary>
    public RenamePlan Plan(AnalysisResult file, int line, int col, string newName, CancellationToken cancellationToken = default)
    {
        if (Find(file, line, col, out var refusal) is not { } occurrence)
        {
            return RenamePlan.Refuse(refusal ?? "there is no name here to rename");
        }

        if (newName == occurrence.Name) return new RenamePlan([], null);
        if (WhyNotNamed(newName) is { } invalid) return RenamePlan.Refuse(invalid);
        if (WhyTaken(occurrence, newName) is { } taken) return RenamePlan.Refuse(taken);
        if (new RenameHazards(snapshot, occurrence).Find() is { } hazard) return RenamePlan.Refuse(hazard);
        if (!TryCollectEdits(occurrence, newName, out var edits, out var obstacle)) return RenamePlan.Refuse(obstacle);

        return RenameVerifier.FindDifference(snapshot, edits, occurrence.Name, newName, cancellationToken) is { } difference
            ? RenamePlan.Refuse(difference)
            : new RenamePlan(edits, null);
    }

    /// <summary>Why the name <paramref name="occurrence"/> stands for cannot change, whatever the new one is; null when it can.</summary>
    private string? WhyFixed(Occurrence occurrence)
    {
        var name = occurrence.Name;
        switch (occurrence.Written.Role)
        {
            case WrittenRole.Annotation:
                return $"'@{name}' is named after the file that defines the annotation";
            case WrittenRole.AnnotationArgument:
                return $"'{name}' is a parameter of '@{occurrence.Written.Owner}', which is declared outside of the program";
            case WrittenRole.Module:
                return $"the module '{name}' is named after its file";
        }

        if (snapshot.Failure != null) return "the project cannot be analyzed at the moment";
        if (name == "self" && !IsDeclaredAs(occurrence, name)) return "'self' is the receiver of the method and has no other name";
        if (occurrence.Targets.Count == 0) return $"'{name}' is not declared anywhere";
        if (name is "_" or "_G" or "self") return $"'{name}' has a meaning of its own";

        var targets = _index.TargetsAlike(occurrence);
        if (targets.SelectMany(snapshot.Names.DeclarationsOf).FirstOrDefault(snapshot.IsOutside) is { } outside) return WhyOutside(name, outside);
        if (targets.OfType<SymbolTarget>().Any(target => !snapshot.TryGetSymbol(target.Symbol, out var symbol) || symbol.DeclaringNode == NodeID.Invalid)) return $"'{name}' is built into the language";
        if (targets.OfType<MemberTarget>().Any() && WhyMemberFixed(targets, name) is { } fixedMember) return fixedMember;

        var alike = _index.WrittenAlike(occurrence);
        if (!alike.Any(IsIntroduced)) return $"the type of the value does not say where '{name}' is declared";
        if (alike.Any(IsDeclared) && !alike.Any(IsImplemented)) return $"'{name}' is declared with 'declare', which describes code outside the program that keeps the name";
        if (snapshot.Config.AnnotationFile && alike.Any(IsAnnotationParameter)) return $"'{name}' is a parameter of the annotation, which the files using it write as well";
        if (snapshot.Config.AnnotationFile && alike.Any(found => IsExported(found) || IsInExportedTable(found))) return $"the compiler looks for '{name}' in an annotation file";
        return null;
    }

    /// <summary>Whether <paramref name="occurrence"/> stands for something declared under <paramref name="name"/>, as the implicit receiver of a method is not.</summary>
    private bool IsDeclaredAs(Occurrence occurrence, string name) =>
        occurrence.Targets.SelectMany(snapshot.Names.DeclarationsOf).Any(declared => declared.Name == name);

    private string WhyOutside(string name, NameRef declaration)
    {
        var file = declaration.Span.File;
        return string.IsNullOrEmpty(file) || !Path.IsPathRooted(file)
            ? $"'{name}' belongs to the standard library"
            : $"'{name}' is declared outside the project, at {snapshot.Describe(declaration.Span)}";
    }

    private string? WhyMemberFixed(IReadOnlyList<NameTarget> targets, string name)
    {
        if (name.StartsWith("__", StringComparison.Ordinal)) return $"'{name}' has a meaning to Lua";
        if (name == "iterator") return "'iterator' is what a 'for' loop calls on an object";

        var shared = targets.OfType<MemberTarget>().Where(target => target.Owner is StructType).ToHashSet();
        if (shared.Count == 0) return null;

        var fields = snapshot.LibraryPrograms().SelectMany(NameWalker.In).Where(written => written.Role == WrittenRole.StructField && written.Name.Name == name);
        return fields.Any(field => snapshot.Types.GetByID(((StructTypeRef)field.Owner).ResolvedType, out var owner) && shared.Contains(new MemberTarget(owner, name)))
            ? $"a table type of a library outside the project has the field '{name}' too"
            : null;
    }

    /// <summary>Why <paramref name="newName"/> cannot be the name of anything; null when it can.</summary>
    private static string? WhyNotNamed(string newName)
    {
        if (!Identifier().IsMatch(newName)) return $"'{newName}' is not a valid name: a name consists of letters, digits and underscores and does not start with a digit";

        var lexer = new NebraLexer(CharStreams.fromString(newName));
        lexer.RemoveErrorListeners();
        if (lexer.NextToken().Type != NebraLexer.NAME) return $"'{newName}' is a keyword";
        if (newName is "self" or "_" or "_G" or "_ENV") return $"'{newName}' has a meaning of its own";
        return newName.StartsWith("__", StringComparison.Ordinal) ? "names starting with '__' are reserved for Lua and the code the compiler generates" : null;
    }

    /// <summary>
    /// Why <paramref name="newName"/> cannot be given to what <paramref name="occurrence"/> stands
    /// for although it is a valid name: something in the same place has it already.
    /// </summary>
    private string? WhyTaken(Occurrence occurrence, string newName)
    {
        var targets = _index.TargetsAlike(occurrence);
        var owners = targets.OfType<MemberTarget>().Select(member => member.Owner).ToHashSet();
        if (owners.Count > 0 && newName == "iterator") return "'iterator' is what a 'for' loop calls on an object";

        foreach (var type in snapshot.Types.All.Where(type => owners.Contains(type) || NameResolver.Lineage(type).Any(owners.Contains)))
        {
            if (snapshot.Names.MembersOf(type, newName).Count > 0) return $"'{NebraProject.FormatType(snapshot.Types, type)}' already has '{newName}'";
        }

        if (targets.OfType<PathTarget>().FirstOrDefault() is { } path && _index.All.FirstOrDefault(other => other.Targets.Any(target => target is PathTarget taken
                && taken.Root == path.Root && taken.Path == path.Path[..(path.Path.LastIndexOf('.') + 1)] + newName)) is { } field)
        {
            return $"the table already has '{newName}', at {snapshot.Describe(field.Written.Name.Span)}";
        }

        if (!_index.WrittenAlike(occurrence).Any(_index.IsGlobal)) return null;
        if (_index.All.FirstOrDefault(other => other.Name == newName && _index.NamesGlobal(other)) is { } global)
        {
            return $"there already is a global '{newName}', at {snapshot.Describe(global.Written.Name.Span)}";
        }

        return _index.IsGlobalOutside(newName) ? $"'{newName}' is a global of the standard library or a package" : null;
    }

    private bool TryCollectEdits(Occurrence renamed, string newName, out IReadOnlyList<RenameEdit> edits, [NotNullWhen(false)] out string? obstacle)
    {
        var collected = new List<RenameEdit>();
        edits = collected;

        if (UnreadableFile(renamed.Name) is { } unreadable)
        {
            obstacle = $"'{unreadable}' mentions '{renamed.Name}' but has syntax errors; fix them first";
            return false;
        }

        foreach (var occurrence in _index.WrittenAlike(renamed).DistinctBy(occurrence => (occurrence.File.FilePath, occurrence.Span.StartLn, occurrence.Span.StartCol)))
        {
            collected.AddRange(DocumentedNames.Of(occurrence).Select(place => new RenameEdit(occurrence.File, place, newName)));
            if (occurrence.File.TextAt(occurrence.Span) == occurrence.Name)
            {
                collected.Add(new RenameEdit(occurrence.File, occurrence.Span, newName));
            }
            else if (occurrence.Written.Role is WrittenRole.IndexKey or WrittenRole.TypeKey or WrittenRole.ReflectionId)
            {
                obstacle = $"the text at {snapshot.Describe(occurrence.Span)} stands for '{renamed.Name}' but is not written that way";
                return false;
            }
        }

        obstacle = null;
        return true;
    }

    /// <summary>A file of the project that mentions <paramref name="name"/> but is not compiled as it stands, for a syntax error in it.</summary>
    private string? UnreadableFile(string name)
    {
        var mention = new Regex($@"\b{Regex.Escape(name)}\b");
        return snapshot.Documents
            .Where(document => snapshot.IsStale(document.Path) || snapshot.GetResult(document.Path) is not { HasSyntaxErrors: false })
            .Where(document => mention.IsMatch(document.Text))
            .Select(document => Path.GetRelativePath(snapshot.Config.ProjectRoot, document.Path).Replace(Path.DirectorySeparatorChar, '/'))
            .FirstOrDefault();
    }

    /// <summary>Whether <paramref name="occurrence"/> brings what it names into being, rather than using it.</summary>
    private static bool IsIntroduced(Occurrence occurrence)
    {
        return occurrence.Written.Role is WrittenRole.Declaration or WrittenRole.TypeParameter or WrittenRole.MemberDeclaration or WrittenRole.FunctionPath
            or WrittenRole.TableKey or WrittenRole.StructField or WrittenRole.Label
            || occurrence.Written is { Role: WrittenRole.MemberAccess, Owner: DotAccessExpr access } && occurrence.IsAssigned(access);
    }

    /// <summary>Whether <paramref name="occurrence"/> declares a name whose value comes from outside the program.</summary>
    internal static bool IsDeclared(Occurrence occurrence)
    {
        return occurrence.Written.Role switch
        {
            WrittenRole.Declaration or WrittenRole.FunctionPath => occurrence.Written.Owner is DeclareFunctionDecl or DeclareVariableDecl or ClassDecl { IsDeclare: true } or EnumDecl { IsDeclare: true },
            WrittenRole.MemberDeclaration => occurrence.Written.Owner is ClassDecl { IsDeclare: true } or EnumDecl { IsDeclare: true } or InterfaceDecl { IsDeclare: true } or ExtendDecl { IsDeclare: true },
            _ => false,
        };
    }

    private bool IsImplemented(Occurrence occurrence)
    {
        return _index.IsGlobal(occurrence) && occurrence.Written.Owner is FunctionDecl;
    }

    private static bool IsExported(Occurrence occurrence)
    {
        return occurrence.Written.Role == WrittenRole.Declaration
            && occurrence.File.Hir.Body.OfType<ExportStmt>().Any(export => ReferenceEquals(export.Declaration, occurrence.Written.Owner));
    }

    /// <summary>Whether <paramref name="occurrence"/> is a field of the arguments an annotation file gives to its <c>apply</c>.</summary>
    private static bool IsAnnotationParameter(Occurrence occurrence)
    {
        return occurrence.Written.Role == WrittenRole.StructField
            && AnnotationMeta.ApplyParameters(occurrence.File.Hir.Body)?.ElementAtOrDefault(1)?.TypeAnnotation is { } arguments && ReferenceEquals(occurrence.Written.Owner, arguments);
    }

    /// <summary>Whether <paramref name="occurrence"/> is a key of a table its file exports, as those describing the parameters of an annotation are.</summary>
    private static bool IsInExportedTable(Occurrence occurrence)
    {
        return occurrence.Written.Owner is TableConstructorExpr table
            && occurrence.File.Hir.Body.OfType<ExportStmt>().Where(export => export.Declaration is LocalDecl).Any(export => NodeTree.Index(export.Declaration).ContainsKey(table.ID));
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();
}
