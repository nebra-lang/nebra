using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// The names in front of the arguments of annotations, such as <c>caption</c> in
/// <c>@tag(caption = "x")</c>. Read from the tokens of the file, because applied annotations no
/// longer appear in the analysed program.
/// </summary>
public static class AnnotationArgumentNames
{
    /// <summary>Every named argument in <paramref name="file"/>, owned by the name of its annotation.</summary>
    public static IEnumerable<WrittenName> In(AnalysisResult file)
    {
        if (!file.SourceText.Contains('@')) yield break;

        var tokens = SourceTokens.Of(file).Where(token => !token.IsComment).ToList();
        for (var index = 0; index < tokens.Count - 2; index++)
        {
            if (tokens[index].Type != NebraLexer.AT || tokens[index + 2].Type != NebraLexer.LPAREN) continue;

            var annotation = tokens[index + 1].Text;
            foreach (var argument in NamesIn(tokens, index + 2))
            {
                var span = new TextSpan(file.File.Filename, argument.Line, argument.Column + 1, argument.Line, argument.Column + 1 + argument.Text.Length);
                yield return new WrittenName(new NameRef(argument.Text, span), WrittenRole.AnnotationArgument, annotation);
            }
        }
    }

    /// <summary>The tokens naming an argument between the parenthesis at <paramref name="open"/> and the one closing it.</summary>
    private static IEnumerable<SourceToken> NamesIn(List<SourceToken> tokens, int open)
    {
        var depth = 0;
        for (var index = open; index < tokens.Count - 1; index++)
        {
            switch (tokens[index].Text)
            {
                case "(" or "{" or "[":
                    depth++;
                    break;
                case ")" or "}" or "]":
                    depth--;
                    break;
                default:
                    if (depth == 1 && tokens[index - 1].Text is "(" or "," && tokens[index + 1].Type == NebraLexer.ASSIGN) yield return tokens[index];
                    break;
            }

            if (depth == 0) yield break;
        }
    }
}
