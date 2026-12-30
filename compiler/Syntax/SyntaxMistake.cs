using System.Text.RegularExpressions;
using Antlr4.Runtime;
using Antlr4.Runtime.Misc;
using Antlr4.Runtime.Tree;
using Nebra.Diagnostics;

namespace Nebra.Syntax;

/// <summary>What is wrong at a token the parser did not expect, in words for the author of the code.</summary>
internal sealed partial record SyntaxMistake(DiagnosticCode Code, string Message, string? Help)
{
    /// <summary>The token to underline, if the mistake is not at the one the parser stopped at.</summary>
    public IToken? Token { get; private init; }

    /// <summary>Whether the parser stopped behind the mistake, at code there may be nothing wrong with.</summary>
    public bool IsPassed { get; private init; }

    /// <summary>Whether <paramref name="token"/> is an operator a value has to follow.</summary>
    public static bool NeedsValue(IToken? token) => token != null && OperatorsInFrontOfValue.Contains(token.Type);

    /// <summary>What to change about the tokens to read on as if the mistake was not there, if it is clear what was meant.</summary>
    public Action<IList<IToken>>? Correction { get; private init; }

    private const int LongestList = 5;
    private const string FunctionHint = "the keyword is `function`";

    /// <summary>What to write instead of the <c>method</c> of an interface in a class.</summary>
    private const string MethodHelp = "a method of a class is declared with `function`; the word `method` belongs to interfaces";

    /// <summary>What to write instead of <paramref name="word"/> where a member of a class begins, if somebody means a method by it.</summary>
    public static string? HelpForMethod(string word) => word == "method" ? MethodHelp : WordsOfOtherLanguages.GetValueOrDefault(word) == FunctionHint ? FunctionHint : null;

    private static readonly HashSet<int> ModifiersOfMethods = [NebraParser.LOCAL, NebraParser.PROTECTED, NebraParser.STATIC, NebraParser.OVERRIDE, NebraParser.ABSTRACT, NebraParser.ASYNC];

    private static readonly Dictionary<int, string> TokenDescriptions = new()
    {
        [NebraParser.NAME] = "a name",
        [NebraParser.INT] = "a number",
        [NebraParser.HEX] = "a number",
        [NebraParser.FLOAT] = "a number",
        [NebraParser.HEX_FLOAT] = "a number",
        [NebraParser.LUAJIT_NUMBER] = "a number",
        [NebraParser.MALFORMED_NUMBER] = "a number",
        [NebraParser.NORMAL_STRING] = "a string",
        [NebraParser.CHAR_STRING] = "a string",
        [NebraParser.LONG_STRING] = "a string",
        [NebraParser.INTERP_STRING] = "a string",
        [TokenConstants.EOF] = "the end of the file",
    };

    /// <summary>What to write instead of a word that begins such a statement in another language.</summary>
    private static readonly Dictionary<string, string> WordsOfOtherLanguages = new()
    {
        ["const"] = "a constant is declared with `local name <const> = value`",
        ["let"] = "a variable is declared with `local`",
        ["var"] = "a variable is declared with `local`",
        ["elif"] = "the keyword is `elseif`",
        ["elsif"] = "the keyword is `elseif`",
        ["func"] = FunctionHint,
        ["fun"] = FunctionHint,
        ["fn"] = FunctionHint,
        ["def"] = FunctionHint,
        ["switch"] = "the keyword is `match`",
    };

    private static readonly HashSet<int> NamedByNextToken =
    [
        NebraParser.LOCAL, NebraParser.MUT, NebraParser.FUNCTION, NebraParser.FOR, NebraParser.GOTO, NebraParser.CLASS,
        NebraParser.ENUM, NebraParser.INTERFACE, NebraParser.NEW,
    ];

    private static readonly Dictionary<int, int> ClosingBrackets = new()
    {
        [NebraParser.LPAREN] = NebraParser.RPAREN,
        [NebraParser.LBRACE] = NebraParser.RBRACE,
        [NebraParser.LBRACK] = NebraParser.RBRACK,
    };

    private static readonly HashSet<int> Unfinished =
    [
        NebraParser.PLUS, NebraParser.MINUS, NebraParser.STAR, NebraParser.SLASH, NebraParser.DSLASH, NebraParser.PERCENT,
        NebraParser.CARET, NebraParser.CONCAT, NebraParser.EQ, NebraParser.NEQ, NebraParser.BANGEQ, NebraParser.LT, NebraParser.LTE,
        NebraParser.GTE, NebraParser.AND, NebraParser.OR, NebraParser.ANDAND, NebraParser.OROR, NebraParser.QQ, NebraParser.NOT,
        NebraParser.HASH, NebraParser.AMP, NebraParser.PIPE, NebraParser.TILDE, NebraParser.LSHIFT, NebraParser.ASSIGN,
        NebraParser.COMMA, NebraParser.DOT, NebraParser.QDOT, NebraParser.COLON, NebraParser.ARROW, NebraParser.AS, NebraParser.IS,
        NebraParser.INSTANCEOF, NebraParser.TYPEOF, NebraParser.KEYOF, NebraParser.AWAIT, NebraParser.IF, NebraParser.ELSEIF,
        NebraParser.WHILE, NebraParser.UNTIL, NebraParser.IN, NebraParser.LOCAL, NebraParser.FUNCTION, NebraParser.FOR,
        NebraParser.MATCH, NebraParser.CASE, NebraParser.WHEN, NebraParser.CLASS, NebraParser.ENUM, NebraParser.INTERFACE,
        NebraParser.EXTENDS, NebraParser.IMPLEMENTS, NebraParser.NEW, NebraParser.GUARD, NebraParser.DEFER, NebraParser.IMPORT,
        NebraParser.EXPORT, NebraParser.DECLARE, NebraParser.GOTO, NebraParser.AT, NebraParser.INC, NebraParser.DEC,
    ];

    /// <summary>The tokens behind which only a value can stand.</summary>
    private static readonly HashSet<int> OperatorsInFrontOfValue =
    [
        NebraParser.PLUS, NebraParser.MINUS, NebraParser.STAR, NebraParser.SLASH, NebraParser.DSLASH, NebraParser.PERCENT,
        NebraParser.CARET, NebraParser.CONCAT, NebraParser.EQ, NebraParser.NEQ, NebraParser.BANGEQ, NebraParser.LTE, NebraParser.GTE,
        NebraParser.AND, NebraParser.OR, NebraParser.ANDAND, NebraParser.OROR, NebraParser.QQ, NebraParser.NOT, NebraParser.HASH,
        NebraParser.LSHIFT, NebraParser.ASSIGN,
    ];

    /// <summary>What to declare instead of an operator Lua has no metamethod for.</summary>
    private static readonly Dictionary<int, string> OperatorsNotDeclared = new()
    {
        [NebraParser.GT] = "declare `operator <`: `a > b` calls it on `b` with `a`",
        [NebraParser.GTE] = "declare `operator <=`: `a >= b` calls it on `b` with `a`",
        [NebraParser.NEQ] = "declare `operator ==`: `a ~= b` is `not (a == b)`",
        [NebraParser.BANGEQ] = "declare `operator ==`: `a != b` is `not (a == b)`",
        [NebraParser.AND] = OperatorHelp,
        [NebraParser.OR] = OperatorHelp,
        [NebraParser.NOT] = OperatorHelp,
        [NebraParser.ANDAND] = OperatorHelp,
        [NebraParser.OROR] = OperatorHelp,
        [NebraParser.BANG] = OperatorHelp,
        [NebraParser.QQ] = OperatorHelp,
        [NebraParser.INC] = OperatorHelp,
        [NebraParser.DEC] = OperatorHelp,
    };

    /// <summary>The operators a class can declare.</summary>
    public const string OperatorHelp = "a class can declare + - * / // % ^ .. == < <= # & | ~ << >> [] []= and ()";

    /// <summary>
    /// Finds the mistake behind the error <paramref name="message"/> of <paramref name="parser"/> at
    /// <paramref name="token"/>. Code taken out of a file ends at the bracket <paramref name="end"/>.
    /// </summary>
    public static SyntaxMistake Find(Parser parser, IToken token, RecognitionException? error, string message, string? end)
    {
        var previous = PreviousToken(parser, token);
        if ((ModuleWithoutQuotes(parser, token) ?? ExportList(parser.Context) ?? TypeAlias(parser, token) ?? SuperAsValue(token, previous) ?? TypeArgumentsOfNew(parser, token, previous)
            ?? OperatorModifier(parser, token) ?? UnknownOperator(parser, token, previous) ?? AccessorModifier(parser, token) ?? MethodWithoutFunction(parser, token) ?? InterfaceModifier(parser, token) ?? ValueOfInterfaceField(parser, token) ?? AbstractBody(parser, token) ?? ExtensionField(parser.Context, token, previous)
            ?? IncrementOfValue(parser, token) ?? StatementsOfGuard(parser, token) ?? AssignmentInValue(parser, token) ?? ElementByNumber(parser, token) ?? StrayNumber(parser) ?? NameOfCatch(parser, token) ?? ValueAsStatement(parser, token, error) ?? CallWithoutArguments(parser, token, error, end)) is { } mistake) return mistake;
        if (token.Type == TokenConstants.EOF) return AtTheEnd(parser, previous, error as NoViableAltException, end);

        var firstLine = token.Text.Split('\n')[0].TrimEnd('\r');
        var found = firstLine.Length < token.Text.Length ? $"`{firstLine}...`" : $"`{token.Text}`";
        if (parser.Context is NebraParser.FromKeywordContext) return Unexpected("missing `from`", $"insert `from` before {found}");
        var expected = error is NoViableAltException ? new IntervalSet() : parser.GetExpectedTokens();
        var startsLine = previous == null || previous.Line < token.Line;

        if ((startsLine || StartsStatement(token)) && MissingKeyword(parser.Context) is { } keyword)
            return Unexpected($"missing `{keyword}`", $"insert `{keyword}` before {found}");
        if (FollowsReturn(parser.Context) && (startsLine || StartsStatement(token) || StartsValue(token)) && !(token.Type == NebraParser.END && NeedsValue(previous)))
        {
            var help = "`return` has to be the last statement of its block; write `do return end` to leave earlier";
            return Unexpected($"unexpected {found}", startsLine || previous?.Type is NebraParser.RETURN or NebraParser.SEMI || !StartsValue(token) ? help : $"a `,` is missing in front of it, or {help}");
        }


        if (token.Type == NebraParser.MALFORMED_NUMBER && (expected.Contains(NebraParser.NAME) && !expected.Contains(NebraParser.NOT) || previous != null && NamedByNextToken.Contains(previous.Type)))
            return Unexpected($"unexpected {found}", "a name does not begin with a digit");
        if (IsMistakenForName(parser.Context, token, previous, expected)) return KeywordAsName(token, previous);
        if (previous?.Type == NebraParser.MUT && (token.Type is NebraParser.ASSIGN or NebraParser.COMMA)) return KeywordAsName(previous, PreviousToken(parser, previous));
        if (token.Type == NebraParser.END && EndOfOpenBlock(parser, previous) is { } missing) return Unexpected($"unexpected {found}", missing);
        if (HintForOtherLanguage(parser, token, previous, startsLine) is { } hint) return Unexpected($"unexpected {found}", hint);

        if (error is NoViableAltException && NeedsValue(previous))
            return Unexpected($"unexpected {found}", "expected an expression here");
        if (previous?.Type is NebraParser.DOT or NebraParser.QDOT) return Unexpected($"unexpected {found}", $"expected a name behind `{previous.Text}`");

        var description = expected.Count == 1 && expected.Contains(TokenConstants.EOF) && end != null ? $"`{end}`" : Describe(expected);
        if (description == null || startsLine && ClosesOnlyBracket(expected))
            return Unexpected($"unexpected {found}", HintForOpenBracket(parser, token, previous, error as NoViableAltException));

        if (ClosesOnlyBracket(expected) && IsBehindListed(parser.Context)) description = $"`,` or {description}";
        return message.StartsWith("missing", StringComparison.Ordinal)
            ? Unexpected($"missing {description}", $"insert {description} before {found}")
            : Unexpected($"unexpected {found}", $"expected {description} here");
    }

    private static SyntaxMistake KeywordAsName(IToken token, IToken? previous) =>
        Unexpected($"unexpected `{token.Text}`", $"`{token.Text}` is a keyword and cannot be used as a name here") with
        {
            Token = token, Correction = SyntaxCorrections.ReadAsName(token, previous),
        };

    private static SyntaxMistake Unexpected(string message, string? help) => new(DiagnosticCode.ErrUnexpectedToken, message, help);

    /// <summary>An export list that names what the file declares itself, as in other languages.</summary>
    private static SyntaxMistake? ExportList(ParserRuleContext? context)
    {
        for (; context != null; context = context.Parent as ParserRuleContext)
        {
            if (context is NebraParser.ExportFromStatContext export && export.RBRACE() is { } brace)
            {
                return Unexpected("`export { ... }` passes on the names of another module and needs a `from`",
                    "to export something this file declares, write `export` before its declaration") with { Token = brace.Symbol };
            }
        }

        return null;
    }

    /// <summary>The import that <paramref name="context"/> is a part of, if any.</summary>
    public static ParserRuleContext? ImportAround(ParserRuleContext? context)
    {
        while (context is not (null or NebraParser.ImportStatContext)) context = context.Parent as ParserRuleContext;
        return context;
    }

    private static SyntaxMistake? TypeAlias(Parser parser, IToken token)
    {
        for (var index = Math.Max(token.TokenIndex - 2, 0); index <= token.TokenIndex; index++)
        {
            var keyword = parser.TokenStream.Get(index);
            if (keyword.Text == "type" && keyword.Line == token.Line && Regex.IsMatch(TextBehind(keyword), @"^[ \t]+[A-Za-z_]\w*[ \t]*(=(?!=)|<)"))
                return Unexpected("Nebra has no type aliases", "describe a table with an `interface`, or write the type where it is used") with { Token = keyword };
        }

        return null;
    }

    /// <summary>A <c>super</c> that is neither <c>super(...)</c> nor <c>super:method()</c>.</summary>
    private static SyntaxMistake? SuperAsValue(IToken token, IToken? previous)
    {
        if (previous?.Type != NebraParser.SUPER || token.Type is NebraParser.LPAREN or NebraParser.COLON) return null;

        return Unexpected("`super` is not a value",
            "it calls the constructor of the base class with `super(...)` and a method of it with `super:method()`; fields and accessors are reached through `self`") with { Token = previous };
    }

    /// <summary>An operator declared with a word that belongs to methods, such as <c>override operator +</c>.</summary>
    private static SyntaxMistake? OperatorModifier(Parser parser, IToken token)
    {
        for (var keyword = PreviousToken(parser, token); keyword?.Line == token.Line; keyword = PreviousToken(parser, keyword))
        {
            if (keyword.Text != "operator") continue;
            if (PreviousToken(parser, keyword) is not { Type: NebraParser.OVERRIDE or NebraParser.STATIC or NebraParser.LOCAL or NebraParser.PROTECTED } modifier) return null;

            var help = modifier.Type == NebraParser.OVERRIDE
                ? "declaring the operator again is enough to override the one of the base class"
                : "an operator always belongs to the instances of its class and is public";
            return Unexpected($"an operator takes no `{modifier.Text}`", help) with { Token = modifier };
        }

        return null;
    }

    /// <summary>An operator that is derived from others or has no metamethod, such as <c>operator ></c>.</summary>
    private static SyntaxMistake? UnknownOperator(Parser parser, IToken token, IToken? previous)
    {
        var symbol = previous is { Type: NebraParser.GT } ? previous : token;
        if (PreviousToken(parser, symbol) is not { Text: "operator" } || !OperatorsNotDeclared.TryGetValue(symbol.Type, out var help)) return null;

        RuleContext? context = parser.Context;
        while (context is not (null or NebraParser.ClassDeclContext or NebraParser.DeclareClassContext or NebraParser.ExtendDeclContext or NebraParser.BlockContext)) context = context.Parent;
        return context is null or NebraParser.BlockContext ? null : Unexpected($"an operator `{symbol.Text}` cannot be declared", help) with { Token = symbol };
    }

    /// <summary>A getter or setter declared with a word that belongs to methods, such as <c>static get count()</c>.</summary>
    private static SyntaxMistake? AccessorModifier(Parser parser, IToken token)
    {
        for (var keyword = token; keyword?.Line == token.Line; keyword = PreviousToken(parser, keyword))
        {
            if (keyword.Text is not ("get" or "set") || !Regex.IsMatch(TextBehind(keyword), @"^[ \t]+[A-Za-z_]\w*[ \t]*\(")) continue;
            if (PreviousToken(parser, keyword) is not { Type: NebraParser.STATIC or NebraParser.LOCAL or NebraParser.PROTECTED or NebraParser.ABSTRACT } modifier) return null;

            var help = modifier.Type == NebraParser.ABSTRACT
                ? "declare an abstract method, or a getter with a body that subclasses override"
                : "a property always belongs to the instances of its class and is public; write a method instead";
            return Unexpected($"a getter or setter takes no `{modifier.Text}`", help) with { Token = modifier };
        }

        return null;
    }

    /// <summary>
    /// A method of a class declared with a word of another language or with the <c>method</c> of an
    /// interface, such as <c>static method open()</c>, or without any, such as <c>open(): nil</c>.
    /// </summary>
    private static SyntaxMistake? MethodWithoutFunction(Parser parser, IToken token)
    {
        RuleContext? context = parser.Context;
        while (context is not (null or NebraParser.ClassDeclContext or NebraParser.DeclareClassContext or NebraParser.ExtendDeclContext or NebraParser.BlockContext)) context = context.Parent;
        if (context is null or NebraParser.BlockContext) return null;

        var word = token;
        while (PreviousToken(parser, word) is { } previous && previous.Line == token.Line) word = previous;
        var hasModifier = false;
        for (; ModifiersOfMethods.Contains(word.Type); hasModifier = true) word = NextToken(parser, word);
        if (word.Type != NebraParser.NAME || word.Line != token.Line || word.TokenIndex > token.TokenIndex) return null;

        if (HelpForMethod(word.Text) is { } help && Regex.IsMatch(TextBehind(word), @"^[ \t]+[A-Za-z_]\w*[ \t]*[(<]"))
        {
            return Unexpected($"unexpected `{word.Text}`", help) with
            {
                Token = word, Correction = _ => ((IWritableToken)word).Type = NebraParser.FUNCTION,
            };
        }

        if (word.Text is "get" or "set" or "operator" || !Regex.IsMatch(TextBehind(word), hasModifier ? @"^[ \t]*[(<]" : @"^[ \t]*\([^()]*\)([ \t]*:|.*\bend[ \t]*$)")) return null;
        return Unexpected("missing `function`", $"insert `function` before `{word.Text}`") with { Token = word, Correction = tokens => SyntaxCorrections.InsertFunction(tokens, word) };
    }

    /// <summary>
    /// A member of an interface with a word in front of it that belongs to classes or to other languages, such as
    /// <c>private x: number</c>, or a method without <c>method</c>.
    /// </summary>
    private static SyntaxMistake? InterfaceModifier(Parser parser, IToken token)
    {
        RuleContext? context = parser.Context;
        while (context is not (null or NebraParser.InterfaceDeclContext or NebraParser.DeclareInterfaceContext or NebraParser.ModuleDeclareInterfaceContext or NebraParser.BlockContext)) context = context.Parent;
        if (context is null or NebraParser.BlockContext) return null;

        var modifier = token;
        for (var distance = 0; distance < 3 && modifier != null && modifier.Line == token.Line; distance++, modifier = PreviousToken(parser, modifier))
        {
            if (modifier.Text is "private" or "public" or "protected" or "local")
                return Unexpected($"unexpected `{modifier.Text}`", "leave it out, every member of an interface is public") with { Token = modifier };
            if (modifier.Text is "readonly")
                return Unexpected("unexpected `readonly`", "every field of an interface can be written; declare a `method` that returns the value instead") with { Token = modifier };
            if (modifier.Text is "static" or "abstract" or "override" or "final" or "virtual")
                return Unexpected($"unexpected `{modifier.Text}`", "a member of an interface takes no modifier but `async`") with { Token = modifier };
        }

        if (token.Type is NebraParser.LPAREN or NebraParser.LT && PreviousToken(parser, token) is { Type: NebraParser.NAME } name && PreviousToken(parser, name)?.Line != name.Line)
            return Unexpected("missing `method`", $"insert `method` before `{name.Text}`") with { Token = name };

        return null;
    }

    /// <summary>
    /// A body behind the signature of an abstract method, on the same line or further in. Parts of
    /// it read as fields and operators, so the error can be in its middle.
    /// </summary>
    private static SyntaxMistake? AbstractBody(Parser parser, IToken token)
    {
        RuleContext? context = parser.Context;
        while (context is not (null or NebraParser.ClassDeclContext or NebraParser.BlockContext)) context = context.Parent;
        if ((context as NebraParser.ClassDeclContext)?.classMember().OfType<NebraParser.ClassAbstractMethodMemberContext>().LastOrDefault() is not { exception: null, Stop: { } end } method) return null;

        var first = NextToken(parser, end);
        var isBody = first.Line == end.Line ? first == token : first.Column > method.Start.Column;
        return isBody && first.TokenIndex <= token.TokenIndex
            ? Unexpected("an abstract method has no body", "leave the body to the subclasses, or declare the method without `abstract`") with { Token = method.ABSTRACT().Symbol }
            : null;
    }

    /// <summary>A field declared in an <c>extend</c> block, which only adds functions.</summary>
    private static SyntaxMistake? ExtensionField(ParserRuleContext? context, IToken token, IToken? previous)
    {
        if (token.Type is not (NebraParser.COLON or NebraParser.ASSIGN) || previous is not { Type: NebraParser.NAME }) return null;
        if (context is not NebraParser.ExtendDeclContext && context?.Parent is not NebraParser.ExtendDeclContext) return null;

        return Unexpected("an extension cannot add a field", $"it adds methods, getters and operators, such as `get {previous.Text}(): type`") with { Token = previous };
    }

    /// <summary>
    /// A <c>++</c> or <c>~~</c> beside a call. Behind one it reads as the start of the next statement,
    /// so the error shows further down.
    /// </summary>
    private static SyntaxMistake? IncrementOfValue(Parser parser, IToken token)
    {
        var symbol = IncrementAround(parser.Context) ?? IncrementBehindCall(parser, token);
        return symbol == null || symbol == PreviousToken(parser, token) && token.Type == TokenConstants.EOF && PreviousToken(parser, symbol)?.Line != symbol.Line ? null : Unexpected($"`{symbol.Text}` needs a variable, a field or an element", "the value of a call belongs to none; store it in a variable first") with { Token = symbol };
    }

    private static IToken? IncrementAround(ParserRuleContext? context)
    {
        while (context is not (null or NebraParser.IncDecStatContext or NebraParser.ArgsContext or NebraParser.BlockContext)) context = context.Parent as ParserRuleContext;
        return context is NebraParser.IncDecStatContext { Start: { Type: NebraParser.INC or NebraParser.DEC } symbol } ? symbol : null;
    }

    private static IToken? IncrementBehindCall(Parser parser, IToken token)
    {
        var (current, line, lines) = (token, token.Line, 1);
        while (PreviousToken(parser, current) is { } previous)
        {
            if (previous.Line != line) (line, lines) = (previous.Line, lines + 1);
            if (lines > 2) return null;
            if (previous.Type is NebraParser.INC or NebraParser.DEC && current.Line > previous.Line
                && PreviousToken(parser, previous) is { Type: NebraParser.RPAREN } call && call.Line == previous.Line) return previous;
            current = previous;
        }

        return null;
    }

    /// <summary>Statements behind the <c>else</c> of a <c>guard</c>, which takes the value to return.</summary>
    private static SyntaxMistake? StatementsOfGuard(Parser parser, IToken token)
    {
        if (token.Type != NebraParser.ELSE) return null;

        var previous = PreviousToken(parser, token);
        while (previous?.Line == token.Line && previous.Type != NebraParser.GUARD) previous = PreviousToken(parser, previous);
        return previous?.Line == token.Line
            ? Unexpected("the `else` of a `guard` is followed by a value", "it is what the function returns; write `if not (...) then ... end` to run statements")
            : null;
    }

    /// <summary>Type arguments written behind the class of a <c>new</c>, as in other languages.</summary>
    private static SyntaxMistake? TypeArgumentsOfNew(Parser parser, IToken token, IToken? previous)
    {
        if (token.Type != NebraParser.LT || previous == null || PreviousToken(parser, previous)?.Type != NebraParser.NEW) return null;

        return Unexpected("`new` takes no type arguments",
            $"they follow from the arguments, or from the type the object is written for: `local value: {previous.Text}<...> = new {previous.Text}()`") with { Correction = tokens => SyntaxCorrections.HideTypeArguments(tokens, token) };
    }

    /// <summary>
    /// The end of the text is where a missing <c>end</c> or bracket shows, so this names the
    /// innermost construct still open.
    /// </summary>
    private static SyntaxMistake AtTheEnd(Parser parser, IToken? previous, NoViableAltException? error, string? end)
    {
        string? help;
        if (previous == null) help = "an expression is missing here";
        else if (Unfinished.Contains(previous.Type) || previous.Text == "from" && ImportAround(parser.Context) != null) help = CodeMissingBehind(previous);
        else if (BracketOpenAhead(parser, error) is { } bracket) help = NotClosed(bracket);
        else help = FindOpen(parser.Context);

        return end == null
            ? new SyntaxMistake(DiagnosticCode.ErrUnexpectedEOF, "", help)
            : Unexpected($"unexpected `{end}`", help);
    }

    /// <summary>What is missing in front of an <c>end</c> that stands in an unfinished statement or closes a <c>repeat</c>, or <c>null</c>.</summary>
    private static string? EndOfOpenBlock(Parser parser, IToken? previous)
    {
        if (NeedsValue(previous)) return "expected an expression here";
        if (previous != null && Unfinished.Contains(previous.Type) || previous?.Type == NebraParser.ASYNC || previous?.Text == "method" && parser.Context.Parent is NebraParser.InterfaceDeclContext) return CodeMissingBehind(previous!);
        if (parser.Context is NebraParser.MatchStatContext or NebraParser.MatchExprContext) return "a `match` needs at least one `case`";
        return FindOpen(parser.Context) is { } open && open.StartsWith("the `repeat`", StringComparison.Ordinal) ? open : null;
    }

    private static string CodeMissingBehind(IToken token) => $"the code after `{token.Text}` is missing";

    private static string NotClosed(IToken bracket) => $"the `{bracket.Text}` in line {bracket.Line} is not closed";

    private static string? FindOpen(ParserRuleContext? context)
    {
        for (; context != null; context = context.Parent as ParserRuleContext)
        {
            if (OpenBracket(context) is { } bracket)
                return NotClosed(bracket);
            if (OpenBlock(context) is not { } opening) continue;

            var closing = MissingKeyword(context) ?? (context is NebraParser.RepeatLoopContext ? "until" : "end");
            var advice = context is NebraParser.IfStatContext branch && EndsWithElseIf(branch)
                ? "; `else if` opens an `if` of its own, `elseif` does not"
                : "";
            return $"the `{opening.Text}` in line {opening.Line} has no `{closing}`{advice}";
        }

        return null;
    }

    /// <summary>The last bracket written directly in <paramref name="context"/> that has no counterpart, if any.</summary>
    private static IToken? OpenBracket(ParserRuleContext context) => OpenBracket(TokensOf(context));

    private static IToken? OpenBracket(IEnumerable<IToken> tokens)
    {
        var open = new Stack<IToken>();
        foreach (var token in tokens)
        {
            if (token.TokenIndex >= 0 && ClosingBrackets.ContainsKey(token.Type)) open.Push(token);
            else if (open.Count > 0 && ClosingBrackets[open.Peek().Type] == token.Type) open.Pop();
        }

        return open.Count > 0 ? open.Peek() : null;
    }

    /// <summary>The keyword opening the block that <paramref name="context"/> is, if its end is missing.</summary>
    private static IToken? OpenBlock(ParserRuleContext context)
    {
        if (TokensOf(context).Any(token => token.Type is NebraParser.END or NebraParser.UNTIL && token.TokenIndex >= 0)) return null;

        return context switch
        {
            NebraParser.FuncBodyContext { Parent: ParserRuleContext function } => Keyword(function, NebraParser.FUNCTION, NebraParser.CONSTRUCTOR) ?? function.Start,
            NebraParser.DoBlockContext or NebraParser.IfStatContext or NebraParser.WhileLoopContext or NebraParser.RepeatLoopContext
                or NebraParser.NumericForContext or NebraParser.GenericForContext or NebraParser.TryStatContext
                or NebraParser.MatchStatContext or NebraParser.MatchExprContext => context.Start,
            NebraParser.ClassDeclContext => Keyword(context, NebraParser.CLASS),
            NebraParser.InterfaceDeclContext => Keyword(context, NebraParser.INTERFACE) ?? context.Start,
            NebraParser.EnumDeclContext => Keyword(context, NebraParser.ENUM),
            NebraParser.ExtendDeclContext => Keyword(context, NebraParser.EXTEND),
            _ => null,
        };
    }

    private static bool EndsWithElseIf(NebraParser.IfStatContext branch)
    {
        return branch.elseClause() is { } clause
            && clause.block()?.stmt() is [NebraParser.IfStat_Context nested, ..]
            && nested.Start.Line == clause.Start.Line;
    }

    private static IToken? Keyword(ParserRuleContext context, params int[] types)
    {
        return TokensOf(context).FirstOrDefault(token => types.Contains(token.Type));
    }

    private static IEnumerable<IToken> TokensOf(ParserRuleContext context)
    {
        return context.children?.OfType<ITerminalNode>().Select(node => node.Symbol) ?? [];
    }

    /// <summary>The keyword missing between the head and the block of the statement the parser is in the head of.</summary>
    private static string? MissingKeyword(ParserRuleContext? context)
    {
        for (; context != null && context is not NebraParser.BlockContext && OpenBracket(context) == null; context = context.Parent as ParserRuleContext)
        {
            switch (context)
            {
                case NebraParser.IfStatContext branch when branch.THEN() == null:
                case NebraParser.ElseIfClauseContext clause when clause.THEN() == null:
                case NebraParser.MatchArmContext arm when arm.matchPattern() != null && arm.THEN() == null:
                case NebraParser.MatchExprArmContext expressionArm when expressionArm.matchPattern() != null && expressionArm.THEN() == null:
                    return "then";
                case NebraParser.WhileLoopContext loop when loop.DO() == null:
                case NebraParser.NumericForContext numeric when numeric.COMMA().Length > 0 && numeric.DO() == null:
                case NebraParser.GenericForContext generic when generic.IN() != null && generic.DO() == null:
                    return "do";
            }
        }

        return null;
    }

    private static bool FollowsReturn(ParserRuleContext? context)
    {
        if (context?.children is [.., NebraParser.BlockContext last] && last.returnStat() != null) return true;

        for (; context != null && OpenBracket(context) == null; context = context.Parent as ParserRuleContext)
        {
            switch (context)
            {
                case NebraParser.ReturnStatContext:
                    return true;
                case NebraParser.BlockContext block:
                    return block.returnStat() != null;
            }
        }

        return false;
    }

    private static bool StartsStatement(IToken token)
    {
        return token.Type is NebraParser.NAME or NebraParser.LOCAL or NebraParser.RETURN or NebraParser.BREAK or NebraParser.CONTINUE
            or NebraParser.IF or NebraParser.FOR or NebraParser.WHILE or NebraParser.REPEAT or NebraParser.GOTO;
    }

    private static bool StartsValue(IToken token) => EndsOfValues.Contains(token.Type) && token.Type is not (NebraParser.RPAREN or NebraParser.RBRACE or NebraParser.RBRACK or NebraParser.END or NebraParser.BANG)
        || token.Type is NebraParser.LPAREN or NebraParser.LBRACE or NebraParser.NOT or NebraParser.FUNCTION or NebraParser.NEW;

    private static bool IsMistakenForName(ParserRuleContext context, IToken token, IToken? previous, IntervalSet expected)
    {
        if (token.Type == NebraParser.NAME || !token.Text.All(char.IsAsciiLetter)) return false;

        return previous != null && NamedByNextToken.Contains(previous.Type)
            || previous?.Type == NebraParser.COMMA && context is NebraParser.ParamListContext
            || expected.Contains(NebraParser.NAME) && !expected.Contains(NebraParser.LOCAL) && !expected.Contains(NebraParser.NOT);
    }

    /// <summary>Whether <paramref name="context"/> is a list in brackets that has a part already, behind which a comma could follow.</summary>
    private static bool IsBehindListed(ParserRuleContext context) => context switch
    {
        NebraParser.ParenArgsContext arguments => arguments.exprList() != null,
        NebraParser.NewVarOrExpContext created => created.exprList() != null,
        NebraParser.TableConstructorContext table => table.fieldList() is { } fields && fields.Stop?.Type is not (NebraParser.COMMA or NebraParser.SEMI),
        _ => false,
    };

    private static bool ClosesOnlyBracket(IntervalSet expected) => expected.Count == 1 && ClosingBrackets.ContainsValue(expected.MinElement);

    /// <summary>Names the bracket that is open where the parser stopped, or what is missing in front of the one that closes it.</summary>
    private static string? HintForOpenBracket(Parser parser, IToken token, IToken? previous, NoViableAltException? error)
    {
        if ((BracketOpenAhead(parser, error) ?? BracketAround(parser)) is not { } bracket) return null;

        var isClosed = ClosingBrackets[bracket.Type] == token.Type && previous != null && (previous == bracket || Unfinished.Contains(previous.Type));
        return isClosed ? CodeMissingBehind(previous!) : $"{NotClosed(bracket)}, or a `,` is missing";
    }

    /// <summary>The innermost bracket open where the parser is, if no block has begun inside of it.</summary>
    public static IToken? BracketAround(Parser parser)
    {
        for (var context = parser.Context; context is not (null or NebraParser.BlockContext); context = context.Parent as ParserRuleContext)
        {
            if (OpenBracket(context) is { } bracket) return bracket;
        }

        return null;
    }

    /// <summary>The open bracket among the tokens the parser had looked at when it stopped looking ahead.</summary>
    private static IToken? BracketOpenAhead(Parser parser, NoViableAltException? error)
    {
        if (error == null) return null;

        var (start, end) = (error.StartToken.TokenIndex, error.OffendingToken.TokenIndex);
        return OpenBracket(Enumerable.Range(start, end - start).Select(parser.TokenStream.Get));
    }

    private static string? HintForOtherLanguage(Parser parser, IToken token, IToken? previous, bool startsLine)
    {
        if (WordsOfOtherLanguages.TryGetValue(token.Text, out var hint)) return hint;
        if (previous != null && WordsOfOtherLanguages.TryGetValue(previous.Text, out hint)) return hint;
        if (token.Type == NebraParser.END && FindOpen(parser.Context) == null) return "there is no open block it could close";
        if (token.Type == NebraParser.EQ) return "`==` compares two values; write `=` to assign";
        if (startsLine && token.Type is NebraParser.DSLASH or NebraParser.HASH) return "a comment starts with `--`";

        var next = TextBehind(token);
        if (token.Type == NebraParser.ASSIGN && next.StartsWith('>')) return "an anonymous function is written `function(x) ... end`";
        if (token.Type is NebraParser.PLUS or NebraParser.MINUS or NebraParser.STAR or NebraParser.SLASH or NebraParser.DSLASH or NebraParser.PERCENT
                or NebraParser.CARET or NebraParser.CONCAT or NebraParser.QQ && next.StartsWith('='))
            return $"there is no `{token.Text}=`; write `x = x {token.Text} y`";
        return token.Type == NebraParser.QMARK && next.StartsWith(':') ? "the `?` belongs to the type: `name: type?`" : null;
    }

    /// <summary>The rest of the line behind <paramref name="token"/>.</summary>
    private static string TextBehind(IToken token)
    {
        var (start, size) = (token.StopIndex + 1, token.InputStream.Size);
        return start < size ? token.InputStream.GetText(new Interval(start, size - 1)).Split('\n')[0] : "";
    }

    private static IToken NextToken(Parser parser, IToken token)
    {
        var index = token.TokenIndex + 1;
        while (parser.TokenStream.Get(index).Channel != TokenConstants.DefaultChannel) index++;
        return parser.TokenStream.Get(index);
    }

    /// <summary>
    /// Whether the line of <paramref name="token"/> declares a field, such as <c>name: string</c>, but the parser reads it as
    /// a statement, as it does with the fields of a class whose beginning is broken.
    /// </summary>
    public static bool IsFieldAmongStatements(Parser parser, IToken token)
    {
        var first = FirstOfLine(parser, token);
        if (first.Type != NebraParser.NAME || NextToken(parser, first) is not { Type: NebraParser.COLON } colon) return false;

        var type = NextToken(parser, colon);
        if (type.Line != first.Line || type.Type == NebraParser.NAME && NextToken(parser, type).Type is NebraParser.LPAREN or NebraParser.LBRACE or NebraParser.NORMAL_STRING) return false;

        RuleContext? context = parser.Context;
        while (context is not (null or NebraParser.BlockContext or NebraParser.ClassDeclContext or NebraParser.DeclareClassContext or NebraParser.InterfaceDeclContext
            or NebraParser.DeclareInterfaceContext or NebraParser.ModuleDeclareInterfaceContext or NebraParser.TableTypeContext or NebraParser.TableConstructorContext or NebraParser.FuncBodyContext)) context = context.Parent;
        return context is null or NebraParser.BlockContext;
    }

    /// <summary>The first token of the line <paramref name="token"/> stands in.</summary>
    public static IToken FirstOfLine(Parser parser, IToken token)
    {
        while (PreviousToken(parser, token) is { } previous && previous.Line == token.Line) token = previous;
        return token;
    }

    /// <summary>The token of the code in front of <paramref name="token"/>, comments left out.</summary>
    public static IToken? PreviousToken(Parser parser, IToken token)
    {
        for (var index = token.TokenIndex - 1; index >= 0; index--)
        {
            var candidate = parser.TokenStream.Get(index);
            if (candidate.Channel == TokenConstants.DefaultChannel) return candidate;
        }

        return null;
    }

    /// <summary>Names what <paramref name="expected"/> stands for, or lists it when it is short.</summary>
    private static string? Describe(IntervalSet expected)
    {
        if (expected.Count == 1 && expected.Contains(TokenConstants.EOF)) return null;
        if (expected.Contains(NebraParser.LOCAL)) return expected.Contains(NebraParser.END) ? "a statement or `end`" : "a statement";
        if (expected.Contains(NebraParser.NOT)) return "an expression";
        if (expected.Contains(NebraParser.KEYOF) && expected.Contains(NebraParser.NIL)) return "a type";
        if (expected.Contains(NebraParser.NAME) && expected.Contains(NebraParser.MODULE)) return "a name";

        var descriptions = expected.ToArray()
            .Select(type => TokenDescriptions.GetValueOrDefault(type) ?? $"`{NebraParser.DefaultVocabulary.GetLiteralName(type)?.Trim('\'')}`")
            .Distinct()
            .ToList();
        if (descriptions.Count is 0 or > LongestList) return null;
        return descriptions.Count == 1 ? descriptions[0] : string.Join(", ", descriptions[..^1]) + " or " + descriptions[^1];
    }
}
