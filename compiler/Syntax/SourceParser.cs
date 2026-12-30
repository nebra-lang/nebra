using Antlr4.Runtime;
using Nebra.Diagnostics;

namespace Nebra.Syntax;

/// <summary>Creates the parser of a source text, whose errors all go to one listener.</summary>
internal static class SourceParser
{
    private const int MostCorrections = 20;

    /// <summary>
    /// The tree of the file <paramref name="source"/>, whose errors go to <paramref name="diagnostics"/>.
    /// A mistake whose intention is clear, such as a keyword used as a name, is one error, and the file
    /// is read again with it corrected.
    /// </summary>
    public static NebraParser.ScriptContext ParseFile(string source, string? filename, DiagnosticsBag diagnostics, out bool hasErrors)
    {
        var errors = new SyntaxErrorListener(new DiagnosticsBag(), filename);
        try
        {
            var parser = Create(source, errors);
            var tree = parser.script();
            hasErrors = errors.Count > 0;

            for (var count = 0; count < MostCorrections && errors is { IsReadable: true, Correctable: { } mistake }; count++)
            {
                errors = errors.Behind(mistake.Token);
                mistake.Correction(((CommonTokenStream)parser.TokenStream).GetTokens());
                parser.RemoveErrorListeners();
                parser.AddErrorListener(errors);
                parser.Reset();
                tree = parser.script();
            }

            return tree;
        }
        finally
        {
            diagnostics.AddRange(errors.Diagnostics!);
        }
    }

    /// <summary>
    /// A parser of <paramref name="source"/>. Code taken out of a file, such as that of an
    /// interpolated string, is placed at <paramref name="line"/> and <paramref name="column"/> of it.
    /// </summary>
    public static NebraParser Create(string source, SyntaxErrorListener errors, int line = 1, int column = 0)
    {
        var lexer = new NebraLexer(new AntlrInputStream(source)) { Line = line, Column = column };
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(errors);
        var parser = new NebraParser(new CommonTokenStream(lexer));
        parser.RemoveErrorListeners();
        parser.AddErrorListener(errors);
        return parser;
    }
}
