using Nebra.Compiler.Codegen;
using Nebra.Configuration.Converter;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    private static string TargetName(PassContext pc) => LuaVersionConverter.NameOf(pc.Config.Target);

    private void CheckBreak(PassContext pc, BreakStmt jump)
    {
        var name = jump.Depth == 1 ? "break" : $"break {jump.Depth}";
        if (jump.Depth < 1 || jump.Depth > _loopDepth)
            ReportJumpWithoutLoop(pc, jump.Span, name, jump.Depth);
        else if (jump.Depth > 1 && !LuaFeatureSet.For(pc.Config.Target).HasGoto)
            pc.Diag.Report(jump.Span, DiagnosticCode.ErrMultiLevelBreakUnsupported, jump.Depth, TargetName(pc));
    }

    /// <summary>Reports a <c>break</c> or <c>continue</c> that has no loop to end within the function or block it runs in.</summary>
    private void ReportJumpWithoutLoop(PassContext pc, TextSpan span, string jump, int depth = 1)
    {
        if (_tryDepth > 0 && depth > 0)
            pc.Diag.Report(span, DiagnosticCode.ErrJumpOutOfTry, jump);
        else if (depth < 1)
            pc.Diag.Report(span, DiagnosticCode.ErrInvalidControlFlowDepth, $"'{jump}' has to leave at least one loop");
        else if (_loopDepth > 0)
            pc.Diag.Report(span, DiagnosticCode.ErrInvalidControlFlowDepth, $"'{jump}' leaves more loops than there are around it, which {(_loopDepth == 1 ? "is one" : $"are {_loopDepth}")}");
        else
            pc.Diag.Report(span, DiagnosticCode.ErrInvalidControlFlowDepth, $"'{jump}' is not inside of a loop");
    }

    /// <summary>
    /// Checks the values a <c>return</c>, or a <c>guard</c> whose condition fails, hands back. A
    /// finally block cannot leave its function at all, and nobody receives the values of a
    /// constructor or a deferred block.
    /// </summary>
    private void ResolveReturn(PassContext pc, Stmt statement, List<Expr> values)
    {
        if (_finallyDepth > 0) pc.Diag.Report(statement.Span, DiagnosticCode.ErrReturnInFinally);
        foreach (var value in values) SynthesizeReturned(pc, value, values.Count);

        AdoptReturnedLiterals(pc, values);
        if (values.Count == 0) return;

        if (_isDeferred)
            pc.Diag.ReportWithHelp(statement.Span, DiagnosticCode.ErrCannotReturnValue, "leave it with a plain 'return'; it runs after its function has returned", null, "a deferred block");
        else if (_isConstructor && Unparen(values[0]) is not NameExpr { Name.Name: "self" })
            pc.Diag.ReportWithHelp(statement.Span, DiagnosticCode.ErrCannotReturnValue, "leave it with a plain 'return'; 'new' always gives the new object", null, "a constructor");
    }
}
