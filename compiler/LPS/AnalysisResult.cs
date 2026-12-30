using Antlr4.Runtime;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.LPS;

public sealed record ImportedDecl(string FilePath, TextSpan Span, Node DeclNode);

/// <summary>
/// One file as seen through a <see cref="WorkspaceSnapshot"/>. Everything it exposes - symbols,
/// types, node and file maps - belongs to that snapshot, so features that reach across files
/// through <see cref="Snapshot"/> always see the same state of the workspace.
/// </summary>
public sealed class AnalysisResult
{
    private CommonTokenStream? _tokenStream;
    private string[]? _lines;
    private HashSet<Expr>? _assigned;
    private WrittenName? _placeholder;

    public required string Uri { get; init; }
    public required string FilePath { get; init; }
    public required string SourceText { get; init; }
    public required PreparsedFile File { get; init; }
    public required PackageContext Package { get; init; }
    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }
    public required IReadOnlyDictionary<NodeID, Node> NodeRegistry { get; init; }
    public required IReadOnlyDictionary<NodeID, string> FileMap { get; init; }
    public required WorkspaceSnapshot Snapshot { get; init; }

    public Dictionary<SymID, ImportedDecl> ImportedDeclarations { get; init; } = new();

    /// <summary>The lexed tokens of <see cref="SourceText"/>, produced on first use.</summary>
    public CommonTokenStream TokenStream => _tokenStream ??= Lex(SourceText);

    public IRScript Hir => File.Hir;
    public SymbolArena Syms => Package.Syms;
    public ScopeGraph Scopes => Package.Scopes;
    public TypeTable Types => Package.Types;

    /// <summary>
    /// Whether the text does not parse. The tree misses parts of the program then, or takes one thing
    /// for another, so it does not tell what can be left out or changed.
    /// </summary>
    public bool HasSyntaxErrors => Diagnostics.Any(diagnostic => diagnostic is { Category: DiagnosticCategory.Syntax, Level: DiagnosticLevel.Error });

    /// <summary>The name <see cref="CodeAtCursor"/> wrote at the cursor, or null when it is not in the program.</summary>
    public WrittenName? Placeholder => _placeholder ??= NameWalker.In(Hir)
        .Where(written => written.Name.Name == CodeAtCursor.Placeholder)
        .Select(written => (WrittenName?)written)
        .FirstOrDefault();

    /// <summary>
    /// The symbols the names written at <paramref name="node"/> can stand for, one for each name,
    /// those of the inner scopes first.
    /// </summary>
    public List<Symbol> VisibleAt(NodeID node)
    {
        var scope = Scopes.EnclosingScope(node, out var enclosing) ? enclosing : Package.Root;
        var names = Syms.Visible.ToLookup(entry => entry.Value.Owner, entry => entry.Value.Name);
        var visible = new List<string>();
        while (scope != ScopeID.Invalid)
        {
            visible.AddRange(names[scope]);
            Scopes.ParentScope(scope, out scope);
        }

        if (Scopes.Library is { } library) visible.AddRange(names[library.Root]);

        var symbols = new List<Symbol>();
        foreach (var name in visible.Distinct(StringComparer.Ordinal))
        {
            if (Scopes.LookupAt(node, name, Syms) is [var id, ..] && Syms.GetByID(id, out var symbol)) symbols.Add(symbol);
        }

        return symbols;
    }

    /// <summary>The expressions assignments of this file write to.</summary>
    public IReadOnlySet<Expr> AssignedExpressions => _assigned ??= NodeTree.Index(Hir).Values.OfType<AssignStmt>()
        .SelectMany(assignment => assignment.Targets)
        .ToHashSet<Expr>(ReferenceEqualityComparer.Instance);

    /// <summary>The source text <paramref name="span"/> covers, or an empty one when the span does not lie on one line of it.</summary>
    public string TextAt(TextSpan span)
    {
        if (span.StartLn != span.EndLn || span.StartLn < 1 || span.StartLn > Lines.Length) return "";

        var line = Lines[span.StartLn - 1];
        return span.StartCol < 1 || span.EndCol < span.StartCol || span.EndCol - 1 > line.Length ? "" : line[(span.StartCol - 1)..(span.EndCol - 1)];
    }

    private string[] Lines => _lines ??= SourceText.Split('\n');

    private static CommonTokenStream Lex(string text)
    {
        var lexer = new NebraLexer(new AntlrInputStream(text));
        lexer.RemoveErrorListeners();
        var stream = new CommonTokenStream(lexer);
        stream.Fill();
        return stream;
    }
}
