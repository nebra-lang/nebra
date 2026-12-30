using Antlr4.Runtime;
using Antlr4.Runtime.Tree;
using Nebra.Diagnostics;

namespace Nebra.IR;

internal partial class IRVisitor
{
    /// <summary>What to write instead of a word that marks a class member in other languages.</summary>
    private static readonly Dictionary<string, string> ModifiersOfOtherLanguages = new(StringComparer.Ordinal)
    {
        ["private"] = "a member only its class can use is declared with `local`",
        ["public"] = "leave it out, a member is public unless it is declared with `local` or `protected`",
        ["readonly"] = "a member that cannot be written is a getter: `get name(): type`",
        ["final"] = "leave it out, Nebra has no such modifier",
        ["virtual"] = "leave it out, every method can be overridden",
    };

    /// <summary>
    /// Reports a field that is only the name of a modifier in front of another member, as in
    /// <c>private balance: number</c>: a class field needs neither a type nor a line of its own, so
    /// it would declare a field called <c>private</c>.
    /// </summary>
    private bool IsModifierOfOtherLanguage(NebraParser.ClassFieldMemberContext field, NebraParser.ClassDeclContext declaration) =>
        field.classField().NAME() is { } name && IsModifierOfOtherLanguage(name, field, declaration.classMember());

    private bool IsModifierOfOtherLanguage(NebraParser.DeclareClassFieldMemberContext field, NebraParser.DeclareClassMemberContext[] members) =>
        field.declareFieldName().NAME() is { } name && IsModifierOfOtherLanguage(name, field, members);

    private bool IsModifierOfOtherLanguage(ITerminalNode name, ParserRuleContext field, ParserRuleContext[] members)
    {
        if (!ModifiersOfOtherLanguages.TryGetValue(name.GetText(), out var help)) return false;

        var next = members.ElementAtOrDefault(Array.IndexOf(members, field) + 1);
        if (next == null || next.Start.Line != field.Stop.Line) return false;

        diag.ReportWithHelp(SpanFromTerm(name), DiagnosticCode.ErrUnexpectedToken, help, null, $"unexpected `{name.GetText()}`");
        return true;
    }

    /// <summary>
    /// The <c>get</c> or <c>set</c> in front of a <c>constructor</c> on the same line, which the grammar takes for a field
    /// followed by the constructor of the class: any other name behind the word makes an accessor of that name.
    /// </summary>
    private static ITerminalNode? NameOfAccessorCalledConstructor(ParserRuleContext member, ParserRuleContext next)
    {
        if (member is not NebraParser.ClassFieldMemberContext field || field.classField() is not { ChildCount: 1 } declared) return null;
        if (next is not NebraParser.ClassConstructorMemberContext constructor || constructor.LOCAL() != null || constructor.annotationList().ChildCount > 0) return null;

        var name = declared.NAME();
        return name?.GetText() is "get" or "set" && field.LOCAL() == null && field.PROTECTED() == null && field.STATIC() == null
            && name.Symbol.Line == constructor.Start.Line ? name : null;
    }
}
