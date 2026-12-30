using Antlr4.Runtime;
using Nebra.IR;
using Nebra.Syntax;

namespace Nebra.LPS;

/// <summary>
/// One token of a file. <see cref="Line"/> counts from one, <see cref="Column"/> and
/// <see cref="Start"/>, the offset into the text of the file, from zero.
/// </summary>
public sealed record SourceToken(int Type, string Text, int Line, int Column, int Start)
{
    public int End => Start + Text.Length;

    public bool IsComment => Type is NebraLexer.LONG_COMMENT or NebraLexer.LINE_COMMENT or NebraLexer.SHEBANG;
}

/// <summary>The tokens of a file as the language features read them, comments included.</summary>
public static class SourceTokens
{
    /// <summary>The tokens in the order they are written, an interpolated string being one of them.</summary>
    public static List<SourceToken> Of(AnalysisResult result) => Read(result.TokenStream.GetTokens(), 0);

    /// <summary>
    /// The tokens with every interpolated string replaced by those of the code between its braces,
    /// which is code like any other.
    /// </summary>
    public static List<SourceToken> WithInterpolations(AnalysisResult result) => Expanded(Of(result)).ToList();

    private static IEnumerable<SourceToken> Expanded(IEnumerable<SourceToken> tokens)
    {
        return tokens.SelectMany(token => token.Type == NebraLexer.INTERP_STRING ? Expanded(CodeOf(token)) : [token]);
    }

    private static IEnumerable<SourceToken> CodeOf(SourceToken text)
    {
        foreach (var part in InterpolatedText.Split(text.Text).Where(part => part.IsCode))
        {
            var (line, column) = TextScanner.PositionOf(text.Text, part.Start, text.Line, text.Column);
            var stream = (CommonTokenStream)SourceParser.Create(text.Text[part.Start..part.End], new SyntaxErrorListener(null, null), line, column).TokenStream;
            stream.Fill();
            foreach (var token in Read(stream.GetTokens(), text.Start + part.Start)) yield return token;
        }
    }

    private static List<SourceToken> Read(IEnumerable<IToken> tokens, int offset)
    {
        return tokens
            .Where(token => token.Type != TokenConstants.EOF)
            .Select(token => new SourceToken(token.Type, token.Text, token.Line, token.Column, offset + token.StartIndex))
            .ToList();
    }
}
