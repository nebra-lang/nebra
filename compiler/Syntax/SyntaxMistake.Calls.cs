using Antlr4.Runtime;
using Nebra.Diagnostics;

namespace Nebra.Syntax;

internal sealed partial record SyntaxMistake
{
    /// <summary>A method named without being called, as in <c>print(user:name)</c>, or a <c>defer</c> without a call.</summary>
    private static SyntaxMistake? CallWithoutArguments(Parser parser, IToken token, RecognitionException? error, string? end)
    {
        if ((MethodWithoutArguments(parser, token, error) ?? DeferWithoutCall(parser.Context)) is not { } help) return null;
        if (token.Type != TokenConstants.EOF) return Unexpected($"unexpected `{token.Text}`", help);
        return end == null ? new SyntaxMistake(DiagnosticCode.ErrUnexpectedEOF, "", help) : Unexpected($"unexpected `{end}`", help);
    }

    private static string? MethodWithoutArguments(Parser parser, IToken token, RecognitionException? error)
    {
        var isCalled = parser.Context is NebraParser.ArgsContext { Parent: NebraParser.MethodCallContext };
        var isLookedAt = parser.Context is NebraParser.StmtContext && BracketOpenAhead(parser, error as NoViableAltException) is { Type: NebraParser.LPAREN } bracket && !HoldsParameters(parser, bracket);
        if (!isCalled && !isLookedAt) return null;

        if (PreviousToken(parser, token) is not { } name || !name.Text.All(letter => char.IsAsciiLetterOrDigit(letter) || letter == '_')) return null;
        if (PreviousToken(parser, name) is not { Type: NebraParser.COLON } colon || PreviousToken(parser, colon) is not { } owner) return null;
        if (PreviousToken(parser, owner)?.Type is NebraParser.LOCAL or NebraParser.MUT) return null;

        var written = owner.Type == NebraParser.NAME ? owner.Text : "";
        return $"`:` calls a method, with parentheses: `{written}:{name.Text}()`; a field is read with `{written}.{name.Text}`";
    }

    private static bool HoldsParameters(Parser parser, IToken bracket)
    {
        var name = PreviousToken(parser, bracket);
        return name?.Type == NebraParser.FUNCTION || name != null && PreviousToken(parser, name)?.Type == NebraParser.FUNCTION;
    }

    private static string? DeferWithoutCall(ParserRuleContext? context)
    {
        while (context is NebraParser.CallChainContext or NebraParser.PrefixExpContext or NebraParser.SuffixContext) context = context.Parent as ParserRuleContext;
        return context is NebraParser.DeferCallStatContext ? "`defer` takes a call, such as `defer close()`, or statements: `defer do ... end`" : null;
    }

    /// <summary>A <c>catch</c> with more than the name of the error, or with the name but no parentheses.</summary>
    private static SyntaxMistake? NameOfCatch(Parser parser, IToken token)
    {
        var last = PreviousToken(parser, token);
        if (last is { Type: NebraParser.CATCH } && token.Type == NebraParser.NAME) last = token;
        if (last is not { Type: NebraParser.NAME }) return null;

        var before = PreviousToken(parser, last);
        if (before is { Type: NebraParser.CATCH } && token.Type is not (NebraParser.ASSIGN or NebraParser.COMMA) && last.Line == before.Line)
            return Unexpected($"unexpected `{last.Text}`", $"the name of the error stands in parentheses: `catch ({last.Text})`") with { Token = last };

        var name = token.Type == NebraParser.COMMA ? last : before is { Type: NebraParser.COLON } ? PreviousToken(parser, before) : null;
        if (name == null || PreviousToken(parser, name) is not { Type: NebraParser.LPAREN } bracket || PreviousToken(parser, bracket) is not { Type: NebraParser.CATCH }) return null;

        return token.Type == NebraParser.COMMA
            ? Unexpected("unexpected `,`", $"an error is one value: `catch ({name.Text})`")
            : Unexpected("unexpected `:`", $"an error may be any value, so its name takes no type: `catch ({name.Text})`") with { Token = before };
    }
}
