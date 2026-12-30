using System.Runtime.CompilerServices;
using Nebra.Compiler.Codegen;
using Nebra.Diagnostics;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nebra.LPS;

/// <summary>
/// What the refactorings look up about a file, with every place given as an offset into its text.
/// Editors ask for them with every move of the cursor, so it is kept as long as the file stays as it is.
/// </summary>
public sealed class RefactoringContext
{
    private static readonly ConditionalWeakTable<AnalysisResult, RefactoringContext> Contexts = new();

    private readonly Lazy<List<int>> _lines;
    private readonly Lazy<List<SourceToken>> _tokens;
    private readonly Lazy<IReadOnlyList<NameOccurrence>> _names;
    private readonly Lazy<List<Node>> _nodes;
    private readonly Lazy<List<List<Stmt>>> _blocks;
    private readonly Lazy<VariableUsage> _usage;
    private readonly Lazy<EvaluationOrder> _order;

    private RefactoringContext(AnalysisResult result)
    {
        Result = result;
        _lines = new(() => LineStarts(result.SourceText));
        _tokens = new(() => SourceTokens.Of(result));
        _names = new(() => NameOccurrences.Of(result).All);
        _nodes = new(() => NodeTree.Index(result.Hir).Values.ToList());
        _blocks = new(() => StatementLists.All(result.Hir).ToList());
        _usage = new(() => new VariableUsage(result.Package, result.Hir));
        _order = new(() => new EvaluationOrder(result));
    }

    public static RefactoringContext Of(AnalysisResult result) => Contexts.GetValue(result, key => new RefactoringContext(key));

    public AnalysisResult Result { get; }

    public string Text => Result.SourceText;

    /// <summary>The tokens in the order they are written, comments included.</summary>
    public List<SourceToken> Tokens => _tokens.Value;

    public IReadOnlyList<NameOccurrence> Names => _names.Value;

    public List<Node> Nodes => _nodes.Value;

    /// <summary>The blocks of statements, the top level first.</summary>
    public List<List<Stmt>> Blocks => _blocks.Value;

    public VariableUsage Usage => _usage.Value;

    public EvaluationOrder Order => _order.Value;

    public int Start(Node node) => Start(node.Span);

    public int End(Node node) => End(node.Span);

    public int Start(TextSpan span) => Offset(span.StartLn, span.StartCol);

    public int End(TextSpan span) => Offset(span.EndLn, span.EndCol);

    public int Offset(Position position) => Offset(position.Line + 1, position.Character + 1);

    private int Offset(int line, int column)
    {
        return line > _lines.Value.Count ? Text.Length : Math.Min(_lines.Value[line - 1] + column - 1, Text.Length);
    }

    private static List<int> LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var end = text.IndexOf('\n'); end >= 0; end = text.IndexOf('\n', end + 1)) starts.Add(end + 1);
        return starts;
    }

    /// <summary>The offsets of <paramref name="selection"/> without the whitespace at its ends.</summary>
    public (int Start, int End) Trimmed(Range selection)
    {
        var (start, end) = (Offset(selection.Start), Offset(selection.End));
        while (start < end && char.IsWhiteSpace(Text[start])) start++;
        while (end > start && char.IsWhiteSpace(Text[end - 1])) end--;
        return (start, end);
    }

    /// <summary>The names written between two offsets.</summary>
    public IEnumerable<NameOccurrence> NamesIn(int start, int end)
    {
        return Names.Where(name => name.Token.Start >= start && name.Token.Start < end);
    }

    /// <summary>The first token of code at or after <paramref name="offset"/>, past the <c>;</c> of the statement before it.</summary>
    public SourceToken? NextCode(int offset)
    {
        return Tokens.FirstOrDefault(token => token.Start >= offset && !token.IsComment && token.Type != NebraLexer.SEMI);
    }

    /// <summary>
    /// Whether a statement starting with the token at <paramref name="offset"/> would be read as
    /// the rest of the statement in front of it, as <c>(f or g)()</c> after <c>x = y</c> is.
    /// </summary>
    public bool ContinuesStatement(int offset)
    {
        return NextCode(offset)?.Type is NebraLexer.LPAREN or NebraLexer.INC or NebraLexer.DEC;
    }

    /// <summary>Whether nothing but whitespace and <c>;</c> stands on the lines around the text between two offsets.</summary>
    public bool OwnsLines(int start, int end)
    {
        return IsBlank(SourceText.LineStart(Text, start), start) && IsBlank(end, SourceText.LineEnd(Text, end));
    }

    /// <summary>Whether <paramref name="offset"/> is the first place of its line that is not whitespace.</summary>
    public bool StartsLine(int offset) => string.IsNullOrWhiteSpace(Text[SourceText.LineStart(Text, offset)..offset]);

    private bool IsBlank(int start, int end) => Text[start..end].All(character => char.IsWhiteSpace(character) || character == ';');

    /// <summary>
    /// The start of the line where something new goes in front of the statement at
    /// <paramref name="offset"/>: above the documentation comment that belongs to the statement.
    /// </summary>
    public int LineAbove(int offset)
    {
        var line = SourceText.LineStart(Text, offset);
        while (line > 0)
        {
            var previous = SourceText.LineStart(Text, line - 1);
            if (!Text[previous..line].TrimStart().StartsWith("---", StringComparison.Ordinal)) break;
            line = previous;
        }

        return line;
    }

    /// <summary>
    /// Whether the names of the file are read the way the program does. They are not when one is
    /// taken for a local declared further down, where the program sees something else.
    /// </summary>
    public bool ReadsNamesCorrectly()
    {
        var declaredAt = Nodes.OfType<LocalDecl>()
            .SelectMany(local => local.Variables.Select(variable => (variable.Name, End: End(local))))
            .Where(variable => variable.Name.Sym != SymID.Invalid)
            .DistinctBy(variable => variable.Name.Sym)
            .ToDictionary(variable => variable.Name.Sym, variable => (Start: Start(variable.Name.Span), variable.End));
        return Names.Where(name => name.IsReference)
            .All(name => !declaredAt.TryGetValue(name.Symbol, out var place) || name.Token.Start == place.Start || name.Token.Start >= place.End);
    }

    /// <summary>Whether a local can appear in or disappear from <paramref name="block"/> without the program seeing it as a declaration.</summary>
    public bool CanChangeLocalsOf(List<Stmt> block) => block != Blocks[0] || !ReflectionUse.ListsDeclarations(Result);

    /// <summary>A name built from <paramref name="stem"/> that is written nowhere in the file yet.</summary>
    public string UniqueName(string stem)
    {
        var taken = Names.Select(name => name.Name).ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(stem)) return stem;

        var suffix = 2;
        while (taken.Contains(stem + suffix)) suffix++;
        return stem + suffix;
    }
}
