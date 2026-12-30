using System.Globalization;
using System.Numerics;

namespace Nebra.IR;

/// <summary>The kinds of value a literal type can stand for.</summary>
public enum LiteralKind
{
    String,
    Number,
    Boolean,
}

/// <summary>
/// The value of a literal type such as <c>"user:login"</c>, <c>-1</c> or <c>true</c>. Two literals
/// are the same value exactly when their <see cref="Text"/> is the same, so <c>1</c> and
/// <c>1.0</c>, or <c>'a'</c> and <c>"a"</c>, are one literal.
/// </summary>
public sealed record LiteralValue(LiteralKind Kind, string Text, string? StringValue)
{
    public static LiteralValue Of(string value) => new(LiteralKind.String, LuaString.Quote(value), value);

    public static LiteralValue Of(bool value) => new(LiteralKind.Boolean, value ? "true" : "false", null);

    /// <summary>The literal value of a number. There is one zero, as <c>0 == -0</c>.</summary>
    public static LiteralValue Of(double value) => new(LiteralKind.Number, (value == 0 ? 0 : value).ToString("R", CultureInfo.InvariantCulture), null);

    public static LiteralValue Of(NumberLiteralExpr literal, bool negative = false)
    {
        var value = Parse(literal);
        return Of(negative ? -value : value);
    }

    /// <summary>The literal value of <paramref name="expression"/>, or <c>null</c> when it is no literal.</summary>
    public static LiteralValue? Of(Expr expression)
    {
        return expression switch
        {
            StringLiteralExpr text => Of(text.Value),
            BoolLiteralExpr boolean => Of(boolean.Value),
            NumberLiteralExpr { Kind: not NumberKind.LuaJit } number => Of(number),
            UnaryExpr { Op: UnaryOp.Negate, Operand: NumberLiteralExpr { Kind: not NumberKind.LuaJit } number } => Of(number, true),
            _ => null,
        };
    }

    /// <summary>The value of a number as a float.</summary>
    internal static double Parse(NumberLiteralExpr literal)
    {
        var raw = literal.Raw;
        if (literal.Kind is NumberKind.Hex or NumberKind.HexFloat) return ParseHexadecimal(raw[2..]);
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    /// <summary>Reads digits such as <c>A.8p-2</c>: a fraction to the base 16 and an exponent to the base 2.</summary>
    private static double ParseHexadecimal(string digits)
    {
        var exponentAt = digits.IndexOfAny(['p', 'P']);
        var exponent = exponentAt < 0 ? 0 : int.TryParse(digits[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var written) ? written : 0;
        var mantissa = exponentAt < 0 ? digits : digits[..exponentAt];
        var point = mantissa.IndexOf('.');
        var fraction = point < 0 ? 0 : mantissa.Length - point - 1;
        var value = BigInteger.Parse("0" + mantissa.Replace(".", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return Math.ScaleB((double)value, exponent - 4 * fraction);
    }
}
