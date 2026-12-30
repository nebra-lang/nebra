using System.Text;

namespace Nebra.Compiler.Codegen;

/// <summary>How tightly the outermost operator of a Lua expression binds, loosest first.</summary>
public enum Precedence
{
    Or,
    And,
    Comparison,
    BitwiseOr,
    BitwiseXor,
    BitwiseAnd,
    Shift,
    Concat,
    Additive,
    Multiplicative,
    Unary,
    Power,

    /// <summary>A literal, function or table: no operand needs parentheses around it, but it cannot be called or indexed.</summary>
    Literal,

    /// <summary>A name, access, call or parenthesized expression, which can be called and indexed.</summary>
    Prefix,
}

/// <summary>The Lua of an expression together with its <see cref="Codegen.Precedence"/>.</summary>
public readonly struct LuaCode
{
    private readonly string? _text;
    private readonly OutputBuffer? _buffer;

    public LuaCode(string text, Precedence precedence)
    {
        _text = text;
        Precedence = precedence;
    }

    public LuaCode(OutputBuffer buffer, Precedence precedence)
    {
        _buffer = buffer;
        Precedence = precedence;
    }

    /// <summary>A piece of an expression, such as an operator or a name written into it as it is.</summary>
    public static implicit operator LuaCode(string text) => new(text, Precedence.Prefix);

    public Precedence Precedence { get; }

    /// <summary>
    /// Whether this is a plain variable name, which can be written several times without evaluating
    /// anything more than once.
    /// </summary>
    public bool IsName => _text != null && IsVariableName(_text);

    /// <summary>Whether <paramref name="text"/> is a single name and no literal.</summary>
    public static bool IsVariableName(string text) =>
        text.Length > 0 && !char.IsAsciiDigit(text[0]) && text is not ("nil" or "true" or "false")
        && text.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    public int Length => _buffer?.Length ?? _text!.Length;

    public bool IsMultiLine => _buffer is { Line: > 0 };

    public char this[int index] => _buffer != null ? _buffer[index] : _text![index];

    /// <summary>Joins <paramref name="parts"/> to one expression, whose outermost operator binds as <paramref name="precedence"/> says.</summary>
    public static LuaCode Join(Precedence precedence, params ReadOnlySpan<LuaCode> parts)
    {
        var isText = true;
        foreach (var part in parts) isText &= part._buffer == null;

        if (isText)
        {
            var text = new StringBuilder();
            foreach (var part in parts) text.Append(part._text);
            return new LuaCode(text.ToString(), precedence);
        }

        var buffer = new OutputBuffer();
        foreach (var part in parts) part.WriteTo(buffer);
        return new LuaCode(buffer, precedence);
    }

    /// <summary>This expression, in parentheses unless its outermost operator binds at least as tightly as <paramref name="precedence"/>.</summary>
    public LuaCode AtLeast(Precedence precedence) =>
        Precedence >= precedence ? this : Join(Precedence.Prefix, "(", this, ")");

    public void WriteTo(OutputBuffer target)
    {
        if (_buffer != null) target.Append(_buffer);
        else target.Append(_text!);
    }

    public override string ToString() => _buffer?.ToString() ?? _text!;
}
