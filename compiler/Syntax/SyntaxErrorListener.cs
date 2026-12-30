using Antlr4.Runtime;
using Nebra.Diagnostics;

namespace Nebra.Syntax;

/// <summary>
/// Reports what the lexer and the parser cannot read, in the words of <see cref="SyntaxMistake"/>.
/// Errors that only follow from an earlier one are left out. Without a bag the errors are only counted.
/// </summary>
internal sealed class SyntaxErrorListener(DiagnosticsBag? diagnostics, string? filename) : BaseErrorListener, IAntlrErrorListener<int>, IUnclosedTextListener
{
    private int _lastLine;
    private IToken? _lastMistaken;
    private bool _isInsideUnclosed;
    private ParserRuleContext? _lastImport;

    /// <summary>The number of errors found so far, including the ones not reported.</summary>
    public int Count { get; private set; }

    /// <summary>The bracket after which the text ends, if it does not end with the file.</summary>
    public string? End { get; init; }

    /// <summary>The line of the brace that opens the text, if it is code inside of a string.</summary>
    public int? OpeningLine { get; init; }

    /// <summary>Reports a character no token starts with.</summary>
    public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line, int charPositionInLine,
        string msg, RecognitionException e)
    {
        Count++;
        _lastLine = line;
        var character = ((NebraLexer)recognizer).UnexpectedCharacter;
        diagnostics?.Report(new TextSpan(filename, line, charPositionInLine + 1, line, charPositionInLine + 1 + character.Length), DiagnosticCode.ErrLexerUndefinedToken, character);
    }

    public override void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine,
        string msg, RecognitionException e)
    {
        Count++;
        var import = SyntaxMistake.ImportAround(((Parser)recognizer).Context);
        if (IsConsequence((Parser)recognizer, offendingSymbol) || (import != null && import == _lastImport)) return;

        _lastImport = import;
        _lastLine = line;
        var mistake = SyntaxMistake.Find((Parser)recognizer, offendingSymbol, e, msg, End);
        var token = mistake.Token ?? offendingSymbol;
        if (token == _lastMistaken) return;

        _lastMistaken = token;
        var length = token.Type == TokenConstants.EOF ? 1 : Math.Max(token.Text.Length, 1);
        var span = new TextSpan(filename, token.Line, token.Column + 1, token.Line, token.Column + 1 + length);
        string[]? notes = OpeningLine < token.Line ? [$"the `{{` in line {OpeningLine} opens this code; a brace that belongs to the text is written `\\{{`"] : null;
        diagnostics?.ReportWithHelp(span, mistake.Code, mistake.Help, notes, mistake.Message);
    }

    /// <inheritdoc />
    public void ReportUnclosed(string what, int line, int column, int length)
    {
        Count++;
        _lastLine = line;
        _isInsideUnclosed = true;
        diagnostics?.Report(new TextSpan(filename, line, column + 1, line, column + 1 + length), DiagnosticCode.ErrUnclosedText, what);
    }

    /// <summary>
    /// Whether the parser stumbles at <paramref name="token"/> because of the error before: in the
    /// same line, at the token right behind it that starts the next one, at a closing keyword or
    /// bracket whose opening it gave up, or at the first token after an unclosed string, which took
    /// the code up to there along. An import has at most one error, as the parser looks for the rest
    /// of a broken one in the lines below.
    /// </summary>
    private bool IsConsequence(Parser parser, IToken token)
    {
        if (_lastLine == 0 || token.Line < _lastLine) return false;

        var isAfterUnclosed = _isInsideUnclosed;
        _isInsideUnclosed = false;
        if (SyntaxMistake.PreviousToken(parser, token)?.Line == _lastLine)
        {
            _lastLine = token.Line;
            return true;
        }

        return isAfterUnclosed || token.Line == _lastLine
            || token.Type is TokenConstants.EOF or NebraParser.END or NebraParser.ELSE or NebraParser.ELSEIF or NebraParser.UNTIL
                or NebraParser.RPAREN or NebraParser.RBRACE or NebraParser.RBRACK;
    }
}
