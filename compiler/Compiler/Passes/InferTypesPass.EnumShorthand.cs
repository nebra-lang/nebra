using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The names used as values that have no declaration in scope, in the order they were met.
    /// Each one an enum is expected for reads as a member of it; the rest are reported once
    /// every body is resolved.
    /// </summary>
    private readonly Dictionary<NameExpr, PassContext> _unresolvedNames = [];

    /// <summary>Those that are the whole pattern of a <c>case</c>, with the type of the matched value.</summary>
    private readonly Dictionary<NameExpr, string> _patternNames = [];

    private const int LongestTypeInHelp = 40;

    /// <summary>
    /// The type of a name without a declaration in scope: the enum it was read as a member of, or
    /// <c>any</c> until one is expected for it. In the REPL it is a global as long as none is.
    /// </summary>
    private TypID SynthesizeUnresolvedName(PassContext pc, NameExpr name)
    {
        if (name.Enum != null) return name.Enum.ID;
        if (pc.Config.ReplMode) return LookupSymbolType(pc, name.Name.Sym);

        _unresolvedNames[name] = pc;
        return pc.Types.PrimAny.ID;
    }

    /// <summary>
    /// The enum type of <paramref name="value"/> where a value of <paramref name="expected"/> is
    /// wanted and <paramref name="value"/> is a name without a declaration that names a member of
    /// the one enum expected, as <c>RED</c> in <c>local color: Color = RED</c>; <c>null</c> otherwise.
    /// </summary>
    private TypID? EnumMemberFor(PassContext pc, Expr value, TypID expected)
    {
        if (value is not NameExpr { IsUnresolved: true } name || expected == TypID.Invalid) return null;
        if (name.Enum != null) return name.Enum.ID;

        var candidates = EnumsIn(pc, expected)
            .Select(enumType => (Enum: enumType, Member: enumType.Members.FirstOrDefault(member => member.Name == name.Name.Name)))
            .Where(candidate => candidate.Member != null)
            .DistinctBy(candidate => candidate.Enum.ID)
            .ToList();
        if (candidates.Count != 1) return null;

        name.Enum = candidates[0].Enum;
        name.EnumMember = candidates[0].Member;
        name.Name.Sym = SymID.Invalid;
        name.Type = name.Enum.ID;
        return name.Enum.ID;
    }

    private IEnumerable<EnumType> EnumsIn(PassContext pc, TypID expected)
    {
        if (!pc.Pkg!.Types.GetByID(Evaluate(pc, expected), out var type)) return [];

        return type switch
        {
            EnumType enumType => [enumType],
            UnionType union => union.Types.SelectMany(member => EnumsIn(pc, member.ID)),
            TypeParameterType { ExtendsBound: { } bound } => EnumsIn(pc, bound),
            _ => [],
        };
    }

    /// <summary>
    /// Reads an operand of a comparison that is a name without a declaration as a member
    /// of the enum the other operand is, as <c>color == RED</c>.
    /// </summary>
    private void AdoptComparedEnumMember(PassContext pc, BinaryExpr bin, TypID left, TypID right)
    {
        if (bin.Op is not (BinaryOp.Eq or BinaryOp.Neq or BinaryOp.Lt or BinaryOp.Gt or BinaryOp.Lte or BinaryOp.Gte)) return;

        AdoptComparedType(bin.Right, left);
        AdoptComparedType(bin.Left, right);

        void AdoptComparedType(Expr operand, TypID other)
        {
            if (operand is NameExpr { IsUnresolved: true } name) name.ExpectedType = other;
            EnumMemberFor(pc, operand, other);
        }
    }

    /// <summary>
    /// Reports every name without a declaration that no enum was expected for. One that is a pattern
    /// was meant to name the matched value, so its uses are not reported as well.
    /// </summary>
    private void ReportUnresolvedNames()
    {
        var unknown = _unresolvedNames.Where(entry => entry.Key.Enum == null).ToList();
        var bindings = unknown.Where(entry => _patternNames.ContainsKey(entry.Key)).Select(entry => (entry.Value, entry.Key.Name.Name)).ToHashSet();
        foreach (var (name, pc) in unknown)
        {
            var text = name.Name.Name;
            if (_patternNames.TryGetValue(name, out var matched))
                pc.Diag.ReportWithHelp(name.Span, DiagnosticCode.ErrUndeclaredSymbol, $"write `case {text}: {matched}` to give the matched value this name", null, text);
            else if (!bindings.Contains((pc, text)))
                ResolveNamesPass.ReportUndeclared(pc, name.Name, name.ID);
        }

        _unresolvedNames.Clear();
        _patternNames.Clear();
    }
}
