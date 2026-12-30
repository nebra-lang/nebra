using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using NebraSymbolKind = Nebra.IR.SymbolKind;

namespace Nebra.LPS.Handlers;

public sealed class SemanticTokensHandler(NebraWorkspace workspace) : SemanticTokensHandlerBase
{
    private const int TK_KEYWORD = 0;
    private const int TK_STRING = 1;
    private const int TK_NUMBER = 2;
    private const int TK_COMMENT = 3;
    private const int TK_VARIABLE = 4;
    private const int TK_FUNCTION = 5;
    private const int TK_OPERATOR = 6;
    private const int TK_TYPE = 7;
    private const int TK_ENUM_MEMBER = 8;
    private const int TK_TYPE_PARAMETER = 9;
    private const int TK_DECORATOR = 10;

    private static readonly string[] TokenTypes =
        ["keyword", "string", "number", "comment", "variable", "function", "operator", "type", "enumMember", "typeParameter", "decorator"];

    private static readonly string[] TokenModifiers = ["declaration", "readonly"];

    protected override SemanticTokensRegistrationOptions CreateRegistrationOptions(
        SemanticTokensCapability capability, ClientCapabilities clientCapabilities)
    {
        return new SemanticTokensRegistrationOptions
        {
            DocumentSelector = TextDocumentSelector.ForLanguage("nebra"),
            Legend = new SemanticTokensLegend
            {
                TokenTypes = new Container<SemanticTokenType>(
                    TokenTypes.Select(t => new SemanticTokenType(t))),
                TokenModifiers = new Container<SemanticTokenModifier>(
                    TokenModifiers.Select(m => new SemanticTokenModifier(m)))
            },
            Full = new SemanticTokensCapabilityRequestFull { Delta = false },
            Range = true
        };
    }

    /// <summary>One token as the editor colours it, which never spans several lines; the position is zero-based.</summary>
    private readonly record struct ColoredToken(int Line, int Character, int Length, int Type)
    {
        public bool Overlaps(OmniSharp.Extensions.LanguageServer.Protocol.Models.Range range)
        {
            return new Position(Line, Character) < range.End && new Position(Line, Character + Length) > range.Start;
        }
    }

    protected override async Task Tokenize(SemanticTokensBuilder builder, ITextDocumentIdentifierParams request,
        CancellationToken ct)
    {
        var result = await workspace.GetResultAsync(request.TextDocument.Uri.ToString(), ct);
        if (result == null) return;

        foreach (var token in TokensOf(result)) builder.Push(token.Line, token.Character, token.Length, token.Type, 0);
    }

    /// <summary>
    /// The tokens in a part of the document. Each position is relative to the token before it, and
    /// that of the first one to the start of the document.
    /// </summary>
    public override async Task<SemanticTokens?> Handle(SemanticTokensRangeParams request, CancellationToken ct)
    {
        var result = await workspace.GetResultAsync(request.TextDocument.Uri.ToString(), ct);
        if (result == null) return null;

        var data = new List<int>();
        var previous = new ColoredToken(0, 0, 0, 0);
        foreach (var token in TokensOf(result).Where(token => token.Overlaps(request.Range)))
        {
            var isSameLine = token.Line == previous.Line;
            data.AddRange([token.Line - previous.Line, isSameLine ? token.Character - previous.Character : token.Character, token.Length, token.Type, 0]);
            previous = token;
        }

        return new SemanticTokens { Data = [.. data] };
    }

    private static List<ColoredToken> TokensOf(AnalysisResult result)
    {
        var colored = new List<ColoredToken>();
        var names = NameOccurrences.Of(result).All.ToDictionary(name => name.Token.Start);
        var tokens = SourceTokens.WithInterpolations(result);
        var code = tokens.Where(token => !token.IsComment).ToList();
        var contextualKeywords = ContextualKeywords.In(code)
            .Where(keyword => names.TryGetValue(keyword.Start, out var name) && name.Role == NameRole.Unknown)
            .Select(keyword => keyword.Start)
            .ToHashSet();

        foreach (var token in tokens)
        {
            var type = contextualKeywords.Contains(token.Start) ? TK_KEYWORD
                : names.TryGetValue(token.Start, out var name) ? ClassifyName(result, name)
                : ClassifyToken(token.Type);
            if (type >= 0) colored.AddRange(LinesOf(token, type));
        }

        return colored;
    }

    /// <summary>A token line by line, since editors do not accept one that spans several.</summary>
    private static IEnumerable<ColoredToken> LinesOf(SourceToken token, int type)
    {
        var lines = token.Text.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var length = lines[index].TrimEnd('\r').Length;
            if (length > 0) yield return new ColoredToken(token.Line - 1 + index, index == 0 ? token.Column : 0, length, type);
        }
    }

    /// <summary>
    /// The token type of a name. <c>self</c> has none, so the grammar of the editor shows it as the
    /// special name it is.
    /// </summary>
    private static int ClassifyName(AnalysisResult result, NameOccurrence name)
    {
        if (name.Name == "self") return -1;

        var symbol = result.Syms.GetByID(name.Symbol, out var found) ? found : null;
        return name.Role switch
        {
            NameRole.Method => TK_FUNCTION,
            NameRole.EnumMember => TK_ENUM_MEMBER,
            NameRole.Annotation => TK_DECORATOR,
            NameRole.TypeParameter => TK_TYPE_PARAMETER,
            NameRole.Symbol or NameRole.Type => (symbol?.ImportedKind ?? symbol?.Kind) switch
            {
                NebraSymbolKind.Function => TK_FUNCTION,
                NebraSymbolKind.Enum or NebraSymbolKind.Class or NebraSymbolKind.Interface => TK_TYPE,
                NebraSymbolKind.TypeParam => TK_TYPE_PARAMETER,
                _ => name.Role == NameRole.Type ? TK_TYPE : TK_VARIABLE
            },
            _ => TK_VARIABLE
        };
    }

    protected override Task<SemanticTokensDocument> GetSemanticTokensDocument(
        ITextDocumentIdentifierParams request, CancellationToken ct)
    {
        return Task.FromResult(new SemanticTokensDocument(RegistrationOptions.Legend));
    }

    private static int ClassifyToken(int type)
    {
        return type switch
        {
            NebraLexer.AND or NebraLexer.BREAK or NebraLexer.DO or NebraLexer.ELSE or NebraLexer.ELSEIF
                or NebraLexer.END or NebraLexer.FALSE or NebraLexer.FOR or NebraLexer.FUNCTION
                or NebraLexer.GOTO or NebraLexer.IF or NebraLexer.IN or NebraLexer.LOCAL or NebraLexer.NIL
                or NebraLexer.NOT or NebraLexer.OR or NebraLexer.REPEAT or NebraLexer.RETURN
                or NebraLexer.THEN or NebraLexer.TRUE or NebraLexer.UNTIL or NebraLexer.WHILE
                or NebraLexer.AS or NebraLexer.IS or NebraLexer.DECLARE or NebraLexer.EXPORT
                or NebraLexer.ASYNC or NebraLexer.AWAIT or NebraLexer.CASE or NebraLexer.ENUM
                or NebraLexer.IMPORT or NebraLexer.MATCH or NebraLexer.MODULE
                or NebraLexer.MUT or NebraLexer.WHEN or NebraLexer.CLASS or NebraLexer.INTERFACE
                or NebraLexer.EXTENDS or NebraLexer.EXTEND or NebraLexer.IMPLEMENTS or NebraLexer.CONSTRUCTOR
                or NebraLexer.STATIC or NebraLexer.NEW or NebraLexer.SUPER
                or NebraLexer.ABSTRACT or NebraLexer.OVERRIDE or NebraLexer.PROTECTED
                or NebraLexer.TYPEOF or NebraLexer.INSTANCEOF or NebraLexer.KEYOF
                or NebraLexer.DEFER or NebraLexer.GUARD or NebraLexer.CONTINUE
                or NebraLexer.TRY or NebraLexer.CATCH or NebraLexer.FINALLY
                => TK_KEYWORD,

            NebraLexer.NORMAL_STRING or NebraLexer.CHAR_STRING or NebraLexer.LONG_STRING
                => TK_STRING,

            NebraLexer.INT or NebraLexer.HEX or NebraLexer.FLOAT or NebraLexer.HEX_FLOAT
                => TK_NUMBER,

            NebraLexer.LONG_COMMENT or NebraLexer.LINE_COMMENT or NebraLexer.SHEBANG
                => TK_COMMENT,

            NebraLexer.AT => TK_DECORATOR,

            _ => -1
        };
    }
}
