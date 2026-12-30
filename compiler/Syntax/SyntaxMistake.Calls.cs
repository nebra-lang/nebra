using Antlr4.Runtime;
using Nebra.Diagnostics;

namespace Nebra.Syntax;

internal sealed partial record SyntaxMistake
{
    /// <summary>
    /// Whether <paramref name="token"/> opens the arguments of a call the parser may have given up because of a mistake
    /// among them. It looks at all of them before it takes a <c>(</c> behind a value for a call, so in
    /// <c>if check(a b) then</c> it ends the condition in front of the bracket and stumbles there. The same goes for the <c>&lt;</c>
    /// of type arguments.
    /// </summary>
    public static bool OpensArguments(Parser parser, IToken token)
    {
        if (token.Type is not (NebraParser.LPAREN or NebraParser.LT) || PreviousToken(parser, token) is not { } previous) return false;

        var context = parser.Context;
        while (context != null && !(token.Type == NebraParser.LPAREN ? context is NebraParser.PrefixExpContext : context is NebraParser.NamedTypeContext))
            context = context.children?.LastOrDefault() as ParserRuleContext;
        return context != null && (context.Stop ?? context.Start) == previous;
    }

    /// <summary>The index of the bracket that closes the first one behind <paramref name="start"/>, or -1.</summary>
    public static int IndexOfClosing(Parser parser, IToken start)
    {
        var (opening, depth) = (TokenConstants.InvalidType, 0);
        for (var index = start.TokenIndex; index < parser.TokenStream.Size; index++)
        {
            var type = parser.TokenStream.Get(index).Type;
            if (depth == 0 && ClosingBrackets.ContainsKey(type)) opening = type;
            if (type == opening) depth++;
            else if (depth > 0 && type == ClosingBrackets[opening] && --depth == 0) return index;
        }

        return -1;
    }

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

    /// <summary>A module named without quotes, as in <c>import { a } from b</c>, or an import without a name.</summary>
    private static SyntaxMistake? ModuleWithoutQuotes(Parser parser, IToken token)
    {
        if (parser.Context is not (NebraParser.StrContext or NebraParser.ImportFromContext or NebraParser.FromKeywordContext or NebraParser.ExportFromStatContext)) return null;
        if (PreviousToken(parser, token) is { Text: "from" } keyword && PreviousToken(parser, keyword) is { Type: NebraParser.IMPORT })
            return Unexpected("unexpected `from`", "the name to import is missing in front of it, as in `import name from \"module\"`") with { Token = keyword };

        var name = token.Type == NebraParser.NAME && token.Text != "from" ? token : PreviousToken(parser, token);
        return name is { Type: NebraParser.NAME } && PreviousToken(parser, name) is { Text: "from" }
            ? Unexpected($"unexpected `{name.Text}`", $"the module is written as text: `from \"{name.Text}\"`") with { Token = name }
            : null;
    }

    /// <summary>A value given to a field of an interface.</summary>
    private static SyntaxMistake? ValueOfInterfaceField(Parser parser, IToken token)
    {
        RuleContext? context = parser.Context;
        while (context is not (null or NebraParser.InterfaceDeclContext or NebraParser.DeclareInterfaceContext or NebraParser.ModuleDeclareInterfaceContext or NebraParser.BlockContext)) context = context.Parent;
        if (token.Type != NebraParser.ASSIGN || context is null or NebraParser.BlockContext) return null;

        var name = PreviousToken(parser, token);
        while (name?.Line == token.Line && name.Type != NebraParser.COLON) name = PreviousToken(parser, name);
        return name?.Line == token.Line
            ? Unexpected("unexpected `=`", "a field of an interface has no value; the classes that implement it give it one")
            : null;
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
