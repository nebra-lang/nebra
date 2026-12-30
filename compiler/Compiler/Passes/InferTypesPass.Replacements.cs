using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Reports an assignment to what a declaration fixes: an enum and its members, a class compiled
    /// from Nebra source, its constructor and its methods. Static fields stay assignable, as does a
    /// class of a declaration file, which describes a table of the runtime that code may patch.
    /// <paramref name="separator"/> is what stands in front of the last name of the target.
    /// </summary>
    private bool ReportsReplacement(PassContext pc, Expr target, TextSpan span, char separator = '.')
    {
        if (ClassReference.SymbolOf(pc.Pkg!, target) is { } named)
        {
            var isEnum = ClassReference.KindOf(named) == SymbolKind.Enum;
            if (!isEnum && ClassFromSource(pc, target) == null) return false;

            pc.Diag.Report(span, isEnum ? DiagnosticCode.ErrAssignToEnum : DiagnosticCode.ErrAssignToClass, $"the {(isEnum ? "enum" : "class")} '{NameOfTarget(target)}'");
            return true;
        }

        if (target is IndexAccessExpr { Index: not StringLiteralExpr } entry && EnumNamedBy(pc, entry.Object) != null)
        {
            pc.Diag.Report(span, DiagnosticCode.ErrAssignToEnum, $"an entry of '{NameOfTarget(entry.Object)}'");
            return true;
        }

        if (MemberOfTarget(target) is not { Owner: { } owner, Name: { } name }) return false;

        if (EnumNamedBy(pc, owner) != null)
        {
            pc.Diag.Report(span, DiagnosticCode.ErrAssignToEnum, $"'{NameOfTarget(owner)}{separator}{name}'");
            return true;
        }

        if (ClassFromSource(pc, owner) is not { } classType || !HasFunction(classType, name)) return false;

        pc.Diag.Report(span, DiagnosticCode.ErrAssignToClass, $"'{NameOfTarget(owner)}{separator}{name}'");
        return true;
    }

    /// <summary>The object and the name of the member an assignment to <paramref name="target"/> changes, where the name is known.</summary>
    private static (Expr Owner, string Name)? MemberOfTarget(Expr target) => target switch
    {
        DotAccessExpr access => (access.Object, access.FieldName.Name),
        IndexAccessExpr { Index: StringLiteralExpr key } access => (access.Object, key.Value),
        _ => null,
    };

    private static string NameOfTarget(Expr target) => Unparen(target) switch
    {
        NameExpr name => name.Name.Name,
        DotAccessExpr access => $"{NameOfTarget(access.Object)}.{access.FieldName.Name}",
        _ => "value",
    };

    /// <summary>The enum whose table <paramref name="expression"/> is: its name, or a variable or field holding it.</summary>
    private EnumType? EnumNamedBy(PassContext pc, Expr expression)
    {
        var type = ClassReference.SymbolOf(pc.Pkg!, expression) is { } symbol ? TypeOfSymbol(pc, symbol)
            : GetAccessPath(expression) is { } path ? ResolveAccessPathType(pc, path)
            : TypID.Invalid;
        return type != TypID.Invalid && GetType(pc, StripNil(pc, type)) is EnumTableType table ? table.Enum : null;
    }

    /// <summary>The class compiled from Nebra source <paramref name="expression"/> names, if it does.</summary>
    private static ClassType? ClassFromSource(PassContext pc, Expr expression) =>
        ClassReference.SymbolOf(pc.Pkg!, expression) is { } symbol && ClassReference.KindOf(symbol) == SymbolKind.Class
        && pc.Types.GetByID(symbol.Type, out var type) && type is ClassType { IsCompiledFromSource: true } classType ? classType : null;

    /// <summary>Whether <paramref name="name"/> is the constructor or a method, static or not, of <paramref name="classType"/>.</summary>
    private static bool HasFunction(ClassType classType, string name) => name == "new"
        || Type.ClassChainOf(classType).Any(current => current.Methods.ContainsKey(name) || current.StaticMethods.ContainsKey(name));
}
