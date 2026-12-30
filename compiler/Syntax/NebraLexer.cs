using Antlr4.Runtime;
using Nebra.Syntax;

/// <summary>
/// The tokens whose end depends on what they contain. Their rules match only the opening and call
/// one of these methods, which reads up to the end.
/// </summary>
public partial class NebraLexer
{
    private string? _source;

    private string Source => _source ??= InputStream.ToString()!;

    private int Position => InputStream.Index;

    /// <summary>
    /// Reports a character no token starts with. The base class fails to describe one outside of
    /// the basic plane, such as an emoji, which is two UTF-16 units long.
    /// </summary>
    public override void NotifyListeners(LexerNoViableAltException exception)
    {
        foreach (var listener in ErrorListeners)
            listener.SyntaxError(ErrorOutput, this, 0, TokenStartLine, TokenStartColumn, $"unexpected character '{UnexpectedCharacter}'", exception);
    }

    /// <summary>Goes on behind the character no token starts with.</summary>
    public override void Recover(LexerNoViableAltException exception)
    {
        for (var unit = UnexpectedCharacter.Length; unit > 1; unit--) Interpreter.Consume((ICharStream)InputStream);
        base.Recover(exception);
    }

    /// <summary>The character at the current position with both of its UTF-16 units.</summary>
    public string UnexpectedCharacter
    {
        get
        {
            var length = Position + 1 < Source.Length && char.IsSurrogatePair(Source, Position) ? 2 : 1;
            return Position < Source.Length ? Source.Substring(Position, length) : "";
        }
    }

    /// <summary>
    /// Creates the token just read. The dot behind a hexadecimal number belongs to it as little as
    /// behind a decimal one when it starts something else. A number runs on over a second dot with
    /// digits behind it, so <c>1.5.2</c> is one malformed number as in Lua and not two that stand
    /// beside each other.
    /// </summary>
    public override IToken Emit()
    {
        if (Type == HEX_FLOAT && InputStream.LA(-1) == '.' && !IsNumberDot())
        {
            Type = HEX;
            InputStream.Seek(Position - 1);
            Column--;
        }

        if (Type is FLOAT or HEX_FLOAT or LUAJIT_NUMBER or MALFORMED_NUMBER)
        {
            while (InputStream.LA(1) == '.' && char.IsAsciiDigit((char)InputStream.LA(2)))
            {
                Type = MALFORMED_NUMBER;
                Interpreter.Consume((ICharStream)InputStream);
                while ((char)InputStream.LA(1) is '_' or (>= '0' and <= '9') or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z')) Interpreter.Consume((ICharStream)InputStream);
            }
        }

        return base.Emit();
    }

    private void ReadString(char quote)
    {
        MoveTo(TextScanner.EndOfString(Source, Position, quote, out var isClosed));
        if (isClosed) return;

        var text = Source.AsSpan(TokenStartCharIndex, Position - TokenStartCharIndex);
        ReportUnclosed("string", text.IndexOfAny('\r', '\n') is >= 0 and var firstLine ? firstLine : text.Length);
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
