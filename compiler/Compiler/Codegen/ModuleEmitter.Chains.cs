using Nebra.IR;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    /// <summary>
    /// The first operand of an operation written as a call around it, as <c>a:f():f()</c> becomes <c>f(f(a))</c>
    /// for an extension. A long chain is stored in a variable after every <see cref="LongestChain"/> calls,
    /// as Lua allows about 200 levels.
    /// </summary>
    private Operand Nested(Expr operand, Precedence minimum = Precedence.Or)
    {
        var calls = CallsAroundStartOf(operand);
        return calls > 0 && calls % LongestChain == 0 ? new Operand(operand, minimum, Write: () => Spill(Lower(operand))) : new Operand(operand, minimum);
    }

    /// <summary>How many calls written around their first operand stand inside of each other where <paramref name="expression"/> starts.</summary>
    private int CallsAroundStartOf(Expr expression)
    {
        var calls = 0;
        while (true)
        {
            var (start, isAround) = Unwrap(expression) switch
            {
                MethodCallExpr call => (call.Object, call.Extension != null),
                FunctionCallExpr call => (call.Callee, call.Extension != null),
                DotAccessExpr access => (access.Object, access.Extension != null),
                IndexAccessExpr access => (access.Object, access.Extension != null),
                BinaryExpr binary when IsWrittenAsCall(binary) => (binary.Left, true),
                _ => (null, false),
            };
            if (start == null) return calls;
            if (isAround) calls++;
            expression = start;
        }
    }

    private bool IsWrittenAsCall(BinaryExpr binary) =>
        binary.Extension != null
        || binary.Op == BinaryOp.FloorDiv && !_gen.Features.HasFloorDiv
        || _gen.IsBitwiseOp(binary.Op) && _gen.Features.BitwiseStyle != BitwiseStyle.Operator;
}
