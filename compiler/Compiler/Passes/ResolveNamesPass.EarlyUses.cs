using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

public sealed partial class ResolveNamesPass
{
    /// <summary>
    /// Reports a default value that reads its own parameter or one after it that has a default value
    /// too. They are filled in from left to right, so that one is still <c>nil</c>.
    /// </summary>
    private void CheckDefaultValues(FunctionParts function)
    {
        for (var index = 0; index < function.Parameters.Count; index++)
        {
            if (function.Parameters[index] is not { DefaultValue: { } value } parameter) continue;

            var unset = function.Parameters.Skip(index).Where(later => later.DefaultValue != null).Select(later => later.Name.Sym).ToHashSet();
            foreach (var use in NamesIn(value, false).Where(use => unset.Contains(use.Name.Sym)))
                _context.Diag.Report(use.Span, DiagnosticCode.ErrParameterWithoutValue, use.Name.Name, parameter.Name.Name);
        }
    }

    /// <summary>
    /// Reports a <c>self</c> in the arguments of <c>super(...)</c> or in the default value of a
    /// parameter of <paramref name="constructor"/>. Both are evaluated before there is an object.
    /// </summary>
    private void CheckUsesOfSelf(ClassConstructorNode constructor)
    {
        foreach (var value in constructor.Parameters.Select(parameter => parameter.DefaultValue).OfType<Expr>())
            ReportSelf(value, "the default value of a constructor parameter");

        if (constructor.Body is not [ExprStmt { Expression: SuperCallExpr super }, ..]) return;
        foreach (var argument in super.Arguments) ReportSelf(argument, "the arguments of 'super(...)'");
    }

    private void ReportSelf(Expr value, string where)
    {
        var self = Lookup(new NameRef("self", value.Span), value.ID).FirstOrDefault();
        foreach (var use in NamesIn(value, true).Where(use => use.Name.Name == "self" && use.Name.Sym == self))
            _context.Diag.Report(use.Span, DiagnosticCode.ErrSelfBeforeInstance, where);
    }

    /// <summary>The names used in <paramref name="node"/>, with those in the functions inside of it if <paramref name="withFunctions"/>.</summary>
    private static IEnumerable<NameExpr> NamesIn(Node node, bool withFunctions)
    {
        if (node is NameExpr name) return [name];
        return node is FunctionDefExpr && !withFunctions ? [] : NodeTree.Children(node).SelectMany(child => NamesIn(child, withFunctions));
    }
}
