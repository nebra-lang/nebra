using System.Globalization;
using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// Evaluates expressions made of literals while compiling, the way the target would compute them
/// at runtime.
/// </summary>
/// <param name="features">What the target offers, which decides how numbers behave.</param>
/// <param name="concatOperator">The operator joining strings besides <c>..</c>, if one is configured.</param>
public sealed class ConstantFolder(LuaFeatureSet features, BinaryOp? concatOperator)
{
    /// <summary>
    /// A value an expression of literals evaluates to while compiling: a number, kept as an
    /// integer or a float the way Lua 5.3 and later do, a string, a boolean or nil.
    /// </summary>
    public sealed record Constant(object? Value)
    {
        public bool IsTruthy => Value is not (null or false);
    }

    /// <summary>The results of operators, which every operator around them asks for again.</summary>
    private readonly Dictionary<Expr, Constant?> _operators = [];

    /// <summary>
    /// The Lua literal <paramref name="expression"/> evaluates to when it consists of literals and
    /// operators Lua applies itself, such as <c>(1 + 2.0) * -0x3</c>, else <c>null</c>. Anything
    /// whose result depends on the runtime, such as a division by zero, a float turned into text or
    /// an operator an extension or class supplies, is left as written.
    /// </summary>
    public LuaCode? Fold(Expr expression) => TryFold(expression, out var constant) ? Literal(constant) : null;

    /// <summary>Evaluates <paramref name="expr"/>, or returns <c>false</c> when it is not constant.</summary>
    public bool TryFold(Expr expr, out Constant constant)
    {
        constant = new Constant(null);
        switch (expr)
        {
            case NumberLiteralExpr number when ParseNumber(number) is { } value:
                constant = new Constant(value);
                return true;
            case StringLiteralExpr text:
                constant = new Constant(text.Value);
                return true;
            case BoolLiteralExpr boolean:
                constant = new Constant(boolean.Value);
                return true;
            case NilLiteralExpr:
                return true;
            case ParenExpr paren:
                return TryFold(paren.Inner, out constant);
            case UnaryExpr or BinaryExpr:
                if (!_operators.TryGetValue(expr, out var known)) _operators[expr] = known = FoldOperator(expr);
                if (known != null) constant = known;
                return known != null;
            default:
                return false;
        }
    }

    private Constant? FoldOperator(Expr expression)
    {
        switch (expression)
        {
            case UnaryExpr { Extension: null } unary when TryFold(unary.Operand, out var operand):
                return FoldUnary(unary.Op, operand, out var negated) ? negated : null;
            case BinaryExpr { Extension: null, IsRange: false } binary when TryFold(binary.Left, out var left) && TryFold(binary.Right, out var right):
                return FoldBinary(binary, left, right, out var combined) ? combined : null;
            default:
                return null;
        }
    }

    private object? ParseNumber(NumberLiteralExpr number)
    {
        var raw = number.Raw;
        switch (number.Kind)
        {
            case NumberKind.Int when long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var integer):
                return features.HasIntegerType ? (object)integer : (double)integer;
            case NumberKind.Hex when raw.Length is > 2 and <= 18 && ulong.TryParse(raw[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex):
                return features.HasIntegerType ? (object)unchecked((long)hex) : (double)hex;
            case NumberKind.Float or NumberKind.HexFloat when LiteralValue.Parse(number) is var real && double.IsFinite(real):
                return real;
            default:
                return null;
        }
    }

    private bool FoldUnary(UnaryOp op, Constant operand, out Constant constant)
    {
        constant = new Constant(null);
        switch (op)
        {
            case UnaryOp.LogicalNot:
                constant = new Constant(!operand.IsTruthy);
                return true;
            case UnaryOp.Negate when operand.Value is long integer:
                constant = new Constant(unchecked(-integer));
                return true;
            case UnaryOp.Negate when operand.Value is double real:
                constant = new Constant(-real);
                return true;
            case UnaryOp.Length when operand.Value is string text && LuaString.IsAscii(text):
                constant = new Constant(features.HasIntegerType ? (object)(long)text.Length : (double)text.Length);
                return true;
            case UnaryOp.BitwiseNot when operand.Value is long integer && features.BitwiseStyle == BitwiseStyle.Operator:
                constant = new Constant(~integer);
                return true;
            case UnaryOp.BitwiseNot when features.BitwiseStyle == BitwiseStyle.BitLib && Bits(operand.Value) is { } bits:
                constant = new Constant((double)~bits);
                return true;
            default:
                return false;
        }
    }

    /// <summary>The 32 bits the <c>bit</c> library of LuaJIT works on, or <c>null</c> for a value it does not take exactly.</summary>
    private static int? Bits(object? value) =>
        value is double number && number == Math.Floor(number) && Math.Abs(number) < 1L << 51 ? unchecked((int)(long)number) : null;

    private bool FoldBinary(BinaryExpr binary, Constant left, Constant right, out Constant constant)
    {
        constant = new Constant(null);
        var op = binary.Op;
        if (op == BinaryOp.Add && op == concatOperator && (left.Value is string || right.Value is string))
            op = BinaryOp.Concat;

        switch (op)
        {
            case BinaryOp.And:
                constant = left.IsTruthy ? right : left;
                return true;
            case BinaryOp.Or:
                constant = left.IsTruthy ? left : right;
                return true;
            case BinaryOp.NilCoalesce:
                constant = left.Value != null ? left : right;
                return true;
            case BinaryOp.Eq or BinaryOp.Neq when IsComparable(left) && IsComparable(right):
            {
                var equal = Equals(left.Value, right.Value) || (left.Value is long a && right.Value is long b && a == b);
                constant = new Constant(op == BinaryOp.Eq ? equal : !equal);
                return true;
            }
            case BinaryOp.Concat when ConcatText(left) is { } first && ConcatText(right) is { } second:
                constant = new Constant(first + second);
                return true;
            case BinaryOp.Lt or BinaryOp.Lte or BinaryOp.Gt or BinaryOp.Gte when left.Value is long a && right.Value is long b:
                constant = new Constant(op switch { BinaryOp.Lt => a < b, BinaryOp.Lte => a <= b, BinaryOp.Gt => a > b, _ => a >= b });
                return true;
            case BinaryOp.Lt or BinaryOp.Lte or BinaryOp.Gt or BinaryOp.Gte when left.Value is double && right.Value is double:
            {
                var (a, b) = ((double)left.Value, (double)right.Value);
                constant = new Constant(op switch { BinaryOp.Lt => a < b, BinaryOp.Lte => a <= b, BinaryOp.Gt => a > b, _ => a >= b });
                return true;
            }
            case BinaryOp.Add or BinaryOp.Sub or BinaryOp.Mul or BinaryOp.Div or BinaryOp.FloorDiv or BinaryOp.Mod or BinaryOp.Pow:
                return FoldArithmetic(op, left.Value, right.Value, out constant);
            case BinaryOp.BitwiseAnd or BinaryOp.BitwiseOr or BinaryOp.BitwiseXor or BinaryOp.LShift or BinaryOp.RShift
                when left.Value is long a && right.Value is long b && features.BitwiseStyle == BitwiseStyle.Operator:
                constant = new Constant(op switch
                {
                    BinaryOp.BitwiseAnd => a & b,
                    BinaryOp.BitwiseOr => a | b,
                    BinaryOp.BitwiseXor => a ^ b,
                    BinaryOp.LShift => Shift(a, b),
                    _ => Shift(a, -b),
                });
                return true;
            case BinaryOp.BitwiseAnd or BinaryOp.BitwiseOr or BinaryOp.BitwiseXor or BinaryOp.LShift or BinaryOp.RShift
                when features.BitwiseStyle == BitwiseStyle.BitLib && Bits(left.Value) is { } a && Bits(right.Value) is { } b:
                constant = new Constant((double)(op switch
                {
                    BinaryOp.BitwiseAnd => a & b,
                    BinaryOp.BitwiseOr => a | b,
                    BinaryOp.BitwiseXor => a ^ b,
                    BinaryOp.LShift => a << b,
                    _ => a >>> b,
                }));
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Lua's arithmetic: integers stay integers under <c>+ - * // %</c>, wrapping around on
    /// overflow; <c>/</c> and <c>^</c> and any float operand give a float. A division by zero is
    /// left to the runtime.
    /// </summary>
    private bool FoldArithmetic(BinaryOp op, object? left, object? right, out Constant constant)
    {
        constant = new Constant(null);
        if (left is long a && right is long b && op is not (BinaryOp.Div or BinaryOp.Pow))
        {
            if (op is BinaryOp.FloorDiv or BinaryOp.Mod && b == 0) return false;
            constant = new Constant(op switch
            {
                BinaryOp.Add => unchecked(a + b),
                BinaryOp.Sub => unchecked(a - b),
                BinaryOp.Mul => unchecked(a * b),
                BinaryOp.FloorDiv => FloorDivide(a, b),
                _ => FloorModulo(a, b),
            });
            return true;
        }

        if (left is not (long or double) || right is not (long or double)) return false;

        var x = Convert.ToDouble(left, CultureInfo.InvariantCulture);
        var y = Convert.ToDouble(right, CultureInfo.InvariantCulture);
        if (op is BinaryOp.Div or BinaryOp.FloorDiv or BinaryOp.Mod && y == 0) return false;

        var result = op switch
        {
            BinaryOp.Add => x + y,
            BinaryOp.Sub => x - y,
            BinaryOp.Mul => x * y,
            BinaryOp.Div => x / y,
            BinaryOp.FloorDiv => Math.Floor(x / y),
            BinaryOp.Mod => FloatModulo(x, y),
            _ => Power(x, y),
        };
        if (!double.IsFinite(result)) return false;

        constant = new Constant(result);
        return true;
    }

    /// <summary>Lua 5.4 multiplies a number by itself for its square, which may differ in the last digit.</summary>
    private double Power(double a, double b) => features.HasConstLocal && b == 2 ? a * a : Math.Pow(a, b);

    /// <summary>
    /// Lua 5.3 and later take the remainder with <c>fmod</c>, earlier versions compute it from the quotient. Lua 5.3 tells
    /// different signs by a product, which is zero for very small numbers.
    /// </summary>
    private double FloatModulo(double a, double b)
    {
        if (!features.HasIntegerType) return a - Math.Floor(a / b) * b;

        var remainder = a % b;
        var differs = features.HasConstLocal ? remainder > 0 && b < 0 || remainder < 0 && b > 0 : remainder * b < 0;
        return differs ? remainder + b : remainder;
    }

    private static long FloorDivide(long a, long b)
    {
        if (a == long.MinValue && b == -1) return a;
        var quotient = a / b;
        return a % b != 0 && (a < 0) != (b < 0) ? quotient - 1 : quotient;
    }

    private static long FloorModulo(long a, long b)
    {
        if (b == -1) return 0;
        var remainder = a % b;
        return remainder != 0 && (remainder < 0) != (b < 0) ? remainder + b : remainder;
    }

    private static long Shift(long value, long by)
    {
        if (by is <= -64 or >= 64) return 0;
        return by >= 0 ? (long)((ulong)value << (int)by) : (long)((ulong)value >> (int)-by);
    }

    /// <summary>
    /// The text <c>..</c> makes of a constant: strings as they are and integers in decimal.
    /// Floats are left out, since how they turn into text differs between Lua versions.
    /// </summary>
    private static string? ConcatText(Constant constant) => constant.Value switch
    {
        string text => text,
        long integer => integer.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>
    /// Whether equality with this constant is known while compiling. A float may equal an integer
    /// written differently, and an escaped byte the character it is part of.
    /// </summary>
    private static bool IsComparable(Constant constant) => constant.Value switch
    {
        double => false,
        string text => LuaString.IsAscii(text),
        _ => true,
    };

    /// <summary>
    /// Lua source for a constant that is known by its value only, such as that of an enum member:
    /// its literal, or an expression for the numbers without one.
    /// </summary>
    public LuaCode Write(object? value)
    {
        return Literal(new Constant(value)) ?? value switch
        {
            long => new LuaCode("-9223372036854775807 - 1", Precedence.Additive),
            double.PositiveInfinity => new LuaCode("1e999", Precedence.Literal),
            double.NegativeInfinity => new LuaCode("-1e999", Precedence.Unary),
            double real when double.IsNaN(real) => new LuaCode("0/0", Precedence.Multiplicative),
            _ => new LuaCode("-0.0", Precedence.Unary),
        };
    }

    /// <summary>
    /// Lua source for <paramref name="constant"/>, or <c>null</c> when it cannot be written as a
    /// literal. A float keeps a decimal point on targets with an integer subtype so it stays a
    /// float. The smallest integer has no literal, as Lua reads its digits as a float.
    /// </summary>
    public LuaCode? Literal(Constant constant)
    {
        switch (constant.Value)
        {
            case null:
                return new LuaCode("nil", Precedence.Literal);
            case bool boolean:
                return new LuaCode(boolean ? "true" : "false", Precedence.Literal);
            case string text:
                return new LuaCode(LuaString.Quote(text), Precedence.Literal);
            case long.MinValue:
                return null;
            case long integer:
                return new LuaCode(integer.ToString(CultureInfo.InvariantCulture), integer < 0 ? Precedence.Unary : Precedence.Literal);
            case double real when double.IsFinite(real) && !(real == 0 && double.IsNegative(real)):
            {
                var text = real.ToString("R", CultureInfo.InvariantCulture);
                if (features.HasIntegerType && !text.Contains('.') && !text.Contains('E')) text += ".0";
                return new LuaCode(text, real < 0 ? Precedence.Unary : Precedence.Literal);
            }
            default:
                return null;
        }
    }
}
