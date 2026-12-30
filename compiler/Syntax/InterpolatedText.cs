namespace Nebra.Syntax;

/// <summary>A piece of an interpolated string as offsets into its text: code between braces, or the text around it.</summary>
internal readonly record struct InterpolatedPart(int Start, int End, bool IsCode);

/// <summary>Splits an interpolated string as written, <c>`Hello, {name}`</c>, into text and code.</summary>
internal static class InterpolatedText
{
    /// <summary>
    /// The parts of <paramref name="text"/>, the string with its backticks, in order. Backticks and
    /// the braces around code belong to none.
    /// </summary>
    public static List<InterpolatedPart> Split(string text)
    {
        var parts = new List<InterpolatedPart>();
        var end = TextScanner.EndOfInterpolatedString(text, 1, out var isClosed) - (isClosed ? 1 : 0);
        var textStart = 1;
        var index = 1;
        while (index < end)
        {
            if (text[index] == '\\')
            {
                index = TextScanner.EndOfEscape(text, index);
                continue;
            }

            if (text[index] != '{' || TextScanner.EndOfCode(text, index + 1) is var closing && (closing < 0 || closing >= end))
            {
                index++;
                continue;
            }

            AddText(index);
            parts.Add(new InterpolatedPart(index + 1, closing, true));
            index = textStart = closing + 1;
        }

        AddText(end);
        return parts;

        void AddText(int textEnd)
        {
            if (textEnd > textStart) parts.Add(new InterpolatedPart(textStart, textEnd, false));
        }
    }

    /// <summary>Where <paramref name="text"/> has an opening brace that is neither escaped nor closed and so counts as text.</summary>
    public static IEnumerable<int> UnclosedBraces(string text)
    {
        foreach (var part in Split(text).Where(part => !part.IsCode))
        {
            for (var index = part.Start; index < part.End; index = text[index] == '\\' ? TextScanner.EndOfEscape(text, index) : index + 1)
            {
                if (text[index] == '{') yield return index;
            }
        }
    }
}
