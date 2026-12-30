using Antlr4.Runtime;
using Nebra.Compiler;
using Nebra.Syntax;

namespace Nebra.LPS;

/// <summary>
/// A text of a document in which the code at the cursor is completed, and the one-based lines that
/// hold this code.
/// </summary>
public sealed record CompletedSource(string Text, int FirstLine, int LastLine)
{
    private const int MostRepairs = 8;

    /// <summary>
    /// The first of <paramref name="candidates"/> that parses, where lines around the code at the
    /// cursor that are themselves not finished are left out: after a syntax error the parser may
    /// give up on the rest of the file. The first candidate as it is when none parses.
    /// </summary>
    public static CompletedSource Best(IEnumerable<CompletedSource> candidates) => DeepStack.Run(() => FirstRepaired(candidates));

    private static CompletedSource FirstRepaired(IEnumerable<CompletedSource> candidates)
    {
        CompletedSource? first = null;
        foreach (var candidate in candidates)
        {
            if (candidate.Repaired() is { } repaired) return repaired;
            first ??= candidate;
        }

        return first ?? throw new ArgumentException("no candidates", nameof(candidates));
    }

    /// <summary>
    /// This text without the lines that break the syntax, or null when the code at the cursor
    /// breaks it. A block that is not closed at the end of the file does no harm.
    /// </summary>
    public CompletedSource? Repaired() => DeepStack.Run(WithoutBrokenLines);

    private CompletedSource? WithoutBrokenLines()
    {
        var text = Text;
        for (var repairs = 0; repairs <= MostRepairs; repairs++)
        {
            var errors = new FirstSyntaxError();
            var parser = SourceParser.Create(text, new SyntaxErrorListener(null, null));
            parser.AddErrorListener(errors);
            if (Parse(parser) is not { } tree) return null;

            if (errors.Token is not { } offending)
            {
                ParseTreeCache.Add(text, tree, false);
                return this with { Text = text };
            }

            var line = LineToBlame(parser.TokenStream, offending);
            if (line >= FirstLine && line <= LastLine) return null;
            if (offending.Type == TokenConstants.EOF) return this with { Text = text };

            text = WithoutLine(text, line);
        }

        return null;
    }

    /// <summary>The tree <paramref name="parser"/> reads, or null for a program nested deeper than it can follow.</summary>
    private static NebraParser.ScriptContext? Parse(NebraParser parser)
    {
        try
        {
            return parser.script();
        }
        catch (NestingException)
        {
            return null;
        }
    }

    /// <summary>The line that is not finished: the one before a token that starts a line, since nothing is wrong with that line itself.</summary>
    private static int LineToBlame(ITokenStream tokens, IToken offending)
    {
        for (var index = offending.TokenIndex - 1; index >= 0; index--)
        {
            if (tokens.Get(index) is { Channel: TokenConstants.DefaultChannel } previous) return previous.Line;
        }

        return offending.Line;
    }

    private static string WithoutLine(string text, int line)
    {
        var start = SourceText.Offset(text, line, 1);
        var end = text.IndexOf('\n', start) is >= 0 and var found ? found : text.Length;
        return text[..start] + text[end..];
    }

    private sealed class FirstSyntaxError : BaseErrorListener
    {
        public IToken? Token { get; private set; }

        public override void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e)
        {
            Token ??= offendingSymbol;
        }
    }
}
