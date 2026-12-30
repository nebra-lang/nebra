using Antlr4.Runtime;
using Nebra.Diagnostics;

namespace Nebra.Syntax;

/// <summary>
/// Reports what the lexer and the parser cannot read, in the words of <see cref="SyntaxMistake"/>.
/// Errors that only follow from an earlier one are left out. Without a bag the errors are only counted.
/// </summary>
internal sealed class SyntaxErrorListener(DiagnosticsBag? diagnostics, string? filename) : BaseErrorListener, IAntlrErrorListener<int>, IUnclosedTextListener
{
    private readonly SortedSet<int> _settledLines = [];
    private readonly List<Diagnostic> _settled = [];
    private int _lastLine;
    private IToken? _lastMistaken;
    private int _lastRead = -1;
    private (int End, int Count)? _arguments;
    private bool _isInsideUnclosed;
    private ParserRuleContext? _lastImport;

    /// <summary>The number of errors found so far, including the ones not reported.</summary>
    public int Count { get; private set; }

    /// <summary>Whether every character of the text belongs to a token.</summary>
    public bool IsReadable { get; private set; } = true;

    /// <summary>The first mistake that can be corrected, and the token it was found at.</summary>
    public (Action<IList<IToken>> Correction, IToken Token)? Correctable { get; private set; }

    /// <summary>What the errors are reported to.</summary>
    public DiagnosticsBag? Diagnostics => diagnostics;

    /// <summary>The bracket after which the text ends, if it does not end with the file.</summary>
    public string? End { get; init; }

    /// <summary>The line of the brace that opens the text, if it is code inside of a string.</summary>
    public int? OpeningLine { get; init; }

    /// <summary>Reports a character no token starts with.</summary>
    public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line, int charPositionInLine,
        string msg, RecognitionException e)
    {
        Count++;
        IsReadable = false;
        _lastLine = line;
        var character = ((NebraLexer)recognizer).UnexpectedCharacter;
        diagnostics?.Report(new TextSpan(filename, line, charPositionInLine + 1, line, charPositionInLine + 1 + character.Length), DiagnosticCode.ErrLexerUndefinedToken, character);
    }

    public override void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine,
        string msg, RecognitionException e)
    {
        Count++;
        if (_arguments is var (end, count) && offendingSymbol.TokenIndex > end && Count > count + 1) return;

        var import = SyntaxMistake.ImportAround(((Parser)recognizer).Context);
        var isConsequence = IsConsequence((Parser)recognizer, offendingSymbol) || (import != null && import == _lastImport);
        if (isConsequence && _settledLines.Count == 0) return;
        if (IsAmongArguments((NebraParser)recognizer, offendingSymbol)) return;

        PassOver(offendingSymbol);
        if (SyntaxMistake.BracketAround((Parser)recognizer) is { } bracket) _lastRead = Math.Max(_lastRead, SyntaxMistake.IndexOfClosing((Parser)recognizer, bracket));
        var mistake = SyntaxMistake.Find((Parser)recognizer, offendingSymbol, e, msg, End);
        if (isConsequence && mistake.Correction == null) return;

        _lastImport = import;
        var token = mistake.Token ?? offendingSymbol;
        _lastLine = mistake.IsPassed ? token.Line : line;
        if (token == _lastMistaken) return;

        _lastMistaken = token;
        var span = token.Type == TokenConstants.EOF
            ? new TextSpan(filename, token.Line, token.Column + 1, token.Line, token.Column + 2)
            : TextSpan.Of(token, filename);
        string[]? notes = OpeningLine < token.Line ? [$"the `{{` in line {OpeningLine} opens this code; a brace that belongs to the text is written `\\{{`"] : null;
        diagnostics?.ReportWithHelp(span, mistake.Code, mistake.Help, notes, mistake.Message);
        if (mistake.Correction != null) Correctable ??= (mistake.Correction, token);
    }

    /// <summary>
    /// Tells that arguments are read on their own now, which end at the token <paramref name="end"/>, or nobody knows where
    /// if that is -1. Behind their end only the first error counts, as the rest is code the parser reads again.
    /// </summary>
    public void BeginArguments(int end) => _arguments = (end, Count);

    /// <summary>
    /// Takes note that the parser gave up a statement at <paramref name="token"/> without a word, as an error before it
    /// may be the reason. What it says about the code up to there is left out too.
    /// </summary>
    public void PassOver(IToken token) => _lastRead = Math.Max(_lastRead, token.TokenIndex);

    /// <summary>
    /// Whether the mistake is one among the arguments, or type arguments, that open at <paramref name="token"/>. They are
    /// read on their own then, so the errors in them are reported, and what the parser says up to their end follows from these.
    /// </summary>
    private bool IsAmongArguments(NebraParser parser, IToken token)
    {
        if (!SyntaxMistake.OpensArguments(parser, token)) return false;

        var (count, around) = (Count, _arguments);
        var last = parser.ReadArguments(token, this);
        _arguments = around;
        if (Count == count) return false;

        _lastRead = Math.Max(SyntaxMistake.IndexOfClosing(parser, last), Math.Max(_lastRead, _lastMistaken?.TokenIndex ?? -1));
        return true;
    }

    /// <summary>
    /// A listener for the same text with the mistake at <paramref name="token"/> corrected. It has
    /// reported that one already, and what only follows from it stays left out.
    /// </summary>
    public SyntaxErrorListener Behind(IToken token)
    {
        var next = new SyntaxErrorListener(new DiagnosticsBag(), filename);
        next._settled.AddRange(_settled);
        next._settled.AddRange(diagnostics?.Diagnostics.Where(diagnostic => diagnostic.Span.StartLn == token.Line && diagnostic.Span.StartCol == token.Column + 1) ?? []);
        next._settledLines.UnionWith(_settledLines);
        next._settledLines.Add(token.Line);
        foreach (var diagnostic in next._settled) next.Diagnostics?.Add(diagnostic);
        return next;
    }

    /// <inheritdoc />
    public void ReportUnclosed(string what, int line, int column, int length)
    {
        Count++;
        IsReadable = false;
        _lastLine = line;
        _isInsideUnclosed = true;
        diagnostics?.Report(new TextSpan(filename, line, column + 1, line, column + 1 + length), DiagnosticCode.ErrUnclosedText, what);
    }

    /// <summary>
    /// Whether the parser stumbles at <paramref name="token"/> because of the error before: in the
    /// same line, among the code it had looked at by then, at the token right behind it that starts the next line, at a closing keyword or
    /// bracket whose opening it gave up, unless the code in front of that breaks off, at a field of a class it gave up, or at the first token after an unclosed string, which took
    /// the code up to there along. An import has at most one error, as the parser looks for the rest
    /// of a broken one in the lines below.
    /// </summary>
    private bool IsConsequence(Parser parser, IToken token)
    {
        if (token.TokenIndex <= _lastRead || _lastMistaken != null && SyntaxMistake.IsFieldAmongStatements(parser, token)) return true;
        if (token.Line < _lastLine) return false;

        _lastLine = Math.Max(_lastLine, _settledLines.LastOrDefault(line => line <= token.Line));
        if (_lastLine == 0) return false;

        var isAfterUnclosed = _isInsideUnclosed;
        _isInsideUnclosed = false;
        var previous = SyntaxMistake.PreviousToken(parser, token);
        if (previous?.Line == _lastLine)
        {
            PassOver(token);
            return true;
        }

        return isAfterUnclosed || token.Line == _lastLine
            || !SyntaxMistake.NeedsValue(previous) && token.Type is TokenConstants.EOF or NebraParser.END or NebraParser.ELSE or NebraParser.ELSEIF or NebraParser.UNTIL
                or NebraParser.RPAREN or NebraParser.RBRACE or NebraParser.RBRACK;
    }
}
