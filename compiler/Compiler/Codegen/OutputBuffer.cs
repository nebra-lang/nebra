using System.Text;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// Generated Lua under construction, together with the source line each of its lines comes from,
/// which it keeps when it is appended to another buffer.
/// </summary>
public sealed class OutputBuffer
{
    private readonly StringBuilder _text = new();
    private readonly List<(int GeneratedLine, int SourceLine)> _sourceLines = [];
    private int _marked;

    public int Length => _text.Length;

    /// <summary>The number of line breaks written so far, which is the index of the line being written.</summary>
    public int Line { get; private set; }

    /// <summary>Whether the text holds statements that declare variables for the statement after them.</summary>
    public bool DeclaresLocals => DeclaredLocals > 0;

    /// <summary>How many local variables the statements declare for the expression they belong to.</summary>
    public int DeclaredLocals { get; set; }

    public IReadOnlyList<(int GeneratedLine, int SourceLine)> SourceLines => _sourceLines;

    public char this[int index] => _text[index];

    public void Append(string text)
    {
        _text.Append(text);
        foreach (var character in text)
        {
            if (character == '\n') Line++;
        }
    }

    public void Append(OutputBuffer other)
    {
        foreach (var (generatedLine, sourceLine) in other._sourceLines)
            AddSourceLine(Line + generatedLine, sourceLine);
        _text.Append(other._text);
        Line += other.Line;
    }

    /// <summary>
    /// Puts whole lines in front of the line starting at <paramref name="index"/>, the
    /// <paramref name="line"/>th of the text. They come from <paramref name="sourceLine"/>, or count
    /// as coming from where the line before does.
    /// </summary>
    public void Insert(int index, int line, string text, int? sourceLine = null)
    {
        var lines = text.Count(character => character == '\n');
        var next = _sourceLines.Count;
        while (next > 0 && _sourceLines[next - 1].GeneratedLine >= line)
        {
            next--;
            _sourceLines[next] = (_sourceLines[next].GeneratedLine + lines, _sourceLines[next].SourceLine);
        }

        if (sourceLine != null) _sourceLines.Insert(next, (line, sourceLine.Value));
        _text.Insert(index, text);
        if (_marked >= index) _marked += text.Length;
        Line += lines;
    }

    /// <summary>
    /// Records that the code written from here on comes from <paramref name="sourceLine"/>. A line
    /// counts as coming from where its first code does; marking again before any is written, such
    /// as for a part of a statement, corrects the mark.
    /// </summary>
    public void MarkSourceLine(int sourceLine) => AddSourceLine(Line, sourceLine);

    public override string ToString() => _text.ToString();

    private void AddSourceLine(int generatedLine, int sourceLine)
    {
        if (_sourceLines.Count > 0 && _sourceLines[^1].GeneratedLine == generatedLine)
        {
            if (generatedLine != Line || HasCodeSinceMark()) return;
            _sourceLines.RemoveAt(_sourceLines.Count - 1);
        }

        _sourceLines.Add((generatedLine, sourceLine));
        _marked = Length;
    }

    private bool HasCodeSinceMark()
    {
        for (var index = _marked; index < Length; index++)
        {
            if (!char.IsWhiteSpace(_text[index])) return true;
        }

        return false;
    }
}
