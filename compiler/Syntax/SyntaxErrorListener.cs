using Antlr4.Runtime;
using Antlr4.Runtime.Misc;
using Nebra.Diagnostics;

namespace Nebra.Syntax;

/// <summary>
/// Reports what the lexer and the parser cannot read, in the words of <see cref="SyntaxMistake"/>.
/// Errors that only follow from an earlier one are left out. Without a bag the errors are only counted.
/// </summary>
internal sealed class SyntaxErrorListener(DiagnosticsBag? diagnostics, string? filename) : BaseErrorListener, IAntlrErrorListener<int>
{
    private int _lastLine;
    private bool _isInsideUnclosed;

    /// <summary>The number of errors found so far, including the ones not reported.</summary>
    public int Count { get; private set; }

    /// <summary>The bracket after which the text ends, if it does not end with the file.</summary>
    public string? End { get; init; }

    /// <summary>Reports a character no token starts with.</summary>
    public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line, int charPositionInLine,
        string msg, RecognitionException e)
    {
        Count++;
        _lastLine = line;
        var input = (ICharStream)recognizer.InputStream;
        var character = input.GetText(new Interval(input.Index, input.Index));
        diagnostics?.Report(new TextSpan(filename, line, charPositionInLine + 1, line, charPositionInLine + 2), DiagnosticCode.ErrLexerUndefinedToken, character);
    }

    public override void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine,
        string msg, RecognitionException e)
    {
        Count++;
        if (IsConsequence(offendingSymbol)) return;

        _lastLine = line;
        var mistake = SyntaxMistake.Find((Parser)recognizer, offendingSymbol, e, msg, End);
        var token = mistake.Token ?? offendingSymbol;
        var length = token.Type == TokenConstants.EOF ? 1 : Math.Max(token.Text.Length, 1);
        var span = new TextSpan(filename, token.Line, token.Column + 1, token.Line, token.Column + 1 + length);
        diagnostics?.ReportWithHelp(span, mistake.Code, mistake.Help, null, mistake.Message);
    }

    /// <summary>
    /// Reports a string or comment without an end at its opening, which is <paramref name="length"/>
    /// characters long.
    /// </summary>
    public void ReportUnclosed(string what, int line, int column, int length)
    {
        Count++;
        _lastLine = line;
        _isInsideUnclosed = true;
        diagnostics?.Report(new TextSpan(filename, line, column + 1, line, column + 1 + length), DiagnosticCode.ErrUnclosedText, what);
    }

    /// <summary>
    /// Whether the parser stumbles at <paramref name="token"/> because of the error before: in the
    /// same line, at a closing keyword or bracket whose opening it gave up, or at the first token
    /// after an unclosed string, which took the code up to there along.
    /// </summary>
    private bool IsConsequence(IToken token)
    {
        if (_lastLine == 0 || token.Line < _lastLine) return false;

        var isAfterUnclosed = _isInsideUnclosed;
        _isInsideUnclosed = false;
        return isAfterUnclosed || token.Line == _lastLine
            || token.Type is TokenConstants.EOF or NebraParser.END or NebraParser.ELSE or NebraParser.ELSEIF or NebraParser.UNTIL
                or NebraParser.RPAREN or NebraParser.RBRACE or NebraParser.RBRACK;
    }
}
