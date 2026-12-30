namespace Nebra.LPS;

/// <summary>
/// Where a type is written at the cursor: after a <c>:</c>, <c>-&gt;</c>, <c>extends</c>,
/// <c>implements</c>, <c>keyof</c>, <c>as</c> or <c>is</c>, inside the type arguments of a generic
/// type or a call, the parameters of a function type, the key of a map or a union.
/// <see cref="KeysOf"/> names the type whose field names are wanted there: the target of
/// <c>Pick&lt;User, |&gt;</c>, <c>Omit&lt;User, |&gt;</c> or <c>User[|]</c>.
/// </summary>
public sealed record TypePositionAtCursor(string? KeysOf)
{
    private static readonly TypePositionAtCursor Plain = new((string?)null);

    private static readonly HashSet<string> TypeKeywords = new(StringComparer.Ordinal) { "extends", "extend", "implements", "keyof", "as", "is", "instanceof" };

    private static readonly HashSet<string> Declaring = new(StringComparer.Ordinal) { "function", "class", "interface", "contract", "method" };

    private static readonly HashSet<string> KeyedUtilities = new(StringComparer.Ordinal) { "Pick", "Omit" };

    /// <summary>
    /// The type position at the cursor of <paramref name="code"/>, or <c>null</c> where no type is
    /// written. The name or string being typed there is part of the type. What <paramref name="isGeneric"/>
    /// knows as a function or type with type parameters is not compared by a <c>&lt;</c> behind it.
    /// </summary>
    public static TypePositionAtCursor? Find(CodeAtCursor code, Func<string, bool> isGeneric)
    {
        var text = code.CodeBefore;
        return Before(text, text.Length) ?? OfCall(text, code.IsBeforeCallOfTypeArguments, isGeneric);
    }

    /// <summary>The type arguments written for a call or a <c>new</c>, as in <c>first&lt;|&gt;(list)</c>.</summary>
    private static TypePositionAtCursor? OfCall(string text, bool isClosedCall, Func<string, bool> isGeneric)
    {
        var end = SkipBlanks(text, text.Length);
        if (end == 0) return null;

        var open = text[end - 1] switch
        {
            '<' => end - 1,
            ',' or '|' => OpenBracket(text, end - 1),
            _ => -1,
        };
        if (open < 0 || text[open] != '<') return null;

        var nameEnd = SkipBlanks(text, open);
        var nameStart = WordStart(text, nameEnd);
        if (nameStart == nameEnd) return null;

        var before = WordBefore(text, PathStart(text, nameStart));
        if (Declaring.Contains(before)) return null;
        return isClosedCall || before == "new" || isGeneric(text[nameStart..nameEnd]) ? Plain : null;
    }

    /// <summary>The start of the path, such as <c>shapes.Box:</c>, before the name at <paramref name="nameStart"/>.</summary>
    private static int PathStart(string text, int nameStart)
    {
        while (nameStart > 0 && (IsNameChar(text[nameStart - 1]) || text[nameStart - 1] is '.' or ':')) nameStart--;
        return nameStart;
    }

    private static string WordBefore(string text, int position)
    {
        var end = SkipBlanks(text, position);
        return text[WordStart(text, end)..end];
    }

    private static int WordStart(string text, int end)
    {
        var start = end;
        while (start > 0 && IsNameChar(text[start - 1])) start--;
        return start;
    }

    /// <summary>Whether a type starts at <paramref name="position"/>, judged by the text before it.</summary>
    private static TypePositionAtCursor? Before(string text, int position)
    {
        var end = SkipBlanks(text, position);
        if (end == 0) return null;

        var last = text[end - 1];
        if (last == '>' && end >= 2 && text[end - 2] == '-') return Plain;
        if (last == ':') return end >= 2 && text[end - 2] == ':' ? null : Plain;

        if (last == '.' && end >= 3 && text[(end - 3)..end] == "...") return Before(text, end - 3) != null ? Plain : null;

        if (IsNameChar(last))
        {
            var wordStart = WordStart(text, end);
            var word = text[wordStart..end];
            if (wordStart > 0 && text[wordStart - 1] == '.') return null;
            return TypeKeywords.Contains(word) || word == "super" && EndsWith(text, wordStart, '?') ? Plain : null;
        }

        return last switch
        {
            '|' when end < 2 || text[end - 2] != '|' => Before(text, OperandStart(text, end - 1)),
            '<' => GenericArgument(text, end - 1, 0),
            '(' => Before(text, end - 1) != null ? Plain : null,
            '[' => IndexedAccess(text, end - 1),
            ',' => ListEntry(text, end - 1),
            _ => null,
        };
    }

    /// <summary>
    /// The type argument <paramref name="index"/> of the generic type whose <c>&lt;</c> sits at
    /// <paramref name="open"/>, when that type is itself written in a type position.
    /// </summary>
    private static TypePositionAtCursor? GenericArgument(string text, int open, int index)
    {
        var nameEnd = SkipBlanks(text, open);
        var nameStart = WordStart(text, nameEnd);
        if (nameStart == nameEnd || Declaring.Contains(WordBefore(text, PathStart(text, nameStart))) || Before(text, nameStart) == null) return null;

        var name = text[nameStart..nameEnd];
        if (index != 1 || !KeyedUtilities.Contains(name)) return Plain;

        var firstArgumentEnd = DepthZeroComma(text, open + 1);
        return new TypePositionAtCursor(firstArgumentEnd > open ? text[(open + 1)..firstArgumentEnd].Trim() : null);
    }

    /// <summary>An entry after a <c>,</c>: a type argument, a parameter of a function type, or a further interface of a class.</summary>
    private static TypePositionAtCursor? ListEntry(string text, int comma)
    {
        var open = OpenBracket(text, comma);
        if ((open < 0 || text[open] != '<') && IsInHeritage(text, comma)) return Plain;
        if (open < 0) return null;

        return text[open] switch
        {
            '<' => GenericArgument(text, open, CountDepthZeroCommas(text, open + 1, comma + 1)),
            '(' => Before(text, open) != null ? Plain : null,
            _ => null,
        };
    }

    /// <summary>Whether the list ending at <paramref name="comma"/> names what a class or an interface extends or implements.</summary>
    private static bool IsInHeritage(string text, int comma)
    {
        while (true)
        {
            var start = OperandStart(text, comma);
            if (start == SkipBlanks(text, comma)) return false;
            if (WordBefore(text, start) is "implements" or "extends") return true;
            if (!EndsWith(text, start, ',')) return false;

            comma = SkipBlanks(text, start) - 1;
        }
    }

    /// <summary>
    /// <c>T[</c> in a type position: the field names of <c>T</c> go there. After the brace of a
    /// table type it is the type of the keys of a map.
    /// </summary>
    private static TypePositionAtCursor? IndexedAccess(string text, int open)
    {
        if (EndsWith(text, open, '{')) return Before(text, SkipBlanks(text, open) - 1) != null ? Plain : null;

        var targetEnd = SkipBlanks(text, open);
        var targetStart = OperandStart(text, targetEnd);
        if (targetStart == targetEnd || Before(text, targetStart) == null) return null;

        var target = text[targetStart..targetEnd];
        return target.All(IsNameChar) ? new TypePositionAtCursor(target) : Plain;
    }

    /// <summary>The start of the union member or operand ending just before <paramref name="end"/>.</summary>
    private static int OperandStart(string text, int end)
    {
        var position = SkipBlanks(text, end);
        var depth = 0;
        while (position > 0)
        {
            var character = text[position - 1];
            if (character is ')' or ']' or '}' or '>') depth++;
            else if (character is '(' or '[' or '{' or '<')
            {
                if (depth == 0) break;
                depth--;
            }
            else if (depth == 0 && !IsNameChar(character) && character is not ('"' or '\'' or '.' or '?' or '-')) break;

            position--;
        }

        return position;
    }

    /// <summary>The offset of the innermost bracket left open before <paramref name="end"/>, or -1.</summary>
    private static int OpenBracket(string text, int end)
    {
        var depth = 0;
        for (var i = end - 1; i >= 0; i--)
        {
            switch (text[i])
            {
                case ')' or ']' or '}':
                    depth++;
                    break;
                case '>' when i == 0 || text[i - 1] != '-':
                    depth++;
                    break;
                case '(' or '[' or '{' or '<':
                    if (depth == 0) return i;
                    depth--;
                    break;
            }
        }

        return -1;
    }

    private static int DepthZeroComma(string text, int start)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(' or '[' or '{' or '<':
                    depth++;
                    break;
                case '>' when i > 0 && text[i - 1] == '-':
                    break;
                case ')' or ']' or '}' or '>':
                    if (depth == 0) return i;
                    depth--;
                    break;
                case ',' when depth == 0:
                    return i;
            }
        }

        return text.Length;
    }

    private static int CountDepthZeroCommas(string text, int start, int end)
    {
        var count = 0;
        for (var i = start; i < end; i = DepthZeroComma(text, i) + 1)
        {
            var comma = DepthZeroComma(text, i);
            if (comma >= end || text[comma] != ',') break;
            count++;
        }

        return count;
    }

    private static bool EndsWith(string text, int end, char character) => SkipBlanks(text, end) is > 0 and var last && text[last - 1] == character;

    private static int SkipBlanks(string text, int end)
    {
        while (end > 0 && char.IsWhiteSpace(text[end - 1])) end--;
        return end;
    }

    private static bool IsNameChar(char character) => char.IsLetterOrDigit(character) || character == '_';
}
