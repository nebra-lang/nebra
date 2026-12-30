namespace Nebra.Doc;

/// <summary>
/// Finds the type at the front of the text of a tag, such as <c>string[]</c> in
/// <c>@param names string[] The names</c>. Both the way Nebra and the way LuaCATS writes types are
/// understood. A single word is only a type when it is one Nebra knows, because the text of a tag
/// may just as well begin with <c>The</c>.
/// </summary>
internal sealed class DocTypeText
{
    private static readonly HashSet<string> Primitives =
    [
        "string", "number", "boolean", "integer", "any", "nil", "void", "never", "unknown", "table",
        "thread", "userdata", "function", "self",
    ];

    private readonly string _text;
    private readonly IReadOnlySet<string> _knownTypes;
    private int _position;

    /// <summary>Whether something was read that is a type and cannot be prose.</summary>
    private bool _isCertain;

    private DocTypeText(string text, IReadOnlySet<string> knownTypes)
    {
        _text = text;
        _knownTypes = knownTypes;
    }

    /// <summary>
    /// Splits <paramref name="text"/> into the type it begins with, or <c>null</c>, and the rest.
    /// </summary>
    /// <param name="knownTypes">The names of the types the code around the comment knows.</param>
    public static (string? Type, string Remainder) Split(string text, IReadOnlySet<string> knownTypes)
    {
        var reader = new DocTypeText(text, knownTypes);
        if (!reader.ReadUnion() || !reader.IsAtBoundary()) return (null, text);

        var rest = text[reader._position..].TrimStart();
        var standsApart = char.IsUpper(text[0]) && (rest.Length == 0 || rest[0] == '#' || rest.StartsWith("- "));
        return reader._isCertain || standsApart ? (text[..reader._position], rest) : (null, text);
    }

    private char Current => _position < _text.Length ? _text[_position] : '\0';

    private bool IsAtBoundary() => _position == _text.Length || char.IsWhiteSpace(Current) || Current is '#' or ',';

    private bool ReadUnion()
    {
        if (!ReadMember()) return false;

        while (true)
        {
            var end = _position;
            SkipSpaces();
            if (!TryRead("|"))
            {
                _position = end;
                return true;
            }

            _isCertain = true;
            SkipSpaces();
            if (!ReadMember()) return false;
        }
    }

    private bool ReadMember()
    {
        if (!ReadPrimary()) return false;

        while (true)
        {
            if (TryRead("?")) continue;

            if (TryRead("[]"))
            {
                _isCertain = true;
            }
            else if (Current == '[')
            {
                if (!ReadBalanced()) return false;
                _isCertain = true;
            }
            else
            {
                return true;
            }
        }
    }

    private bool ReadPrimary()
    {
        switch (Current)
        {
            case '"' or '\'':
                var end = _text.IndexOf(Current, _position + 1);
                if (end < 0) return false;
                _position = end + 1;
                _isCertain = true;
                return true;
            case '(':
                if (!ReadList(')')) return false;
                return !TryReadArrow() || ReadResult();
            case '[':
                return ReadList(']');
            case '{':
                _isCertain = true;
                return ReadBalanced();
            case '.':
                return TryRead("...") && ReadMember();
            case var digit when char.IsAsciiDigit(digit):
                while (char.IsAsciiDigit(Current)) _position++;
                return true;
            default:
                return ReadName();
        }
    }

    private bool ReadName()
    {
        var start = _position;
        while (char.IsLetterOrDigit(Current) || Current == '_' || (Current == '.' && _position + 1 < _text.Length && char.IsLetter(_text[_position + 1])))
            _position++;

        var name = _text[start.._position];
        if (name.Length == 0) return false;

        if (name == "keyof")
        {
            SkipSpaces();
            if (!ReadMember()) return false;
            _isCertain = true;
            return true;
        }

        if (name == "fun" && Current == '(')
        {
            _isCertain = true;
            if (!ReadList(')')) return false;
            if (!TryRead(":")) return true;
            return ReadResult();
        }

        if (Current == '<')
        {
            _isCertain = true;
            return ReadList('>');
        }

        var ownName = name[(name.LastIndexOf('.') + 1)..];
        if (Primitives.Contains(name) || _knownTypes.Contains(name) || (ownName != name && char.IsUpper(ownName[0]))) _isCertain = true;
        return true;
    }

    private bool TryReadArrow()
    {
        var end = _position;
        SkipSpaces();
        if (TryRead("->")) return true;

        _position = end;
        return false;
    }

    private bool ReadResult()
    {
        _isCertain = true;
        SkipSpaces();
        return ReadUnion();
    }

    /// <summary>Reads types up to <paramref name="close"/>, each with the name of a parameter in front or without.</summary>
    private bool ReadList(char close)
    {
        _position++;
        while (true)
        {
            SkipSpaces();
            if (TryRead(close.ToString())) return true;
            if (!ReadListItem()) return false;

            SkipSpaces();
            if (Current == close) continue;
            if (!TryRead(",")) return false;
        }
    }

    private bool ReadListItem()
    {
        var start = _position;
        while (char.IsLetterOrDigit(Current) || Current is '_' or '.') _position++;
        TryRead("?");
        SkipSpaces();
        if (_position > start && TryRead(":"))
        {
            _isCertain = true;
            SkipSpaces();
            return ReadUnion();
        }

        _position = start;
        return ReadUnion() || TryRead("...");
    }

    private bool ReadBalanced()
    {
        var depth = 0;
        for (; _position < _text.Length; _position++)
        {
            if (Current is '{' or '[' or '(') depth++;
            if (Current is '}' or ']' or ')' && --depth == 0)
            {
                _position++;
                return true;
            }
        }

        return false;
    }

    private void SkipSpaces()
    {
        while (char.IsWhiteSpace(Current)) _position++;
    }

    private bool TryRead(string expected)
    {
        if (string.CompareOrdinal(_text, _position, expected, 0, expected.Length) != 0) return false;

        _position += expected.Length;
        return true;
    }
}
