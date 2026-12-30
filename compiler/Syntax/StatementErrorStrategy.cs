using Antlr4.Runtime;

namespace Nebra.Syntax;

/// <summary>
/// Recovers from errors as ANTLR does, but does not keep silent about a broken statement right behind another one. ANTLR
/// reports nothing until it has read a token again, and it reads the first one of such a statement only after giving up
/// its start, so the error would show in the middle of it and be about the wrong thing.
/// </summary>
internal sealed class StatementErrorStrategy(SyntaxErrorListener listener) : DefaultErrorStrategy
{
    private IToken? _lastMistaken;

    public override void ReportError(Parser recognizer, RecognitionException exception)
    {
        if (InErrorRecoveryMode(recognizer) && exception is NoViableAltException { StartToken: var start } && start.Line > (_lastMistaken?.Line ?? 0)
            && SyntaxMistake.PreviousToken(recognizer, start)?.Line < start.Line)
        {
            if (start.Column > SyntaxMistake.FirstOfLine(recognizer, _lastMistaken!).Column) listener.PassOver(exception.OffendingToken);
            else EndErrorCondition(recognizer);
        }

        base.ReportError(recognizer, exception);
    }

    /// <summary>Does not leave out a token to go on in the next line, which would take the end of a block for a mistake.</summary>
    protected override IToken SingleTokenDeletion(Parser recognizer)
    {
        var tokens = (ITokenStream)recognizer.InputStream;
        return tokens.LT(1).Line == tokens.LT(2).Line && recognizer.CurrentToken.Type is not (NebraParser.END or NebraParser.ELSE or NebraParser.ELSEIF or NebraParser.UNTIL)
            ? base.SingleTokenDeletion(recognizer)
            : null!;
    }

    protected override void BeginErrorCondition(Parser recognizer)
    {
        _lastMistaken = recognizer.CurrentToken;
        base.BeginErrorCondition(recognizer);
    }
}
