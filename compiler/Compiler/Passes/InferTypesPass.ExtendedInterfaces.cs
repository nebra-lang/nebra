using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>A field an interface declares, or one signature of a method.</summary>
    private sealed record PromisedMember(InterfaceType Owner, string Name, Type Type, ContractMethod? Method)
    {
        /// <summary>
        /// Whether both stand for the same place of an object: a field and anything else of that name, or methods that
        /// take the same arguments.
        /// </summary>
        public bool IsSamePlaceAs(PromisedMember other) => Name == other.Name
            && (Method == null || other.Method == null || Method.HasSelf != other.Method.HasSelf
                || OverloadSignature.Key(Method.Signature, false) == OverloadSignature.Key(other.Method.Signature, false));
    }

    private static List<PromisedMember> OwnMembersOf(InterfaceType contract) =>
    [
        .. contract.Fields.Select(field => new PromisedMember(contract, field.Key, field.Value.Type, null)),
        .. MethodsOf(contract).Select(method => new PromisedMember(contract, method.Name, method.Signature, method)),
    ];

    /// <summary>
    /// Compares the members of an interface or contract with those of the ones it extends. An object of it is one of
    /// theirs as well, so a member declared again has to fit what they promise, and theirs have to fit each other.
    /// </summary>
    private void CheckExtendedMembers(PassContext pc, InterfaceDecl declaration)
    {
        if (declaration.BaseInterfaces.Count == 0) return;
        if (!pc.Types.GetByID(LookupSymbolType(pc, declaration.Name.Sym), out var declared) || declared is not InterfaceType contract) return;

        var own = OwnMembersOf(contract);
        var taken = new List<PromisedMember>();
        var reported = new HashSet<string>();
        foreach (var member in Type.BaseInterfacesOf(contract).SelectMany(OwnMembersOf))
        {
            var again = own.FindAll(candidate => candidate.IsSamePlaceAs(member));
            if (again.Find(candidate => !Keeps(pc, candidate, member)) is { } broken && reported.Add(member.Name))
                ReportContradiction(pc, MemberSpan(declaration, member.Name), broken, member);
            if (again.Count > 0) continue;

            if (taken.Find(other => other.IsSamePlaceAs(member) && !Keeps(pc, other, member) && !Keeps(pc, member, other)) is { } first && reported.Add(member.Name))
                ReportContradiction(pc, declaration.Name.Span, member, first);
            taken.Add(member);
        }
    }

    /// <summary>Whether <paramref name="member"/> can be used wherever <paramref name="promised"/> is expected.</summary>
    private bool Keeps(PassContext pc, PromisedMember member, PromisedMember promised)
    {
        if (member.Method == null || promised.Method == null)
            return member.Method == promised.Method && IsTypeAssignable(pc, promised.Type.ID, member.Type.ID);
        if (member.Method.HasSelf != promised.Method.HasSelf) return false;

        var expected = promised.Method.Signature;
        var signature = WithTypeParametersOf(pc, member.Method.Signature, expected);
        return signature.IsAsync == expected.IsAsync && IsTypeAssignable(pc, expected.ReturnType.ID, signature.ReturnType.ID);
    }

    /// <summary>
    /// Reports a field that an earlier declaration of the same interface, with which this one is merged, gives a type
    /// that does not go together with <paramref name="type"/>.
    /// </summary>
    private void CheckMergedField(PassContext pc, InterfaceType contract, NameRef name, Type type)
    {
        if (!contract.Fields.TryGetValue(name.Name, out var earlier)) return;
        if (IsTypeAssignable(pc, earlier.Type.ID, type.ID) || IsTypeAssignable(pc, type.ID, earlier.Type.ID)) return;

        ReportMerged(pc, contract, name, type, earlier.Type);
    }

    /// <summary>The counterpart of <see cref="CheckMergedField"/> for a method an earlier declaration has with the same parameters.</summary>
    private void CheckMergedMethod(PassContext pc, InterfaceType contract, InterfaceDecl declaration, InterfaceMethodNode method, FunctionType signature)
    {
        if (!contract.MethodOverloadNodes.TryGetValue(method.Name.Name, out var nodes)) return;

        var parameters = OverloadSignature.Key(signature, false);
        var (node, earlier) = nodes.Zip(contract.MethodOverloads[method.Name.Name])
            .FirstOrDefault(overload => !declaration.Methods.Contains(overload.First) && OverloadSignature.Key(overload.Second, false) == parameters);
        if (node == null || node.IsMethod == method.IsMethod && IsTypeAssignable(pc, earlier.ReturnType.ID, signature.ReturnType.ID)) return;

        ReportMerged(pc, contract, method.Name, signature, earlier);
    }

    private void ReportMerged(PassContext pc, InterfaceType contract, NameRef name, Type type, Type earlier) =>
        pc.Diag.ReportWithHelp(name.Span, DiagnosticCode.ErrContradictingMember, "declarations of the same name are merged, so they have to agree about it", null,
            name.Name, TypeName(pc, type.ID), $"'{contract.Name}'", TypeName(pc, earlier.ID), "an earlier declaration of it");

    private static TextSpan MemberSpan(InterfaceDecl declaration, string name) =>
        (declaration.Fields.Find(field => field.Name.Name == name)?.Name ?? declaration.Methods.Find(method => method.Name.Name == name)?.Name ?? declaration.Name).Span;

    private void ReportContradiction(PassContext pc, TextSpan span, PromisedMember member, PromisedMember promised)
    {
        pc.Diag.Report(span, DiagnosticCode.ErrContradictingMember, member.Name, Described(member), $"'{member.Owner.Name}'", Described(promised), $"'{promised.Owner.Name}'");

        string Described(PromisedMember described) =>
            described.Method == null ? TypeName(pc, described.Type.ID) : $"{(described.Method.HasSelf ? "method" : "function")} {TypeName(pc, described.Type.ID)}";
    }
}
