using Antlr4.Runtime;
using Nebra.Compiler;
using Nebra.Diagnostics;
using Nebra.Syntax;

/// <summary>
/// The tokens whose end depends on what they contain. Their rules match only the opening and call
/// one of these methods, which reads up to the end. Also counts the open brackets, because the
/// parser looks ahead over all of them at each one, before it opens any rule.
/// </summary>
public partial class NebraLexer
{
    private string? _source;
    private int _openBrackets;

    private string Source => _source ??= InputStream.ToString()!;

    private int Position => InputStream.Index;

    public override void Emit(IToken token)
    {
        if (token.Type is LPAREN or LBRACE or LBRACK) _openBrackets++;
        else if (token.Type is RPAREN or RBRACE or RBRACK) _openBrackets = Math.Max(_openBrackets - 1, 0);

        if (_openBrackets > DeepStack.MaxOpenBrackets) throw new NestingException(TextSpan.Of(token, null));
        base.Emit(token);
    }

    private void ReadString(char quote)
    {
        MoveTo(TextScanner.EndOfString(Source, Position, quote, out var isClosed));
        if (!isClosed) ReportUnclosed("string", Position - TokenStartCharIndex);
    }

    private void ReadLongString() => ReadLongBracket("long string", 0);

    private void ReadLongComment() => ReadLongBracket("comment", 2);

    private void ReadLongBracket(string what, int prefixLength)
    {
        var openingLength = Position - TokenStartCharIndex;
        MoveTo(TextScanner.EndOfLongBracket(Source, Position, openingLength - prefixLength - 2, out var isClosed));
        if (!isClosed) ReportUnclosed(what, openingLength);
    }

    private void ReadInterpolatedString()
    {
        MoveTo(TextScanner.EndOfInterpolatedString(Source, Position, out var isClosed));
        if (!isClosed) ReportUnclosed("interpolated string", 1);
    }

    private void ReadLineComment() => MoveTo(TextScanner.EndOfLine(Source, Position));

    /// <summary>
    /// Whether the dot just read ends a number such as <c>5.</c>. In <c>1..3</c> it starts an
    /// operator and in <c>1.hour</c> it is followed by a member.
    /// </summary>
    private bool IsNumberDot()
    {
        var next = (char)InputStream.LA(1);
        return next != '.' && next != '_' && !char.IsAsciiLetter(next);
    }

    private void MoveTo(int end)
    {
        while (Position < end) Interpreter.Consume((ICharStream)InputStream);
    }

    private void ReportUnclosed(string what, int length)
    {
        foreach (var listener in ErrorListeners.OfType<IUnclosedTextListener>())
            listener.ReportUnclosed(what, TokenStartLine, TokenStartColumn, length);
    }
}
