using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Reports assignments to variables that cannot change: those declared with <c>&lt;const&gt;</c>
/// or <c>&lt;close&gt;</c>, and with <c>immutable_default</c> every local without <c>mut</c>,
/// loop variable and import. With <c>deep_freeze</c> the fields reached through such a local
/// cannot be assigned either.
/// </summary>
public sealed class CheckImmutabilityPass() : Pass(PassName, PassScope.PerFile)
{
    public const string PassName = "CheckImmutability";

    public override bool Run(PassContext context)
    {
        var script = context.File!.Hir;
        foreach (var statement in script.Body) Check(context, statement);
        if (script.Return != null) Check(context, script.Return);
        return true;
    }

    private static void Check(PassContext context, Node node)
    {
        switch (node)
        {
            case AssignStmt assignment:
                foreach (var target in assignment.Targets) CheckTarget(context, target);
                break;
            case IncDecExpr increment:
                CheckTarget(context, increment.Target);
                break;
            case FunctionDecl function when function.NamePath.Count > 1 || function.MethodName != null:
                CheckFrozen(context, function.NamePath[0], (function.MethodName ?? function.NamePath[^1]).Span);
                break;
        }

        foreach (var child in NodeTree.Children(node)) Check(context, child);
    }

    private static void CheckTarget(PassContext context, Expr target)
    {
        switch (target)
        {
            case ParenExpr paren:
                CheckTarget(context, paren.Inner);
                break;
            case NameExpr name when context.Pkg!.Syms.GetByID(name.Name.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.Immutable):
                context.Diag.ReportWithHelp(target.Span, DiagnosticCode.ErrAssignToImmutable, HelpFor(symbol), null, symbol.Name);
                break;
            case DotAccessExpr or IndexAccessExpr when VariableOf(target) is { } variable:
                CheckFrozen(context, variable, target.Span);
                break;
        }
    }

    private static void CheckFrozen(PassContext context, NameRef variable, TextSpan span)
    {
        if (context.Pkg!.Syms.GetByID(variable.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.DeepFreeze))
            context.Diag.Report(span, DiagnosticCode.ErrModifyFrozenTable, symbol.Name);
    }

    private static string HelpFor(Symbol symbol)
    {
        if (symbol.Flags.HasFlag(SymbolFlags.Const)) return "leave out its attribute to assign to it";

        var isLocal = symbol.Flags.HasFlag(SymbolFlags.Local) && !symbol.Flags.HasFlag(SymbolFlags.Parameter);
        return isLocal ? "declare it with 'local mut' to assign to it" : "copy it into a 'local mut' to change the value";
    }

    /// <summary>The variable a chain of fields and indices such as <c>data.list[1]</c> starts at, or <c>null</c> where it starts at a call.</summary>
    private static NameRef? VariableOf(Expr expression) => expression switch
    {
        NameExpr name => name.Name,
        DotAccessExpr access => VariableOf(access.Object),
        IndexAccessExpr access => VariableOf(access.Object),
        ParenExpr paren => VariableOf(paren.Inner),
        TypeCastExpr cast => VariableOf(cast.Inner),
        NonNilAssertExpr assertion => VariableOf(assertion.Inner),
        _ => null,
    };
}
