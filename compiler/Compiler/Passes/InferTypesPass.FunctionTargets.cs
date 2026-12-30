using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>The place <paramref name="declaration"/> puts its function in, as the target of an assignment.</summary>
    private static Expr TargetOf(FunctionDecl declaration)
    {
        var first = declaration.NamePath[0];
        var names = declaration.NamePath.Skip(1).Concat(declaration.MethodName != null ? [declaration.MethodName] : []);
        return names.Aggregate((Expr)new NameExpr(declaration.ID, first.Span, first), (owner, name) => new DotAccessExpr(declaration.ID, name.Span, owner, name));
    }

    /// <summary>
    /// Reports <c>function A.new() end</c> or <c>function A:method() end</c> written outside a class
    /// for a function the class already has, and any function written into an enum.
    /// </summary>
    private bool ReportsReplacement(PassContext pc, FunctionDecl declaration, Expr target) =>
        target is DotAccessExpr member && ReportsReplacement(pc, target, member.FieldName.Span, declaration.MethodName != null ? ':' : '.');

    /// <summary>
    /// Checks <c>function a.b(...)</c> and <c>function a:b(...)</c> like the assignment
    /// <c>a.b = function(...)</c>: the field has to exist and to take <paramref name="function"/>.
    /// A class and a table of the runtime take further functions, as plain Lua adds its own to
    /// <c>string</c>. The type of a field called with ':' may leave out <c>self</c>, as those of the
    /// callbacks of a host do.
    /// </summary>
    private void AssignFunction(PassContext pc, FunctionDecl declaration, Expr target, FunctionType function)
    {
        if (target is not DotAccessExpr member || FieldOf(declaration) is not { } place) return;

        var assigned = declaration.MethodName != null ? WithSelfParam(pc, pc.Types.PrimAny, function) : function;
        TypeAddedField(pc, place, null, assigned.ID);
        _narrowed = Without(_narrowed, place);
        if ((IsExternal(pc, declaration.NamePath[0]) || IsClassName(pc, member.Object)) && TypeOfPath(pc, NamesOf(declaration)) == null) return;
        var given = assigned.ID;
        if (!TrySynthesizeTarget(pc, target, null, ref given, out var field)) return;

        if (ReportsReadOnly(pc, target)) return;

        NoteAssignment(pc, place, assigned.ID);
        if (IsTypeAssignable(pc, field, assigned.ID)) return;

        var namesSelf = ExpectedSignature(pc, field) is { } expected && StartsWithSelfParam(expected);
        if (namesSelf || !IsTypeAssignable(pc, field, function.ID)) ReportMismatch(pc, member, field, namesSelf ? assigned.ID : function.ID);
    }

    /// <summary>The names <paramref name="declaration"/> is written with, the one of a method last.</summary>
    private static List<NameRef> NamesOf(FunctionDecl declaration) =>
        declaration.MethodName != null ? declaration.NamePath.Append(declaration.MethodName).ToList() : declaration.NamePath;

    private static bool IsExternal(PassContext pc, NameRef name) => pc.Pkg!.Syms.GetByID(name.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.External);
}
