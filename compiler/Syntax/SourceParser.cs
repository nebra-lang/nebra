using Antlr4.Runtime;

namespace Nebra.Syntax;

/// <summary>Creates the parser of a source text, whose errors all go to one listener.</summary>
internal static class SourceParser
{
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
