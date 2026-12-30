using Nebra.Compiler.Passes;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>Finds the operator of a class or an <c>extend</c> block an expression runs, such as <c>a + b</c>, <c>list[1]</c> or <c>#queue</c>.</summary>
public static class OperatorCalls
{
    /// <summary>The place the operator <paramref name="node"/> runs is declared at, or null when it runs none.</summary>
    public static NameRef? At(AnalysisResult result, Node node)
    {
        return node switch
        {
            BinaryExpr { Extension: { } extension } => extension.Name,
            UnaryExpr { Extension: { } extension } => extension.Name,
            FunctionCallExpr { Extension: { } extension } => extension.Name,
            IndexAccessExpr access when result.AssignedExpressions.Contains(access) => (access.Setter ?? access.Extension)?.Name ?? OfClass(result, access.Object, "__op_newindex", access.Index),
            IndexAccessExpr { Extension: { } extension } => extension.Name,
            IndexAccessExpr { UsesIndexOperator: true } access => OfClass(result, access.Object, "__op_index", access.Index),
            BinaryExpr { Op: BinaryOp.Gt or BinaryOp.Gte } comparison => OfClass(result, comparison.Right, InferTypesPass.BinaryOpToMetamethod(comparison.Op)!, comparison.Left),
            BinaryExpr binary when InferTypesPass.BinaryOpToMetamethod(binary.Op) is { } metamethod =>
                OfClass(result, binary.Left, metamethod, binary.Right) ?? OfClass(result, binary.Right, metamethod, binary.Left),
            UnaryExpr unary when InferTypesPass.UnaryOpToMetamethod(unary.Op) is { } metamethod => OfClass(result, unary.Operand, metamethod),
            FunctionCallExpr call => OfClass(result, call.Callee, "__op_call", [.. call.Arguments]),
            _ => null,
        };
    }

    /// <summary>The operator <paramref name="metamethod"/> of the class <paramref name="operand"/> is an object of, the overload that fits <paramref name="arguments"/> best.</summary>
    private static NameRef? OfClass(AnalysisResult result, Expr operand, string metamethod, params Expr[] arguments)
    {
        if (result.Snapshot.Names.TypeOf(result, operand) is not ClassType type) return null;

        var operators = CallSignatures.OfMember(result, type, metamethod)
            .Where(signature => !signature.IsExtension)
            .Select(signature => signature with { TakesReceiver = signature.Function.ParamNames is ["self", ..] })
            .ToList();
        return operators.Count == 0 ? null : operators[CallSignatures.Fitting(result, operators, arguments, Math.Max(arguments.Length - 1, 0))].Declaration;
    }
}
