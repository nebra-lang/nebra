using Nebra.Compiler.Annotations;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    private readonly HashSet<ClassType> _classesWithDefaults = [];

    /// <summary>One signature an interface declares for a method, with the interface it comes from.</summary>
    private sealed record ContractMethod(InterfaceType Contract, string Name, FunctionType Signature, InterfaceMethodNode Node, Side Side, bool IsOnly)
    {
        public bool HasSelf => Node.IsMethod;

        /// <summary>Whether a class can take the method over: it has a body, here or in the library the interface describes.</summary>
        public bool HasDefault => Node.IsDefault || BuiltinAnnotations.ExtractCompiled(Node.Annotations) != null;
    }

    /// <summary>The interfaces <paramref name="classType"/> names itself, each followed by the ones it extends.</summary>
    private static IEnumerable<InterfaceType> ContractsOf(ClassType classType) =>
        classType.Interfaces.SelectMany(contract => Type.BaseInterfacesOf(contract).Prepend(contract)).Distinct();

    private static IEnumerable<ContractMethod> MethodsOf(InterfaceType contract)
    {
        foreach (var (name, overloads) in contract.MethodOverloads)
        {
            var nodes = contract.MethodOverloadNodes[name];
            var sides = contract.MethodOverloadSides[name];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var isOnly = overloads.Select(overload => OverloadSignature.Key(overload, false)).Distinct().Count() == 1;
            for (var i = 0; i < overloads.Count; i++)
            {
                if (seen.Add(OverloadSignature.Key(overloads[i], false)))
                    yield return new ContractMethod(contract, name, overloads[i], nodes[i], sides[i], isOnly);
            }
        }
    }

    /// <summary>
    /// Gives a class the default methods of its interfaces that it neither declares nor inherits.
    /// Runs once the members of every class are declared and before any body is resolved, so a
    /// body sees the same members whether it stands above or below the class.
    /// </summary>
    private void TakeOverDefaults(PassContext pc, ClassType classType)
    {
        if (!_classesWithDefaults.Add(classType)) return;
        if (classType.BaseClass != null) TakeOverDefaults(pc, classType.BaseClass.Definition);
        if (classType.Interfaces.Count == 0) return;

        foreach (var method in ContractsOf(classType).SelectMany(MethodsOf).Where(method => method.HasDefault).ToList())
            TakeOverDefault(pc, classType, method);

        if (classType.InheritedDefaults.Count > 0) pc.Types.CompleteMembers(classType);
    }

    private void TakeOverDefault(PassContext pc, ClassType classType, ContractMethod method)
    {
        var key = OverloadSignature.Key(method.Signature, false);
        if (classType.InheritedDefaults.Find(taken => taken.Name == method.Name && OverloadSignature.Key(taken.Signature, !taken.IsStatic) == key) is { } chosen)
        {
            if (IsMoreSpecific(pc, classType, chosen, method)) ReplaceDefault(pc, classType, chosen, method);
            return;
        }

        var overloads = OverloadSignature.VisibleOverloads(classType, method.Name, !method.HasSelf);
        if (method.IsOnly && overloads.Any(overload => overload.Owner == classType)) return;
        if (classType.MembersNamed(method.Name).Any(member => member.Owner is ClassType && (member.Kind != MemberKind.Method || member.IsStatic == method.HasSelf))) return;

        var implementation = overloads.Find(overload => AcceptsCallsOf(pc, overload.Function, method));
        if (implementation.Owner != null)
        {
            var inherited = implementation.Owner.InheritedDefaults.Find(taken => taken.Name == method.Name && taken.Signature == implementation.Function);
            if (inherited == null || implementation.Owner == classType || !IsMoreSpecific(pc, classType, inherited, method)) return;
        }

        AddDefault(pc, classType, method);
    }

    private void AddDefault(PassContext pc, ClassType classType, ContractMethod method)
    {
        var signature = method.HasSelf ? WithSelfParam(pc, classType, method.Signature) : method.Signature;
        var (primary, overloads, sides, memberSides) = method.HasSelf
            ? (classType.Methods, classType.MethodOverloads, classType.MethodOverloadSides, classType.MethodSides)
            : (classType.StaticMethods, classType.StaticMethodOverloads, classType.StaticMethodOverloadSides, classType.StaticMethodSides);
        var declared = primary.GetValueOrDefault(method.Name);

        AppendOverload(primary, overloads, sides, method.Name, signature, method.Side);
        if (declared != null) primary[method.Name] = declared;
        if (method.Side != Side.All) memberSides.TryAdd(method.Name, method.Side);
        classType.MemberDeclarations.TryAdd(method.Name, method.Node.Name);
        classType.InheritedDefaults.Add(new InheritedDefault(method.Name, method.Node, signature, method.Contract));
    }

    private void ReplaceDefault(PassContext pc, ClassType classType, InheritedDefault chosen, ContractMethod method)
    {
        var signature = method.HasSelf ? WithSelfParam(pc, classType, method.Signature) : method.Signature;
        var (primary, overloads) = method.HasSelf ? (classType.Methods, classType.MethodOverloads) : (classType.StaticMethods, classType.StaticMethodOverloads);

        overloads[method.Name][overloads[method.Name].IndexOf(chosen.Signature)] = signature;
        if (primary[method.Name] == chosen.Signature) primary[method.Name] = signature;
        classType.InheritedDefaults[classType.InheritedDefaults.IndexOf(chosen)] = new InheritedDefault(method.Name, method.Node, signature, method.Contract);
    }

    /// <summary>
    /// Settles a default that <paramref name="candidate"/> offers after <paramref name="chosen"/>
    /// already supplied one, to the class itself or to one it extends. An interface extending the
    /// other is the more specific and wins, the same body reached twice is no conflict, and two
    /// unrelated bodies are reported, since nothing says which one the class runs.
    /// </summary>
    private static bool IsMoreSpecific(PassContext pc, ClassType classType, InheritedDefault chosen, ContractMethod candidate)
    {
        if (chosen.Method == candidate.Node || ReachesThroughBaseInterfaces(chosen.Contract, candidate.Contract)) return false;
        if (ReachesThroughBaseInterfaces(candidate.Contract, chosen.Contract)) return true;

        if (classType.IsCompiledFromSource && classType.DeclaredAt is { } declaration)
            pc.Diag.Report(declaration.Span, DiagnosticCode.ErrAmbiguousDefaultMethod,
                classType.Name, candidate.Name, chosen.Contract.Name, candidate.Contract.Name);
        return false;
    }

    /// <summary>
    /// Whether <paramref name="implementation"/> can be called with everything a caller holding the
    /// interface passes to <paramref name="method"/>: parameters are contravariant, and those beyond
    /// the ones the interface declares have to be optional.
    /// </summary>
    private bool AcceptsCallsOf(PassContext pc, FunctionType implementation, ContractMethod method)
    {
        implementation = WithTypeParametersOf(pc, implementation, method.Signature);
        var offset = method.HasSelf ? 1 : 0;
        var declared = method.Signature.ParamTypes;
        if (HasRequiredParamsBeyond(implementation, offset, declared.Count) || (method.Signature.IsVararg && !implementation.IsVararg)) return false;
        if (!OverloadSignature.TakesCallbackOf(implementation, method.Signature, offset)) return false;

        return TakesVarargsOf(pc, implementation, method.Signature) && declared.Select((type, index) => (type, index)).All(parameter =>
            ParameterAt(pc, implementation, parameter.index + offset) is { } own && IsTypeAssignable(pc, own.ID, parameter.type.ID));
    }

    /// <summary>Whether the varargs of <paramref name="implementation"/> take those a caller of <paramref name="declared"/> may pass, where both have some.</summary>
    private bool TakesVarargsOf(PassContext pc, FunctionType implementation, FunctionType declared) =>
        !declared.IsVararg || implementation.VarargType is not { } taken || IsTypeAssignable(pc, taken.ID, (declared.VarargType ?? pc.Types.PrimAny).ID);

    /// <summary>The type of the argument at <paramref name="index"/>, the one of the varargs behind the last parameter; <c>null</c> when the function takes no such argument.</summary>
    private static Type? ParameterAt(PassContext pc, FunctionType function, int index)
    {
        if (index < function.ParamTypes.Count) return function.ParamTypes[index];
        return function.IsVararg ? function.VarargType ?? pc.Types.PrimAny : null;
    }

    /// <summary>
    /// Reports every member the interfaces of a class require that it does not have, and every one
    /// it has in a form that breaks the promise the interface makes. The members of the interfaces
    /// an interface extends count as its own. A method with a default is never missing.
    /// <para>
    /// A <c>declare class</c> is exempt from the requirement: it describes an externally
    /// implemented type, so the members it takes from an interface are provided by that
    /// implementation and need not be restated. Member lookup reaches them through
    /// <see cref="ResolveInterfaceMethodOnClass"/> instead.
    /// </para>
    /// </summary>
    private void CheckInterfaceImplementation(PassContext pc, ClassDecl cd, ClassType classType)
    {
        var seen = new HashSet<(string Name, string? Parameters, bool HasSelf, TypID Type)>();
        var contracts = ContractsOf(classType).ToList();
        foreach (var contract in contracts)
        {
            var extending = contracts.FindAll(other => other != contract && ReachesThroughBaseInterfaces(other, contract));
            var declaredAgain = extending.SelectMany(MethodsOf).Select(method => (method.Name, OverloadSignature.Key(method.Signature, false), method.HasSelf)).ToHashSet();
            foreach (var method in MethodsOf(contract))
            {
                var parameters = OverloadSignature.Key(method.Signature, false);
                if (!declaredAgain.Contains((method.Name, parameters, method.HasSelf)) && seen.Add((method.Name, parameters, method.HasSelf, method.Signature.ReturnType.ID)))
                    CheckImplementedMethod(pc, cd, classType, method);
            }

            foreach (var (name, field) in contract.Fields)
            {
                if (!extending.Exists(other => other.Fields.ContainsKey(name)) && seen.Add((name, null, false, field.Type.ID)))
                    CheckImplementedField(pc, cd, classType, contract, name, field.Type);
            }
        }
    }

    private void CheckImplementedMethod(PassContext pc, ClassDecl cd, ClassType classType, ContractMethod method)
    {
        var overloads = OverloadSignature.VisibleOverloads(classType, method.Name, !method.HasSelf);
        var members = classType.MembersNamed(method.Name).Where(member => member.Owner is ClassType).ToList();
        var hidden = members.Find(member => member.Visibility != MemberVisibility.Public);
        if (hidden != null && !cd.IsDeclare)
        {
            ReportMissingMember(pc, cd, method.Contract, ShownName(pc, method),
                $"'{hidden.Name}' is {hidden.Visibility.ToString().ToLowerInvariant()} in '{hidden.OwnerName}', but '{method.Contract.Name}' makes it available everywhere");
            return;
        }

        if (ImplementationOf(pc, classType, method, overloads) is { } implementation)
        {
            CheckImplementedResult(pc, cd, classType, method, implementation.Function);
            CheckOverloadsTriedBefore(pc, cd, classType, method, implementation);
            return;
        }

        if (method.IsOnly && overloads.Count == 1)
        {
            CheckImplementedParameters(pc, cd, method, overloads[0].Function);
            return;
        }

        if (method.HasDefault && members.Count == 0) return;
        if (cd.IsDeclare) return;

        if (members.Find(member => member.Kind == MemberKind.Method && member.IsStatic == method.HasSelf) is { } other)
        {
            pc.Diag.Report(MemberSpan(cd, other), DiagnosticCode.ErrInterfaceMemberKind, method.Name, method.HasSelf ? "method" : "function",
                method.Contract.Name, cd.Name.Name, method.HasSelf ? "an instance method" : "a static function");
            return;
        }

        if (method.HasDefault && members.Exists(member => member.Kind == MemberKind.Method)) return;
        if (!method.HasSelf && members.Exists(member => member.Kind == MemberKind.Field && IsTypeAssignable(pc, method.Signature.ID, member.Type.ID))) return;

        ReportMissingMember(pc, cd, method.Contract, ShownName(pc, method), null);
    }

    /// <summary>Why an async method cannot add parameters, optional or not.</summary>
    private const string CallbackHelp = "the callback of an 'await' is passed behind the parameters '{0}' declares, so an async method cannot take further ones";

    private string ShownName(PassContext pc, ContractMethod method) =>
        method.IsOnly ? method.Name : $"{method.Name}({ParameterList(pc, method.Signature, false)})";

    private static void ReportMissingMember(PassContext pc, ClassDecl cd, InterfaceType contract, string name, string? help)
    {
        if (help == null) pc.Diag.Report(cd.Span, DiagnosticCode.ErrMissingInterfaceMember, cd.Name.Name, name, contract.Name);
        else pc.Diag.ReportWithHelp(cd.Span, DiagnosticCode.ErrMissingInterfaceMember, help, null, cd.Name.Name, name, contract.Name);
    }

    /// <summary>Where the class declares <paramref name="member"/>, or its header for one it inherits.</summary>
    private static TextSpan MemberSpan(ClassDecl cd, ClassMember member)
    {
        IEnumerable<NameRef> names = member.Kind switch
        {
            MemberKind.Field => cd.Fields.Select(field => field.Name),
            MemberKind.Method => cd.Methods.Where(method => method.IsStatic == member.IsStatic).Select(method => method.Name),
            _ => cd.Accessors.Where(accessor => accessor.Kind == (member.Kind == MemberKind.Getter ? AccessorKind.Getter : AccessorKind.Setter)).Select(accessor => accessor.Name),
        };
        return names.FirstOrDefault(name => name.Name == member.Name)?.Span ?? cd.Name.Span;
    }

    /// <summary>
    /// Names what keeps the only method of a name from taking the calls the interface allows. A
    /// member inherited from a base class has no declaration in this class, so the mismatch is
    /// reported on the class header, where the <c>implements</c> promise was made.
    /// </summary>
    private void CheckImplementedParameters(PassContext pc, ClassDecl cd, ContractMethod method, FunctionType implementation)
    {
        var span = MethodSpan(cd, method);
        var declared = method.Signature.ParamTypes;
        implementation = WithTypeParametersOf(pc, implementation, method.Signature);
        var offset = method.HasSelf ? 1 : 0;
        var parameterCount = implementation.ParamTypes.Count - offset;

        if ((parameterCount < declared.Count && !implementation.IsVararg) || HasRequiredParamsBeyond(implementation, offset, declared.Count))
        {
            pc.Diag.Report(span, DiagnosticCode.ErrInterfaceMethodArity, method.Name, cd.Name.Name, parameterCount, method.Contract.Name, declared.Count);
            return;
        }

        if (parameterCount > declared.Count && !OverloadSignature.TakesCallbackOf(implementation, method.Signature, offset))
        {
            pc.Diag.ReportWithHelp(span, DiagnosticCode.ErrInterfaceMethodArity, string.Format(CallbackHelp, method.Contract.Name), null,
                method.Name, cd.Name.Name, parameterCount, method.Contract.Name, declared.Count);
            return;
        }

        for (var i = 0; i < declared.Count; i++)
        {
            var own = ParameterAt(pc, implementation, i + offset)!;
            if (IsTypeAssignable(pc, own.ID, declared[i].ID)) continue;

            pc.Diag.Report(span, DiagnosticCode.ErrInterfaceMethodParamType,
                i + offset < implementation.ParamNames.Count ? implementation.ParamNames[i + offset] : "...", method.Name, cd.Name.Name, TypeName(pc, own.ID),
                method.Contract.Name, TypeName(pc, declared[i].ID));
        }

        if (!TakesVarargsOf(pc, implementation, method.Signature))
            pc.Diag.Report(span, DiagnosticCode.ErrInterfaceMethodParamType, implementation.ParamNames.ElementAtOrDefault(implementation.ParamTypes.Count) ?? "...", method.Name, cd.Name.Name,
                TypeName(pc, implementation.VarargType!.ID), method.Contract.Name, TypeName(pc, (method.Signature.VarargType ?? pc.Types.PrimAny).ID));

        if (method.Signature.IsVararg && !implementation.IsVararg)
            pc.Diag.Report(span, DiagnosticCode.ErrInterfaceMethodVararg, method.Name, cd.Name.Name, method.Contract.Name);
    }

    /// <summary>
    /// Checks what a method that takes the calls of an interface gives back: a value fitting the
    /// one the interface promises, awaited by both or by neither.
    /// </summary>
    private void CheckImplementedResult(PassContext pc, ClassDecl cd, ClassType classType, ContractMethod method, FunctionType implementation)
    {
        var span = MethodSpan(cd, method);
        implementation = WithTypeParametersOf(pc, implementation, method.Signature);
        if (implementation.IsAsync != method.Signature.IsAsync)
        {
            pc.Diag.Report(span, DiagnosticCode.ErrOverrideAsync, method.Name, cd.Name.Name, $"method of interface '{method.Contract.Name}'");
            return;
        }

        var promised = method.Signature.ReturnType;
        var isGenerated = cd.IsDeclare && classType.IsCompiledFromSource;
        var leavesReturnOpen = isGenerated || cd.Methods.Any(candidate => candidate.ReturnType == null && candidate.IsStatic != method.HasSelf && candidate.Name.Name == method.Name);
        if (promised.ID == pc.Types.PrimNil.ID && leavesReturnOpen) return;
        if (IsTypeAssignable(pc, promised.ID, implementation.ReturnType.ID)) return;

        pc.Diag.Report(span, DiagnosticCode.ErrInterfaceMethodReturnType, method.Name, cd.Name.Name,
            TypeName(pc, implementation.ReturnType.ID), method.Contract.Name, TypeName(pc, promised.ID));
    }

    private static TextSpan MethodSpan(ClassDecl cd, ContractMethod method) =>
        cd.Methods.Find(candidate => candidate.IsStatic != method.HasSelf && candidate.Name.Name == method.Name)?.Name.Span ?? cd.Name.Span;

    /// <summary>
    /// Compares a field, or a getter and a setter, with the interface field it implements. Fields are
    /// read and written through the interface, so the types have to match in both directions. One
    /// that may be <c>nil</c> may be left out, as in a table.
    /// </summary>
    private void CheckImplementedField(PassContext pc, ClassDecl cd, ClassType classType, InterfaceType contract, string name, Type expected)
    {
        var named = classType.MembersNamed(name).Where(member => member.Owner is ClassType).ToList();
        if (named.Count == 0 && IsNullable(pc, expected.ID)) return;

        var members = named.FindAll(member => member.Kind != MemberKind.Method);
        var read = members.Find(member => member.Kind != MemberKind.Setter);
        var written = members.Find(member => member.Kind != MemberKind.Getter);
        if (read == null || written == null)
        {
            var isIncomplete = members.Count > 0;
            var help = isIncomplete ? $"'{name}' can be read and assigned through '{contract.Name}', so '{cd.Name.Name}' needs a {(read == null ? "getter" : "setter")} as well" : null;
            if (!cd.IsDeclare) ReportMissingMember(pc, cd, contract, name, help);
            return;
        }

        if (members.Find(member => member.Visibility != MemberVisibility.Public) is { } hidden && !cd.IsDeclare)
        {
            ReportMissingMember(pc, cd, contract, name,
                $"'{name}' is {hidden.Visibility.ToString().ToLowerInvariant()} in '{hidden.OwnerName}', but '{contract.Name}' makes it available everywhere");
            return;
        }

        var mismatch = !IsTypeAssignable(pc, expected.ID, read.ValueType.ID) ? read
            : !IsTypeAssignable(pc, written.ValueType.ID, expected.ID) ? written
            : null;
        if (mismatch != null)
            pc.Diag.Report(MemberSpan(cd, mismatch), DiagnosticCode.ErrInterfaceFieldType, name, cd.Name.Name,
                TypeName(pc, mismatch.ValueType.ID), contract.Name, TypeName(pc, expected.ID));
    }

    /// <summary>
    /// Whether a function of a table can stand for <paramref name="method"/> of
    /// <paramref name="contract"/>. A <c>method</c> hands it the table first, which it may type as it
    /// likes when it calls that parameter <c>self</c>.
    /// </summary>
    private bool FitsInterfaceMethod(PassContext pc, InterfaceType contract, string method, Type given)
    {
        if (given is not FunctionType function) return given.Kind is TypeKind.PrimitiveFunction or TypeKind.PrimitiveAny;

        var expected = contract.MethodOverloads.GetValueOrDefault(method) ?? [contract.Methods[method]];
        if (!contract.MethodNodes.TryGetValue(method, out var node) || !node.IsMethod || expected.Any(StartsWithSelfParam))
            return expected.Any(overload => IsFunctionAssignable(pc, overload, function));

        var receiver = StartsWithSelfParam(function) ? function.ParamTypes[0] : contract;
        return expected.Any(overload => IsFunctionAssignable(pc, WithSelfParam(pc, receiver, overload), function));
    }
}
