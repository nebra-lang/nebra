using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Reports assignments to variables that cannot change: those declared with <c>&lt;const&gt;</c>
/// or <c>&lt;close&gt;</c>, and with <c>immutable_default</c> every local without <c>mut</c>,
/// loop variable and import. With <c>deep_freeze</c> the fields reached through such a variable
/// cannot be assigned either. Both hold where another module imports the variable, too.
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
            case FunctionDecl { NamePath: [var module, var member], MethodName: null } when SymbolOf(context.Pkg!, module)?.Module?.Members.GetValueOrDefault(member.Name) is { } exported:
                CheckExport(context, exported, member.Span);
                CheckFrozen(context, SymbolOf(context.Pkg!, module), member.Span);
                break;
            case FunctionDecl function when function.NamePath.Count > 1 || function.MethodName != null:
                CheckFrozen(context, HolderOf(context.Pkg!, function), (function.MethodName ?? function.NamePath[^1]).Span);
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
            case DotAccessExpr access:
                CheckExport(context, ClassReference.MemberOfModule(context.Pkg!, access), target.Span);
                CheckFrozen(context, HolderOf(context.Pkg!, access.Object), target.Span);
                break;
            case IndexAccessExpr access:
                CheckFrozen(context, HolderOf(context.Pkg!, access.Object), target.Span);
                break;
        }
    }

    /// <summary>
    /// Reports an assignment to what a module imported as a whole exports, if that cannot change. The name of a
    /// re-export is immutable with <c>immutable_default</c> whatever it stands for, so only a constant counts there.
    /// </summary>
    private static void CheckExport(PassContext context, Symbol? exported, TextSpan span)
    {
        if (exported == null) return;

        var decisive = exported.ImportedFrom == SymID.Invalid ? SymbolFlags.Immutable : SymbolFlags.Const;
        if (exported.Flags.HasFlag(decisive))
            context.Diag.ReportWithHelp(span, DiagnosticCode.ErrAssignToImmutable, CopyHelp, null, exported.Name);
    }

    private static void CheckFrozen(PassContext context, Symbol? holder, TextSpan span)
    {
        if (holder != null && holder.Flags.HasFlag(SymbolFlags.DeepFreeze))
            context.Diag.Report(span, DiagnosticCode.ErrModifyFrozenTable, holder.Name);
    }

    private const string CopyHelp = "copy it into a 'local mut' to change the value";

    private static string HelpFor(Symbol symbol)
    {
        if (symbol.ImportedFrom == SymID.Invalid && symbol.Flags.HasFlag(SymbolFlags.Const)) return "leave out its attribute to assign to it";

        var isLocal = symbol.Flags.HasFlag(SymbolFlags.Local) && !symbol.Flags.HasFlag(SymbolFlags.Parameter);
        return isLocal ? "declare it with 'local mut' to assign to it" : CopyHelp;
    }

    /// <summary>
    /// The variable a chain of fields and indices such as <c>data.list[1]</c> starts at, which may be one that a module
    /// imported as a whole exports, or <c>null</c> where it starts at a call.
    /// </summary>
    private static Symbol? HolderOf(PackageContext package, Expr expression) => expression switch
    {
        NameExpr name => SymbolOf(package, name.Name),
        DotAccessExpr access => ClassReference.MemberOfModule(package, access) ?? HolderOf(package, access.Object),
        IndexAccessExpr access => HolderOf(package, access.Object),
        ParenExpr paren => HolderOf(package, paren.Inner),
        TypeCastExpr cast => HolderOf(package, cast.Inner),
        NonNilAssertExpr assertion => HolderOf(package, assertion.Inner),
        _ => null,
    };

    /// <summary>The variable that holds the table <paramref name="function"/> is added to.</summary>
    private static Symbol? HolderOf(PackageContext package, FunctionDecl function)
    {
        var first = SymbolOf(package, function.NamePath[0]);
        var isInside = function.NamePath.Count > (function.MethodName == null ? 2 : 1);
        return isInside && first?.Module?.Members.GetValueOrDefault(function.NamePath[1].Name) is { } exported ? exported : first;
    }

    private static Symbol? SymbolOf(PackageContext package, NameRef name) => package.Syms.GetByID(name.Sym, out var symbol) ? symbol : null;
}
