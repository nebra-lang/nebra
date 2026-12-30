using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Types <c>text[key]</c>. A string has no elements: Lua looks the key up in the string library,
    /// so only the name of a function of it gives something. <c>null</c> for any other
    /// <paramref name="type"/>.
    /// </summary>
    private TypID? EntryOfString(PassContext pc, IndexAccessExpr access, Type type, TypID key)
    {
        if (!OperandsOf(pc, type.ID).TrueForAll(operand => operand.Kind == TypeKind.PrimitiveString)) return null;
        if (ReportsChangedString(pc, access, access.Object, type)) return pc.Types.PrimAny.ID;

        if (KeysOf(pc, access, key) is not { } names)
        {
            if (key == pc.Types.PrimAny.ID || TakesUnknownKey(pc, key)) return pc.Types.PrimAny.ID;

            pc.Diag.ReportWithHelp(access.Object.Span, DiagnosticCode.ErrTypeNotIndexable, $"a string has no elements; '{NameOfText(access.Object)}:sub(1, 1)' gives its first character", null, TypeName(pc, type.ID));
            return pc.Types.PrimAny.ID;
        }

        if (OpenLibraryMember(pc, pc.Types.PrimString) is { } open) return open.ID;

        var functions = names.Select(name => (Name: name, Function: LibraryMethodOf(pc.Types.PrimString, name))).ToList();
        if (functions.Find(entry => entry.Function == null) is { Name: { } unknown })
        {
            var isExtension = FindExtension(pc, type, ExtensionMemberKind.Getter, unknown) != null || FindExtension(pc, type, ExtensionMemberKind.Method, unknown) != null;
            pc.Diag.ReportWithHelp(access.Index.Span, DiagnosticCode.ErrNoSuchField,
                isExtension ? $"'{unknown}' belongs to an extension, which is only known by its name after '.' or ':'" : "check the name for a typo", null, TypeName(pc, type.ID), unknown);
            return pc.Types.PrimAny.ID;
        }

        return JoinTypes(pc, functions.Select(entry => (Type)entry.Function!));
    }

    /// <summary>Reports an assignment to <paramref name="target"/>, a member of the string <paramref name="text"/>.</summary>
    private bool ReportsChangedString(PassContext pc, Expr target, Expr text, Type type)
    {
        if (!ReferenceEquals(target, _assignmentTarget)) return false;

        pc.Diag.ReportWithHelp(text.Span, DiagnosticCode.ErrTypeNotIndexable, $"a string cannot be changed; assign a new one to '{NameOfText(text)}'", null, TypeName(pc, type.ID));
        return true;
    }

    private static string NameOfText(Expr text) => Unparen(text) is NameExpr name ? name.Name.Name : "text";
}
