using System.Text;
using System.Text.RegularExpressions;
using Antlr4.Runtime;
using Nebra.Syntax;

namespace Nebra.LPS;

/// <summary>What the cursor stands in.</summary>
public enum CursorPlace
{
    Code,
    Comment,

    /// <summary>The text of a string, outside of the code between the braces of an interpolated one.</summary>
    String
}

/// <summary>
/// The code before the cursor as the lexer reads it, and the texts that complete it far enough for
/// the compiler to say what stands there. While a statement is being typed the parser drops it from
/// the program; with a name written at the cursor it stays, and the compiler types what is before it.
/// </summary>
public sealed partial class CodeAtCursor
{
    /// <summary>The name written at the cursor in the texts to analyse.</summary>
    public const string Placeholder = "__nebraCursor";

    /// <summary>The keywords and operators a value can directly follow.</summary>
    private static readonly HashSet<int> BeforeValue =
    [
        NebraLexer.RETURN, NebraLexer.IF, NebraLexer.ELSEIF, NebraLexer.WHILE, NebraLexer.UNTIL, NebraLexer.AND, NebraLexer.OR,
        NebraLexer.NOT, NebraLexer.IN, NebraLexer.THEN, NebraLexer.DO, NebraLexer.ELSE, NebraLexer.REPEAT, NebraLexer.WHEN,
        NebraLexer.GUARD, NebraLexer.DEFER, NebraLexer.AWAIT, NebraLexer.TYPEOF, NebraLexer.MATCH, NebraLexer.TRY, NebraLexer.FINALLY,
        NebraLexer.CONCAT, NebraLexer.LSHIFT, NebraLexer.DSLASH, NebraLexer.EQ, NebraLexer.NEQ, NebraLexer.LTE, NebraLexer.GTE,
        NebraLexer.QQ, NebraLexer.INC, NebraLexer.DEC, NebraLexer.ANDAND, NebraLexer.OROR, NebraLexer.BANGEQ, NebraLexer.PLUS,
        NebraLexer.MINUS, NebraLexer.STAR, NebraLexer.SLASH, NebraLexer.PERCENT, NebraLexer.CARET, NebraLexer.HASH, NebraLexer.AMP,
        NebraLexer.TILDE, NebraLexer.PIPE, NebraLexer.LT, NebraLexer.GT, NebraLexer.ASSIGN, NebraLexer.BANG, NebraLexer.LBRACK, NebraLexer.SEMI
    ];

    /// <summary>The tokens a type is written with, besides its brackets.</summary>
    private static readonly HashSet<int> TypeParts =
    [
        NebraLexer.NAME, NebraLexer.DOT, NebraLexer.COMMA, NebraLexer.COLON, NebraLexer.QMARK, NebraLexer.PIPE, NebraLexer.AMP, NebraLexer.ARROW,
        NebraLexer.LT, NebraLexer.GT, NebraLexer.NIL
    ];

    private static readonly HashSet<int> Strings =
        [NebraLexer.NORMAL_STRING, NebraLexer.CHAR_STRING, NebraLexer.LONG_STRING, NebraLexer.INTERP_STRING];

    private readonly string _text;
    private readonly int _codeEnd;
    private readonly List<Lexeme> _before;
    private readonly int _lastType;

    private readonly record struct Lexeme(int Type, int Start, int End, int Line);

    private CodeAtCursor(string text, CursorPlace place, int wordStart, int wordEnd, int codeEnd, List<Lexeme> before)
    {
        _lastType = before.Count > 0 && text.IndexOf('\n', before[^1].End, wordStart - before[^1].End) < 0 ? before[^1].Type : TokenConstants.InvalidType;
        _text = text;
        _codeEnd = codeEnd;
        _before = before;
        Place = place;
        WordStart = wordStart;
        WordEnd = wordEnd;
    }

    public CursorPlace Place { get; }

    /// <summary>The offsets of the name or string at the cursor; both the offset of the cursor when it is not at one.</summary>
    public int WordStart { get; }

    public int WordEnd { get; }

    /// <summary>
    /// <paramref name="description"/> with the name at the cursor where the analysed text has the
    /// <see cref="Placeholder"/>, which is a parameter or a class while its name is being typed.
    /// </summary>
    public string AsWritten(string description) => description.Replace(Placeholder, WordEnd > WordStart ? _text[WordStart..WordEnd] : "_");

    /// <summary>Whether the cursor stands in the string that names the module of an import.</summary>
    public bool IsModulePath
    {
        get
        {
            if (Place != CursorPlace.String || _before.Count == 0) return false;

            var last = _before[^1];
            if (last.Type == NebraLexer.IMPORT) return true;
            if (last.Type != NebraLexer.NAME || _text[last.Start..last.End] != "from") return false;

            var first = _before.FindLastIndex(token => token.Type is not (NebraLexer.NAME or NebraLexer.COMMA or NebraLexer.LBRACE or NebraLexer.RBRACE or NebraLexer.STAR or NebraLexer.AS));
            return first >= 0 && _before[first].Type is (NebraLexer.IMPORT or NebraLexer.EXPORT);
        }
    }

    /// <summary>Whether the cursor stands where a member is named after a <c>.</c> or <c>?.</c>.</summary>
    public bool IsAfterDot => _lastType is NebraLexer.DOT or NebraLexer.QDOT;

    /// <summary>Whether the cursor stands after a <c>:</c>, which precedes the name of a method or a type.</summary>
    public bool IsAfterColon => _lastType == NebraLexer.COLON;

    /// <summary>
    /// Whether the member named at the cursor is written to, or could still be: it is followed by
    /// a <c>=</c>, or the value before it starts a statement.
    /// </summary>
    public bool IsAssigned
    {
        get
        {
            if (Next(WordEnd) == '=' && !IsComparison(WordEnd)) return true;
            if (ReceiverStart(_before.Count - 2) is not (>= 0 and var receiver)) return false;
            if (receiver == 0) return true;

            var previous = _before[receiver - 1];
            return previous.Type is NebraLexer.THEN or NebraLexer.DO or NebraLexer.ELSE or NebraLexer.REPEAT or NebraLexer.TRY or NebraLexer.FINALLY
                || previous.Line < _before[receiver].Line && !BeforeValue.Contains(previous.Type)
                    && previous.Type is not (NebraLexer.COMMA or NebraLexer.LPAREN or NebraLexer.LBRACE);
        }
    }

    /// <summary>Whether the cursor stands in the code between the braces of an interpolated string.</summary>
    public bool IsInInterpolation { get; private init; }

    /// <summary>
    /// The code before the name or string at the cursor without its comments, one blank between
    /// tokens that do not touch. The text of a string is masked, so that only code is left to read.
    /// </summary>
    public string CodeBefore
    {
        get
        {
            var code = new StringBuilder();
            for (var i = 0; i < _before.Count; i++)
            {
                var token = _before[i];
                if (i > 0 && _before[i - 1].End < token.Start) code.Append(' ');
                if (Strings.Contains(token.Type)) code.Append('"').Append('_', Math.Max(token.End - token.Start - 2, 0)).Append('"');
                else code.Append(_text, token.Start, token.End - token.Start);
            }

            return code.ToString();
        }
    }

    /// <summary>Whether what follows the cursor ends a list of type arguments and calls what is before it, as in <c>&gt;(1)</c>.</summary>
    public bool IsBeforeCallOfTypeArguments => RestOfTypeArguments().IsMatch(_text[WordEnd.._codeEnd]);

    /// <summary>The offset of the quote that opens the string at the cursor in the line of <paramref name="offset"/>, or null when there is none.</summary>
    public int? OpeningQuote(int offset)
    {
        if (Place != CursorPlace.String || WordStart >= _text.Length || _text[WordStart] is not ('"' or '\'')) return null;
        return _text.IndexOf('\n', WordStart, Math.Max(offset - WordStart, 0)) < 0 ? WordStart : null;
    }

    /// <summary>Whether the cursor stands at the name of an annotation, right behind its <c>@</c>.</summary>
    public bool IsAnnotationName => Place == CursorPlace.Code && _before.Count > 0 && _before[^1].Type == NebraLexer.AT && _before[^1].End == WordStart;

    /// <summary>
    /// The name of the annotation the cursor writes an argument of, the text of its arguments up
    /// to the cursor, and whether the cursor is inside of a table there; null outside of one.
    /// </summary>
    public (string Name, string Arguments, bool IsNested)? AnnotationCall()
    {
        var isNested = false;
        for (var i = _before.Count - 1; i > 1; i--)
        {
            switch (_before[i].Type)
            {
                case NebraLexer.RPAREN or NebraLexer.RBRACK or NebraLexer.RBRACE:
                    i = Opening(i);
                    break;
                case NebraLexer.LBRACE or NebraLexer.LBRACK:
                    isNested = true;
                    break;
                case NebraLexer.LPAREN:
                    var name = _before[i - 1];
                    return _before[i - 2].Type == NebraLexer.AT && _before[i - 2].End == name.Start ? (_text[name.Start..name.End], _text[_before[i].End..WordEnd], isNested) : null;
                case NebraLexer.FUNCTION or NebraLexer.LOCAL or NebraLexer.CLASS or NebraLexer.END or NebraLexer.RETURN or NebraLexer.IF or NebraLexer.DO:
                    return null;
            }
        }

        return null;
    }

    /// <summary>Reads <paramref name="text"/> around the character at <paramref name="offset"/>.</summary>
    public static CodeAtCursor Read(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var (start, end) = (0, text.Length);
        while (true)
        {
            var region = RegionAt(text, start, end, offset);
            if (region.Place == CursorPlace.Code && (region.Start, region.End) != (start, end))
            {
                (start, end) = (region.Start, region.End);
                continue;
            }

            var (wordStart, wordEnd) = region.Place == CursorPlace.Code ? (offset, offset) : (region.Start, region.End);
            if (region.Place == CursorPlace.Code)
            {
                while (wordStart > start && IsNameCharacter(text[wordStart - 1])) wordStart--;
                while (wordEnd < end && IsNameCharacter(text[wordEnd])) wordEnd++;
            }

            return new CodeAtCursor(text, region.Place, wordStart, wordEnd, end, Lex(text, start, wordStart)) { IsInInterpolation = start > 0 };
        }
    }

    /// <summary>
    /// Whether a type is written after the <c>:</c> at the cursor rather than the name of a method:
    /// the name before it is being declared, or the program parses with a type there.
    /// </summary>
    public bool IsAnnotation
    {
        get
        {
            if (!IsAfterColon) return false;
            if (ReceiverStart(_before.Count - 2) is not (>= 0 and var receiver) || !IsValueStart(receiver)) return true;
            return Next(WordEnd) is not ('(' or '"' or '\'' or '`' or '{') && Completed(WordStart, WordStart, WordEnd, Placeholder).Repaired() != null;
        }
    }

    /// <summary>
    /// The texts with a value written at the cursor in place of the name there: in the statement as
    /// it is, in the statement finished behind the cursor, and as the only thing on the line for a
    /// statement too unfinished to have one. Where only a value can stand it is a name of its own,
    /// which the compiler tells the expected type of.
    /// </summary>
    public IEnumerable<CompletedSource> WithValue()
    {
        if (IsWhereValueStands)
        {
            yield return Completed(WordStart, WordStart, WordEnd, Placeholder);
            foreach (var ending in Endings()) yield return Completed(WordStart, WordStart, WordEnd, Placeholder + ending);
        }

        var isComplete = Next(WordEnd) is '(' or '=' or '.' or ':' or '[' or ',' or '?' or '"' or '\'' or '`' or '{';
        yield return Completed(WordStart, WordStart, WordEnd, isComplete && !IsComparison(WordEnd) ? Placeholder : Placeholder + "()");
        yield return OnItsOwnLine(WordStart, WordStart, "()");
    }

    /// <summary>Whether what is before the cursor has to go on with a value, so that no statement can start there.</summary>
    private bool IsWhereValueStands
    {
        get
        {
            if (_before.Count == 0) return false;

            var last = _before.Count - 1;
            if (IsMemberName(last)) return false;
            if (_before[last].Type == NebraLexer.THEN) return IsInMatch(last);
            if (_before[last].Type == NebraLexer.ELSE) return _before.Exists(token => token.Type == NebraLexer.GUARD && token.Line == _before[last].Line);
            return _before[last].Type is NebraLexer.COMMA or NebraLexer.LPAREN or NebraLexer.LBRACE or NebraLexer.CASE
                || BeforeValue.Contains(_before[last].Type)
                    && _before[last].Type is not (NebraLexer.DO or NebraLexer.REPEAT or NebraLexer.TRY or NebraLexer.FINALLY or NebraLexer.DEFER or NebraLexer.SEMI);
        }
    }

    /// <summary>
    /// What a statement that ends at the cursor can lack: the brackets that are still open in it and
    /// the rest of the head of an <c>if</c>, a loop or an arm of a <c>match</c>, with and without the
    /// end of its block.
    /// </summary>
    private IEnumerable<string> Endings()
    {
        var brackets = "";
        for (var i = _before.Count - 1; i >= 0; i--)
        {
            if (IsMemberName(i)) continue;

            switch (_before[i].Type)
            {
                case NebraLexer.RPAREN or NebraLexer.RBRACK or NebraLexer.RBRACE:
                    i = Opening(i);
                    break;
                case NebraLexer.LPAREN:
                    brackets += ")";
                    break;
                case NebraLexer.LBRACK:
                    brackets += "]";
                    break;
                case NebraLexer.LBRACE:
                    brackets += "}";
                    break;
                case NebraLexer.IF:
                    return [brackets + " then end", brackets + " then"];
                case NebraLexer.ELSEIF:
                    return [brackets + " then", brackets + " then end"];
                case NebraLexer.CASE:
                    return [brackets + " then", brackets + " then end", brackets + " then nil end"];
                case NebraLexer.WHILE or NebraLexer.IN:
                    return [brackets + " do end", brackets + " do"];
                case NebraLexer.FUNCTION or NebraLexer.CONSTRUCTOR:
                    return [brackets, brackets + " end"];
                case NebraLexer.THEN when !IsInMatch(i):
                case NebraLexer.LOCAL or NebraLexer.RETURN or NebraLexer.DO or NebraLexer.ELSE or NebraLexer.REPEAT or NebraLexer.UNTIL or NebraLexer.END or NebraLexer.SEMI or NebraLexer.MATCH or NebraLexer.GUARD:
                    return [brackets, brackets + " end"];
            }

            if (i < 0) break;
        }

        return [brackets];
    }

    /// <summary>
    /// The texts with a type written at the cursor: in the declaration as it is, as the type of the
    /// last parameter of a function without its end, and as that of a variable on a line of its own.
    /// </summary>
    public IEnumerable<CompletedSource> WithType()
    {
        yield return Completed(WordStart, WordStart, WordEnd, Placeholder);
        yield return Completed(WordStart, WordStart, WordEnd, Placeholder + ")");
        yield return Completed(WordStart, WordStart, WordEnd, Placeholder + ") end");
        yield return OnItsOwnLine(WordStart, WordStart, "", "local _: ");
    }

    /// <summary>
    /// The texts in which the cursor names a member of the value before it: in the statement as it
    /// is, and with the value on a line of its own for a statement too unfinished to hold it.
    /// </summary>
    public IEnumerable<CompletedSource> WithMember()
    {
        var receiver = ReceiverStart(_before.Count - 2);
        var start = receiver >= 0 ? _before[receiver].Start : WordStart;
        var next = Next(WordEnd);
        var isComplete = next is '(' or '=' or '"' or '\'' or '`' or '{' || !IsAfterColon && next is '.' or ':' or '[' or ',' or '?' or '!';
        yield return Completed(start, WordStart, WordEnd, isComplete && !IsComparison(WordEnd) ? Placeholder : Placeholder + "()");
        if (receiver >= 0) yield return OnItsOwnLine(start, WordStart, "()");
    }

    /// <summary>
    /// The call the cursor writes an argument of, or null when it is not inside the parentheses of
    /// one: the brackets of a table or an index and a parenthesis around a value are looked past.
    /// </summary>
    public ArgumentAtCursor? Argument()
    {
        var start = -1;
        var index = 0;
        var nesting = 0;
        var blocks = 0;
        for (var i = _before.Count - 1; i >= 0; i--)
        {
            if (IsMemberName(i)) continue;

            switch (_before[i].Type)
            {
                case NebraLexer.RPAREN or NebraLexer.RBRACK or NebraLexer.RBRACE:
                    i = Opening(i);
                    if (i < 0) return null;
                    break;
                case NebraLexer.END or NebraLexer.UNTIL:
                    blocks++;
                    break;
                case NebraLexer.FUNCTION or NebraLexer.IF or NebraLexer.DO or NebraLexer.TRY or NebraLexer.REPEAT:
                    if (blocks-- == 0) return null;
                    break;
                case NebraLexer.MATCH when blocks > 0:
                    blocks--;
                    break;
                case NebraLexer.LOCAL or NebraLexer.RETURN or NebraLexer.THEN or NebraLexer.ELSE when blocks == 0 && !IsInMatch(i):
                    return null;
                case NebraLexer.COMMA when blocks == 0:
                    if (start < 0) start = _before[i].End;
                    index++;
                    break;
                case NebraLexer.LPAREN when CalleeStart(i) is >= 0 and var callee:
                    return new ArgumentAtCursor(this, _before[callee].Start, start < 0 ? _before[i].End : start, index, nesting) { MissingSeparator = MissingSeparator(callee, i) };
                case NebraLexer.LPAREN when i > 0 && !StartsGroup(i):
                    return null;
                case NebraLexer.LPAREN or NebraLexer.LBRACE or NebraLexer.LBRACK:
                    (start, index) = (-1, 0);
                    nesting++;
                    break;
            }
        }

        return null;
    }

    /// <summary>
    /// The end of the line above a value in parentheses that is to be called at <paramref name="open"/> and calls that
    /// line instead, or null when there is none after the token <paramref name="callee"/>.
    /// </summary>
    private int? MissingSeparator(int callee, int open)
    {
        for (var i = open - 1; i > callee; i--)
        {
            if (_before[i].Type is not (NebraLexer.RPAREN or NebraLexer.RBRACK or NebraLexer.RBRACE)) continue;

            i = Opening(i);
            if (i > callee && _before[i].Type == NebraLexer.LPAREN && _before[i - 1].Line < _before[i].Line) return _before[i - 1].End;
        }

        return null;
    }

    /// <summary>
    /// The texts in which the argument at the cursor is a name of its own and the call is closed
    /// behind it: in the statement as it is, and with the call on a line of its own.
    /// </summary>
    internal IEnumerable<CompletedSource> WithArgument(ArgumentAtCursor argument)
    {
        yield return Closing(WordEnd, argument.Nesting) is >= 0 and var close
            ? Completed(argument.CalleeStart, argument.Start, close, Placeholder)
            : Completed(argument.CalleeStart, argument.Start, Math.Min(LineEnd(WordEnd), _codeEnd), Placeholder + ")");
        yield return OnItsOwnLine(argument.CalleeStart, argument.Start, ")");
    }

    /// <summary>The text with <paramref name="written"/> from <paramref name="start"/> to <paramref name="end"/>; the code at the cursor begins at <paramref name="codeStart"/>.</summary>
    private CompletedSource Completed(int codeStart, int start, int end, string written)
    {
        return new CompletedSource(Before(codeStart) + _text[codeStart..start] + written + _text[end..], LineAt(codeStart), LineAt(start));
    }

    /// <summary>
    /// The text with the lines from <paramref name="start"/> to the cursor holding nothing but the
    /// code from there to <paramref name="end"/> and the placeholder.
    /// </summary>
    private CompletedSource OnItsOwnLine(int start, int end, string after, string before = "")
    {
        var lineStart = start == 0 ? 0 : _text.LastIndexOf('\n', start - 1) + 1;
        return new CompletedSource(Before(start)[..lineStart] + before + _text[start..end] + Placeholder + after + _text[LineEnd(WordEnd)..], LineAt(start), LineAt(end));
    }

    /// <summary>
    /// The text before the code at the cursor. A <c>.</c> or <c>:</c> at the end of the line above
    /// is left out, since it would make this code the member that is not written there yet.
    /// </summary>
    private string Before(int start)
    {
        var index = _before.FindLastIndex(token => token.End <= start);
        if (index < 0 || !NamesMemberBelow(index, start)) return _text[..start];

        var token = _before[index];
        return _text[..token.Start] + new string(' ', token.End - token.Start) + _text[token.End..start];
    }

    private bool NamesMemberBelow(int index, int start)
    {
        return _before[index].Type is NebraLexer.DOT or NebraLexer.QDOT or NebraLexer.COLON && _text.AsSpan(_before[index].End, start - _before[index].End).Contains('\n');
    }

    private int LineAt(int offset) => _text.AsSpan(0, offset).Count('\n') + 1;

    /// <summary>
    /// The first of the tokens that make up the value ending with the token <paramref name="last"/>:
    /// a name, <c>self</c>, a <c>new</c> or a value in parentheses with every member, call and index
    /// after it. Negative when no value ends there.
    /// </summary>
    private int ReceiverStart(int last)
    {
        var index = last;
        while (index >= 0)
        {
            if (_before[index].Type == NebraLexer.BANG)
            {
                index--;
                continue;
            }

            if (IsName(index))
            {
                if (index > 0 && _before[index - 1].Type is NebraLexer.DOT or NebraLexer.QDOT or NebraLexer.COLON && !NamesMemberBelow(index - 1, _before[index].Start))
                {
                    index -= 2;
                    continue;
                }

                return index > 0 && _before[index - 1].Type == NebraLexer.NEW ? index - 1 : index;
            }

            if (Strings.Contains(_before[index].Type))
            {
                index--;
                if (index < 0 || !EndsValue(index)) return -1;
                continue;
            }

            if (_before[index].Type is not (NebraLexer.RPAREN or NebraLexer.RBRACK or NebraLexer.RBRACE)) return -1;

            var open = Opening(index);
            if (open < 0) return -1;

            var before = open > 0 && _before[open - 1].Type == NebraLexer.QMARK ? open - 2 : open - 1;
            if (before >= 0 && EndsValue(before) && !EndsFunctionHead(before, _before[open].Line))
            {
                index = before;
                continue;
            }

            return _before[index].Type == NebraLexer.RPAREN && (before < 0 || _before[before].Type != NebraLexer.FUNCTION) ? open : -1;
        }

        return -1;
    }

    /// <summary>The first token of what the parenthesis at <paramref name="open"/> calls, negative when it does not open the arguments of a call.</summary>
    private int CalleeStart(int open)
    {
        var last = open > 0 && _before[open - 1].Type == NebraLexer.QMARK ? open - 2 : open - 1;
        if (last < 0 || !EndsValue(last)) return -1;

        var start = ReceiverStart(last);
        return start >= 0 && IsValueStart(start) ? start : -1;
    }

    /// <summary>
    /// Whether the token at <paramref name="index"/> starts a value rather than the name of a
    /// declaration: <c>name</c> in <c>local name:</c>, <c>function f(name:</c> or <c>{ name:</c> of a
    /// table type is none.
    /// </summary>
    private bool IsValueStart(int index)
    {
        if (index == 0) return true;

        var previous = _before[index - 1];
        if (previous.Line < _before[index].Line && previous.Type is not (NebraLexer.COMMA or NebraLexer.LPAREN or NebraLexer.LBRACE)) return true;
        if (BeforeValue.Contains(previous.Type)) return true;
        if (previous.Type is not (NebraLexer.COMMA or NebraLexer.LPAREN or NebraLexer.LBRACE)) return EndsValue(index - 1) && previous.Type != NebraLexer.NAME;

        var open = previous.Type == NebraLexer.COMMA ? EnclosingBracket(index - 1) : index - 1;
        if (open < 0) return _before.Take(index).LastOrDefault(token => token.Line == previous.Line && token.Type is NebraLexer.LOCAL or NebraLexer.ASSIGN).Type != NebraLexer.LOCAL;
        if (open == 0) return true;

        return _before[open].Type switch
        {
            NebraLexer.LBRACE => _before[open - 1].Type is not (NebraLexer.COLON or NebraLexer.PIPE or NebraLexer.ARROW or NebraLexer.LT),
            NebraLexer.LPAREN => !OpensParameters(open),
            _ => true,
        };
    }

    /// <summary>Whether the parenthesis at <paramref name="open"/> starts the parameters of a function being declared.</summary>
    private bool OpensParameters(int open)
    {
        var last = BeforeTypeParameters(open);
        if (last < 0) return false;
        if (_before[last].Type is NebraLexer.FUNCTION or NebraLexer.CONSTRUCTOR or NebraLexer.CATCH && !IsMemberName(last)) return true;
        if (_before[last].Type == NebraLexer.COLON) return true;
        if (!EndsValue(last)) return false;

        var start = ReceiverStart(last);
        return start > 0 && !IsValueStart(start);
    }

    /// <summary>
    /// Whether the token at <paramref name="index"/> is the last one of the parameters or the return type of a function
    /// whose body begins on the line <paramref name="line"/>. A parenthesis there starts a value and calls nothing.
    /// </summary>
    private bool EndsFunctionHead(int index, int line)
    {
        if (_before[index].Line >= line) return false;

        for (var i = index; i > 0; i--)
        {
            if (_before[i].Type is NebraLexer.RPAREN or NebraLexer.RBRACK or NebraLexer.RBRACE)
            {
                var close = i;
                i = Opening(close);
                if (i <= 0) return false;
                if (_before[i].Type == NebraLexer.LPAREN && FollowsFunctionName(i)) return close == index || _before[close + 1].Type == NebraLexer.COLON;
            }
            else if (!TypeParts.Contains(_before[i].Type))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Whether <c>function</c> with or without a name, or <c>constructor</c>, stands before the parenthesis at <paramref name="open"/>.</summary>
    private bool FollowsFunctionName(int open)
    {
        var last = BeforeTypeParameters(open);
        while (last > 1 && IsMemberName(last)) last -= 2;
        if (last > 0 && _before[last].Type == NebraLexer.NAME) last--;
        return last >= 0 && _before[last].Type is NebraLexer.FUNCTION or NebraLexer.CONSTRUCTOR;
    }

    /// <summary>The token before the parenthesis at <paramref name="open"/>, looking past type parameters such as <c>&lt;Item extends Shape&gt;</c>.</summary>
    private int BeforeTypeParameters(int open)
    {
        if (_before[open - 1].Type != NebraLexer.GT) return open - 1;

        var depth = 0;
        for (var i = open - 1; i >= 0; i--)
        {
            if (_before[i].Type == NebraLexer.GT) depth++;
            else if (_before[i].Type == NebraLexer.LT && --depth == 0) return i - 1;
        }

        return -1;
    }

    /// <summary>Whether the parenthesis at <paramref name="open"/> stands around a value instead of holding what is given to one.</summary>
    private bool StartsGroup(int open)
    {
        return BeforeValue.Contains(_before[open - 1].Type)
            || _before[open - 1].Type is NebraLexer.LPAREN or NebraLexer.LBRACE or NebraLexer.COMMA or NebraLexer.CASE;
    }

    /// <summary>Whether the token at <paramref name="index"/> belongs to a <c>match</c> used as a value, which can be an argument.</summary>
    private bool IsInMatch(int index)
    {
        return _before[index].Type == NebraLexer.THEN
            && _before.Take(index).Reverse().TakeWhile(token => token.Type is not (NebraLexer.IF or NebraLexer.ELSEIF)).Any(token => token.Type == NebraLexer.CASE);
    }

    private int EnclosingBracket(int index)
    {
        for (var i = index; i >= 0; i--)
        {
            if (_before[i].Type is NebraLexer.RPAREN or NebraLexer.RBRACK or NebraLexer.RBRACE) i = Opening(i);
            else if (_before[i].Type is NebraLexer.LPAREN or NebraLexer.LBRACK or NebraLexer.LBRACE) return i;
            if (i < 0) break;
        }

        return -1;
    }

    /// <summary>The bracket the one at <paramref name="close"/> closes, or a negative number.</summary>
    private int Opening(int close)
    {
        var depth = 0;
        for (var i = close; i >= 0; i--)
        {
            if (_before[i].Type is NebraLexer.RPAREN or NebraLexer.RBRACK or NebraLexer.RBRACE) depth++;
            else if (_before[i].Type is NebraLexer.LPAREN or NebraLexer.LBRACK or NebraLexer.LBRACE && --depth == 0) return i;
        }

        return -1;
    }

    /// <summary>
    /// The offset of the parenthesis closing the one that is open at <paramref name="offset"/> with
    /// <paramref name="nesting"/> brackets inside it, or a negative number.
    /// </summary>
    private int Closing(int offset, int nesting)
    {
        var depth = nesting;
        foreach (var token in Lex(_text, offset, _codeEnd))
        {
            if (token.Type is NebraLexer.LPAREN or NebraLexer.LBRACK or NebraLexer.LBRACE) depth++;
            else if (token.Type is NebraLexer.RPAREN or NebraLexer.RBRACK or NebraLexer.RBRACE && depth-- == 0) return token.Type == NebraLexer.RPAREN ? token.Start : -1;
        }

        return -1;
    }

    private bool EndsValue(int index)
    {
        return IsName(index)
            || _before[index].Type is NebraLexer.RPAREN or NebraLexer.RBRACK or NebraLexer.RBRACE or NebraLexer.BANG or NebraLexer.SUPER
            || Strings.Contains(_before[index].Type);
    }

    private bool IsName(int index) => _before[index].Type is NebraLexer.NAME or NebraLexer.SUPER || IsMemberName(index);

    /// <summary>Whether the token is the name of a member, which a keyword can be.</summary>
    private bool IsMemberName(int index)
    {
        return index > 0
            && _before[index - 1].Type is NebraLexer.DOT or NebraLexer.QDOT or NebraLexer.COLON
            && IsNameCharacter(_text[_before[index].Start])
            && !char.IsDigit(_text[_before[index].Start]);
    }

    /// <summary>The next character of the line after <paramref name="offset"/> that is not blank.</summary>
    private char? Next(int offset)
    {
        while (offset < _codeEnd && _text[offset] is ' ' or '\t') offset++;
        return offset < _codeEnd ? _text[offset] : null;
    }

    private bool IsComparison(int offset)
    {
        return _text.AsSpan(offset, _codeEnd - offset).TrimStart(" \t").StartsWith("==");
    }

    private int LineEnd(int offset)
    {
        var end = _text.IndexOf('\n', offset);
        return end < 0 ? _text.Length : end;
    }

    /// <summary>
    /// The comment or string around <paramref name="offset"/> in the code from <paramref name="start"/>
    /// to <paramref name="end"/>. Code is given back as it came, or as the part of it between the
    /// braces of an interpolated string.
    /// </summary>
    private static (CursorPlace Place, int Start, int End) RegionAt(string text, int start, int end, int offset)
    {
        foreach (var token in Lex(text, start, end, withComments: true))
        {
            if (token.Start >= offset) break;
            if (offset > token.End) continue;

            var isClosed = IsClosed(text, token);
            if (offset == token.End && isClosed) continue;

            switch (token.Type)
            {
                case NebraLexer.LINE_COMMENT or NebraLexer.SHEBANG or NebraLexer.LONG_COMMENT:
                    return (CursorPlace.Comment, token.Start, token.End);
                case NebraLexer.INTERP_STRING:
                    return InInterpolation(text, token.Start, isClosed ? token.End - 1 : Math.Max(TextScanner.EndOfLine(text, token.Start), offset), offset);
                case NebraLexer.NORMAL_STRING or NebraLexer.CHAR_STRING or NebraLexer.LONG_STRING:
                    return (CursorPlace.String, token.Start, token.End);
            }
        }

        return (CursorPlace.Code, start, end);
    }

    /// <summary>Whether the code goes on right behind <paramref name="token"/>, which is not the case for a line comment or a string without its end.</summary>
    private static bool IsClosed(string text, Lexeme token)
    {
        var written = text[token.Start..token.End];
        var isClosed = true;
        switch (token.Type)
        {
            case NebraLexer.LINE_COMMENT or NebraLexer.SHEBANG:
                return false;
            case NebraLexer.NORMAL_STRING or NebraLexer.CHAR_STRING:
                TextScanner.EndOfString(written, 1, written[0], out isClosed);
                break;
            case NebraLexer.INTERP_STRING:
                TextScanner.EndOfInterpolatedString(written, 1, out isClosed);
                break;
            case NebraLexer.LONG_STRING or NebraLexer.LONG_COMMENT:
                var bracket = token.Type == NebraLexer.LONG_COMMENT ? 2 : 0;
                var level = TextScanner.LongBracketLevel(written, bracket);
                TextScanner.EndOfLongBracket(written, bracket + level + 2, level, out isClosed);
                break;
        }

        return isClosed;
    }

    /// <summary>
    /// What <paramref name="offset"/> is in, of an interpolated string whose text ends at
    /// <paramref name="end"/>: its text, or the code behind a brace, closed or not.
    /// </summary>
    private static (CursorPlace Place, int Start, int End) InInterpolation(string text, int start, int end, int offset)
    {
        var written = text[..end];
        for (var index = start + 1; index < offset;)
        {
            if (written[index] != '{')
            {
                index = written[index] == '\\' ? TextScanner.EndOfEscape(written, index) : index + 1;
                continue;
            }

            var closing = TextScanner.EndOfCode(written, index + 1) is >= 0 and var found ? found : end;
            if (offset <= closing) return (CursorPlace.Code, index + 1, closing);
            index = closing + 1;
        }

        return (CursorPlace.String, start, end);
    }

    private static List<Lexeme> Lex(string text, int start, int end, bool withComments = false)
    {
        var lexer = new NebraLexer(new AntlrInputStream(text[start..end]));
        lexer.RemoveErrorListeners();
        return lexer.GetAllTokens()
            .Where(token => withComments || token.Channel == TokenConstants.DefaultChannel)
            .Select(token => new Lexeme(token.Type, start + token.StartIndex, start + token.StopIndex + 1, token.Line))
            .ToList();
    }

    [GeneratedRegex(@"^[\w\s,.|?\[\]]*>\s*\(")]
    private static partial Regex RestOfTypeArguments();

    private static bool IsNameCharacter(char character) => char.IsLetterOrDigit(character) || character == '_';
}

/// <summary>
/// An argument being written: where what is called starts, where the argument starts, which one it
/// is, counted from zero, and how many brackets are open inside of it at the cursor.
/// </summary>
public sealed record ArgumentAtCursor(CodeAtCursor Code, int CalleeStart, int Start, int Index, int Nesting)
{
    /// <summary>The texts in which the call is complete, with <see cref="CodeAtCursor.Placeholder"/> as this argument.</summary>
    public IEnumerable<CompletedSource> Texts => Code.WithArgument(this);

    /// <summary>
    /// The offset of a <c>;</c> that makes the line the call is written on a statement of its own. A line that starts
    /// with <c>(</c> calls the value the line above ends with, which is seldom meant. Null for every other call.
    /// </summary>
    public int? MissingSeparator { get; init; }
}
