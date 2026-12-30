using System.Text.RegularExpressions;
using Nebra.Compiler;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// The declarations of a program in its own texts. <c>reflect</c> finds them under ids such as
/// <c>main::Weapon</c>, made of the module and the name, so a text that is such an id names the
/// declaration as well as any other mention of it. A program that does not use <c>reflect</c> has none.
/// </summary>
internal sealed partial class ReflectionNames
{
    private const string Separator = "::";

    private readonly WorkspaceSnapshot _snapshot;
    private readonly Dictionary<string, ReflectionEntry> _entries;

    public ReflectionNames(WorkspaceSnapshot snapshot)
    {
        _snapshot = snapshot;
        _entries = ReflectionUse.IsPossible(snapshot) && UsesLibrary() ? snapshot.Reflection.Entries.ToDictionary(entry => entry.Id) : [];
    }

    /// <summary>The names in the ids <paramref name="file"/> writes, each owned by the text around it.</summary>
    public IEnumerable<WrittenName> In(AnalysisResult file)
    {
        if (_entries.Count == 0) return [];

        return TextsIn(file).Where(text => _entries.ContainsKey(text.Value))
            .Select(text => new WrittenName(new NameRef(_entries[text.Value].Name, PlaceOfName(file, text)), WrittenRole.ReflectionId, text));
    }

    /// <summary>What the id <paramref name="text"/> names.</summary>
    public NameTarget? TargetOf(StringLiteralExpr text)
    {
        if (!_entries.TryGetValue(text.Value, out var entry)) return null;

        var symbol = _snapshot.Names.DeclaredSymbol(entry.Declaration, entry.Name);
        return symbol == SymID.Invalid ? null : new SymbolTarget(symbol);
    }

    /// <summary>
    /// An expression that puts the id of one of <paramref name="targets"/> together, as
    /// <c>"main::" .. name</c> may, or null when there is none that can be told from its text.
    /// </summary>
    public Expr? PutsTogether(IReadOnlySet<NameTarget> targets)
    {
        var ids = _entries.Values
            .Where(entry => entry.Recorded && targets.Contains(new SymbolTarget(_snapshot.Names.DeclaredSymbol(entry.Declaration, entry.Name))))
            .Select(entry => entry.Id).ToList();
        if (ids.Count == 0) return null;

        foreach (var file in _snapshot.ProjectResults())
        {
            var nodes = NodeTree.Index(file.Hir).Values;
            var arguments = nodes.OfType<FunctionCallExpr>().Where(IsLookup).Select(call => call.Arguments[0]).ToHashSet<Expr>(ReferenceEqualityComparer.Instance);
            foreach (var expression in nodes.OfType<Expr>())
            {
                if (ShapeOf(expression) is not { } shape || !arguments.Contains(expression) && !shape.Contains(Separator, StringComparison.Ordinal)) continue;
                if (ids.Any(id => Regex.IsMatch(id, $"^{shape}$", RegexOptions.Singleline))) return expression;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the program looks at the names of the kind of declaration <paramref name="target"/>
    /// is, such as those of the fields a class lists.
    /// </summary>
    public bool ReadsNameOf(NameTarget target)
    {
        if (_entries.Count == 0) return false;

        return target switch
        {
            SymbolTarget symbol when _snapshot.TryGetSymbol(symbol.Symbol, out var declared) =>
                _snapshot.TryGetNode(declared.DeclaringNode, out var node, out _) && node is Parameter ? Mentions("params")
                    : _entries.Values.FirstOrDefault(entry => entry.Declaration.ID == declared.DeclaringNode && entry.Name == declared.Name) is { } entry
                        && (entry.Kind is not ("function" or "variable") || ReflectionUse.ListsDeclarations(_snapshot)),
            MemberTarget { Owner: ClassType or InterfaceType } member => IsRecorded(member) && (Mentions("fields") || Mentions("methods")),
            MemberTarget { Owner: EnumType } member => IsRecorded(member) && Mentions("members"),
            _ => false,
        };
    }

    private bool IsRecorded(MemberTarget member) => _snapshot.Names.DeclarationOf(member.Owner) is { } declaration && _entries.Values.Any(entry => entry.Recorded && ReferenceEquals(entry.Declaration, declaration));

    private bool Mentions(string word) => _snapshot.SourceResults().Any(file => Regex.IsMatch(file.SourceText, $@"\b{word}\b"));

    private bool UsesLibrary() => _snapshot.ProjectResults().SelectMany(file => NodeTree.Index(file.Hir).Values).OfType<NameExpr>().Any(IsLibrary);

    /// <summary>Whether <paramref name="name"/> is the library <c>reflect</c> and not something the program calls the same.</summary>
    private bool IsLibrary(NameExpr name) => name.Name.Name == "reflect" && _snapshot.TryGetSymbol(name.Name.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.External);

    private bool IsLookup(FunctionCallExpr call)
    {
        return call is { Callee: DotAccessExpr { Object: NameExpr library, FieldName.Name: var method }, Arguments.Count: > 0 } && ReflectionInfo.IdMethods.Contains(method) && IsLibrary(library);
    }

    /// <summary>
    /// What the text <paramref name="expression"/> puts together looks like, as a regular expression
    /// that lets anything stand for the parts known only at runtime; null when it is no such text.
    /// </summary>
    private string? ShapeOf(Expr expression)
    {
        const string anything = ".*";
        return expression switch
        {
            BinaryExpr { Op: BinaryOp.Concat, IsRange: false } joined => PartOf(joined.Left) + PartOf(joined.Right),
            InterpolatedStringExpr interpolated => string.Concat(interpolated.Parts.Select(part => part switch
            {
                InterpTextPart text => Regex.Escape(text.Text),
                InterpExprPart inserted => PartOf(inserted.Expression),
                _ => anything,
            })),
            MethodCallExpr { MethodName.Name: "format" } call => Filled(call.Object),
            FunctionCallExpr { Callee: DotAccessExpr { Object: NameExpr { Name.Name: "string" }, FieldName.Name: "format" }, Arguments: [var format, ..] } => Filled(format),
            FunctionCallExpr { Callee: DotAccessExpr { Object: NameExpr { Name.Name: "table" }, FieldName.Name: "concat" }, Arguments: [_, var separator, ..] } => anything + PartOf(separator) + anything,
            _ => null,
        };

        string PartOf(Expr part) => TextOf(part) is { } text ? Regex.Escape(text) : ShapeOf(part is ParenExpr paren ? paren.Inner : part) ?? anything;

        string? Filled(Expr format) => TextOf(format) is { } text ? string.Join(anything, Placeholder().Split(text).Select(Regex.Escape)) : null;
    }

    /// <summary>The text <paramref name="expression"/> always is: one written in place, or the one a local starts out with and keeps.</summary>
    private string? TextOf(Expr expression)
    {
        switch (expression)
        {
            case StringLiteralExpr text:
                return text.Value;
            case ParenExpr paren:
                return TextOf(paren.Inner);
            case NameExpr name when _snapshot.TryGetSymbol(_snapshot.Origin(name.Name.Sym), out var symbol) && _snapshot.TryGetNode(symbol.DeclaringNode, out var node, out _) && node is LocalDecl local:
                var position = local.Variables.FindIndex(variable => variable.Name.Name == symbol.Name);
                return position >= 0 && position < local.Values.Count && local.Values[position] is StringLiteralExpr value && !IsAssigned(symbol.ID) ? value.Value : null;
            default:
                return null;
        }
    }

    private bool IsAssigned(SymID variable)
    {
        return _snapshot.ProjectResults().SelectMany(file => file.AssignedExpressions).Any(target => target is NameExpr name && _snapshot.Origin(name.Name.Sym) == variable);
    }

    /// <summary>Every text of <paramref name="file"/>, those given to annotations included.</summary>
    private static IEnumerable<StringLiteralExpr> TextsIn(AnalysisResult file)
    {
        var arguments = NameWalker.In(file.Hir).Select(written => written.Owner).OfType<Annotation>().Distinct()
            .SelectMany(annotation => annotation.Args).SelectMany(argument => NodeFinder.Subtree(argument.Value));
        return NodeTree.Index(file.Hir).Values.Concat(arguments).OfType<StringLiteralExpr>();
    }

    /// <summary>The place of the name at the end of the id <paramref name="text"/>, or all of the text where it is not written plainly.</summary>
    private static TextSpan PlaceOfName(AnalysisResult file, StringLiteralExpr text)
    {
        var start = text.Span.StartLn == text.Span.EndLn ? file.TextAt(text.Span).IndexOf(text.Value, StringComparison.Ordinal) : -1;
        if (start < 0) return text.Span;

        var nameLength = text.Value.Length - text.Value.LastIndexOf(Separator, StringComparison.Ordinal) - Separator.Length;
        var end = text.Span.StartCol + start + text.Value.Length;
        return new TextSpan(text.Span.File, text.Span.StartLn, end - nameLength, text.Span.EndLn, end);
    }

    [GeneratedRegex("%[-+ #0-9.]*[a-zA-Z]")]
    private static partial Regex Placeholder();
}
