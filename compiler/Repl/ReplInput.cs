using System.Text.RegularExpressions;
using Antlr4.Runtime;

namespace Nebra.Repl;

/// <summary>
/// Tells from the text typed into the REPL whether more of it is to come and how it is to be run.
/// The parser itself decides: an input whose first error is its end is one that has only begun,
/// whatever construct is still open.
/// </summary>
internal static partial class ReplInput
{
    /// <summary>
    /// What an expression is compiled behind, so its values are returned. The line break keeps the
    /// columns of the input as they were typed.
    /// </summary>
    public const string ExpressionPrefix = "return\n";

    private enum SyntaxState { Complete, EndsEarly, Broken }

    /// <summary>Whether <paramref name="source"/> is the beginning of a statement or an expression that goes on.</summary>
    public static bool IsIncomplete(string source)
    {
        var statements = StateOf(source);
        if (statements == SyntaxState.Complete) return false;

        var expression = StateOf(ExpressionPrefix + source);
        return expression != SyntaxState.Complete && (statements == SyntaxState.EndsEarly || expression == SyntaxState.EndsEarly);
    }

    /// <summary>Whether <paramref name="source"/> can be read as a list of expressions, whose values are shown.</summary>
    public static bool IsExpression(string source) => StateOf(ExpressionPrefix + source) == SyntaxState.Complete;

    /// <summary>Whether <paramref name="source"/> can be read as statements.</summary>
    public static bool IsStatements(string source) => StateOf(source) == SyntaxState.Complete;

    private static SyntaxState StateOf(string source)
    {
        var literals = new LiteralErrorListener(source);
        var lexer = new NebraLexer(new AntlrInputStream(source));
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(literals);
        var tokens = new CommonTokenStream(lexer);
        tokens.Fill();
        if (tokens.GetTokens().Any(token => OpensLongBracket(token, source))) return SyntaxState.EndsEarly;
        if (literals.State != SyntaxState.Complete) return literals.State;

        var firstError = new FirstErrorListener();
        var parser = new NebraParser(tokens);
        parser.RemoveErrorListeners();
        parser.AddErrorListener(firstError);
        parser.script();
        return firstError.State;
    }

    /// <summary>
    /// Whether a long string or a long comment begins at <paramref name="token"/>. A closed one is
    /// a token of its own, so a bracket or a line comment that looks like the beginning of one was
    /// never closed.
    /// </summary>
    private static bool OpensLongBracket(IToken token, string source)
    {
        return token.Type switch
        {
            NebraLexer.LBRACK => LongBracket().IsMatch(source, token.StartIndex),
            NebraLexer.LINE_COMMENT => LongComment().IsMatch(token.Text),
            _ => false,
        };
    }

    [GeneratedRegex(@"\G\[=*\[")]
    private static partial Regex LongBracket();

    [GeneratedRegex(@"^--\[=*\[")]
    private static partial Regex LongComment();

    /// <summary>
    /// Sorts out the first text the lexer cannot read: an interpolated string, or a string whose
    /// line ends in a backslash, goes on in the next line when the input ends before it does.
    /// </summary>
    private sealed class LiteralErrorListener(string source) : IAntlrErrorListener<int>
    {
        public SyntaxState State { get; private set; } = SyntaxState.Complete;

        public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line, int charPositionInLine,
            string msg, RecognitionException e)
        {
            if (State != SyntaxState.Complete) return;

            var goesOn = e is LexerNoViableAltException literal
                && ((ICharStream)literal.InputStream).Index >= ((ICharStream)literal.InputStream).Size
                && (source[literal.StartIndex] == '`' || (source[literal.StartIndex] is '"' or '\'' && source.EndsWith('\\')));
            State = goesOn ? SyntaxState.EndsEarly : SyntaxState.Broken;
        }
    }

    private sealed class FirstErrorListener : BaseErrorListener
    {
        public SyntaxState State { get; private set; } = SyntaxState.Complete;

        public override void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine,
            string msg, RecognitionException e)
        {
            if (State == SyntaxState.Complete)
                State = offendingSymbol.Type == TokenConstants.EOF ? SyntaxState.EndsEarly : SyntaxState.Broken;
        }
    }
}
