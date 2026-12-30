using Nebra.Compiler.Annotations;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Reports members a class declares more than once. A getter and a setter share one name, and so
    /// do the overloads of a method: two methods only collide when they agree on both their
    /// parameters and their <c>@side</c>. Everything else needs a name of its own, as all members
    /// end up in the same tables. A declared class describes the tables of a host and is only
    /// checked for members of the same kind.
    /// </summary>
    private void CheckDuplicateMembers(PassContext pc, ClassDecl cd)
    {
        var declared = cd.Fields.Select(field => (field.Name, Kind: field.IsStatic && !cd.IsDeclare ? "static field" : "field", Variant: ""))
            .Concat(cd.Accessors.Select(accessor => (accessor.Name, Kind: "accessor", Variant: accessor.Kind.ToString())))
            .Concat(cd.Methods.Select(method => (method.Name, Kind: method.IsStatic ? "static method" : "method", Variant: MethodKey(pc, method))))
            .OrderBy(member => member.Name.Span.StartLn).ThenBy(member => member.Name.Span.StartCol);

        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        var members = new HashSet<(string Name, string Kind, string Variant)>();
        foreach (var (name, kind, variant) in declared.Where(member => !member.Name.IsMissing))
        {
            var isOtherKind = !kinds.TryAdd(name.Name, kind) && kinds[name.Name] != kind && !cd.IsDeclare;
            if (members.Add((name.Name, kind, variant)) && !isOtherKind) continue;

            pc.Diag.Report(name.Span, DiagnosticCode.ErrDuplicateClassMember, name.Name);
        }
    }

    /// <summary>
    /// Renders a method's declared parameter types and side as a comparable key. Two methods sharing
    /// it are the same overload, not two of them.
    /// </summary>
    private static string MethodKey(PassContext pc, ClassMethodNode method)
    {
        var parameters = method.Parameters.Select(parameter =>
        {
            var type = parameter.TypeAnnotation != null && parameter.TypeAnnotation.ResolvedType != TypID.Invalid
                ? parameter.TypeAnnotation.ResolvedType
                : pc.Types.PrimAny.ID;
            return (parameter.IsVararg ? "..." : "") + type.Value;
        });
        return $"({string.Join(", ", parameters)}) @{BuiltinAnnotations.ExtractSide(method.Annotations)}";
    }

    /// <summary>
    /// Compares every member of a class with the members of the same name it inherits. A private
    /// member of a base class and a member of another kind cannot be replaced, since both would
    /// share one place in the instance; a member of the same kind has to fit the one it replaces.
    /// </summary>
    private void CheckInheritedMembers(PassContext pc, ClassDecl cd, ClassType classType)
    {
        ReportOverloadNamesTaken(pc, cd, classType);
        foreach (var field in cd.Fields.Where(field => !field.Name.IsMissing))
        {
            if (ReplacedMember(pc, cd, classType, field.Name, MemberKind.Field, field.IsStatic) is { } replaced)
                CheckFieldRedeclaration(pc, cd, classType, field, replaced);
        }

        foreach (var accessor in cd.Accessors.Where(accessor => !accessor.Name.IsMissing))
        {
            var kind = accessor.Kind == AccessorKind.Getter ? MemberKind.Getter : MemberKind.Setter;
            var replaced = ReplacedMember(pc, cd, classType, accessor.Name, kind, isStatic: false);
            if (replaced == null && accessor.IsOverride && !HasInherited(classType, accessor.Name.Name) && !Type.HasUnknownParent(classType))
                pc.Diag.Report(accessor.Span, DiagnosticCode.ErrOverrideNoParent, accessor.Name.Name);
            else if (replaced != null)
                CheckAccessorOverride(pc, cd, classType, accessor, kind);
        }

        var overloadIndexes = new Dictionary<(string Name, bool IsStatic), int>();
        foreach (var method in cd.Methods.Where(method => !method.Name.IsMissing))
        {
            var (name, isStatic) = (method.Name.Name, method.IsStatic);
            var index = overloadIndexes.GetValueOrDefault((name, isStatic));
            overloadIndexes[(name, isStatic)] = index + 1;

            var function = (isStatic ? classType.StaticMethodOverloads : classType.MethodOverloads)[name][index];
            var replaced = method.IsOperator ? null : ReplacedMember(pc, cd, classType, method.Name, MemberKind.Method, isStatic);
            if (replaced != null)
                CheckMethodOverride(pc, cd, classType.BaseClass!, method, function);
            else if (method.IsOperator && classType.BaseClass != null)
                CheckOperatorOverride(pc, cd, classType.BaseClass, method, function);
            else if (method.IsOverride && !HasInherited(classType, name) && !IsInterfaceMethod(classType, name, isStatic) && !Type.HasUnknownParent(classType))
                pc.Diag.Report(method.Span, DiagnosticCode.ErrOverrideNoParent, name);
        }
    }

    private static bool HasInherited(ClassType classType, string name) => classType.InheritedMembersNamed(name).Any();

    private static bool IsInterfaceMethod(ClassType classType, string name, bool isStatic) =>
        Type.ImplementedInterfaces(classType).Any(contract => contract.Methods.ContainsKey(name) && contract.IsFunctionMember(name) == isStatic);

    /// <summary>
    /// The inherited member a declaration of <paramref name="cd"/> replaces, or <c>null</c> when
    /// there is none, or when it is one the declaration cannot replace, which is reported.
    /// </summary>
    private static ClassMember? ReplacedMember(PassContext pc, ClassDecl cd, ClassType classType, NameRef name, MemberKind kind, bool isStatic)
    {
        if (classType.InheritedMembersNamed(name.Name).FirstOrDefault() is not { } inherited) return null;

        var declared = new ClassMember(name.Name, kind, isStatic, false, MemberVisibility.Public, classType, pc.Types.PrimAny);
        if (inherited.Visibility != MemberVisibility.Private && inherited.IsSameKindAs(declared)) return inherited;
        if (cd.IsDeclare) return null;

        var visibility = inherited.Visibility == MemberVisibility.Private ? "private " : "";
        pc.Diag.Report(name.Span, DiagnosticCode.ErrInheritedMemberClash, name.Name, visibility + inherited.Description, inherited.OwnerName, cd.Name.Name, declared.Description);
        return null;
    }

    /// <summary>
    /// A field declared again gets another default value or a narrower type. Any other type would let
    /// code holding the base class read something it does not expect.
    /// </summary>
    private void CheckFieldRedeclaration(PassContext pc, ClassDecl cd, ClassType classType, ClassFieldNode field, ClassMember replaced)
    {
        var type = classType.InstanceFields[field.Name.Name].Type;
        if (cd.IsDeclare || IsTypeAssignable(pc, replaced.Type.ID, type.ID)) return;

        pc.Diag.Report(field.Name.Span, DiagnosticCode.ErrFieldRedeclaredWithOtherType, field.Name.Name, cd.Name.Name,
            TypeName(pc, type.ID), replaced.OwnerName, TypeName(pc, replaced.Type.ID));
    }

    /// <summary>
    /// Compares a method marked <c>override</c> with the one it replaces, so code holding the base
    /// class can use it unchanged. A method with other parameter types would not replace anything: it
    /// becomes an overload next to the inherited one, which stays reachable. One that replaces an
    /// inherited method without saying so is pointed out.
    /// </summary>
    private void CheckMethodOverride(PassContext pc, ClassDecl cd, ClassType baseClass, ClassMethodNode method, FunctionType function)
    {
        var (name, hasSelf) = (method.Name.Name, !method.IsStatic);
        var inherited = OverloadSignature.VisibleOverloads(baseClass, name, method.IsStatic);
        if (!method.IsOverride)
        {
            var key = OverloadSignature.Key(function, hasSelf);
            if (!method.IsAbstract && !(method.IsStatic && cd.IsDeclare) && inherited.Any(overload => OverloadSignature.Key(overload.Function, hasSelf) == key))
                pc.Diag.Report(method.Span, DiagnosticCode.WarnMissingShadowOverride, name, baseClass.Name);
            return;
        }

        if (cd.IsDeclare) return;

        var meant = OverloadSignature.Replaced(function, isOverride: true, inherited.ConvertAll(overload => overload.Function), hasSelf);
        var replaced = inherited
            .Where((overload, position) => ReplacesOverload(pc, WithTypeParametersOf(pc, function, overload.Function), overload.Function, hasSelf, inherited.Count == 1 || position == meant))
            .ToList();
        if (replaced.Count == 0)
        {
            object[] arguments = [name, cd.Name.Name, ParameterList(pc, function, hasSelf), inherited[0].Owner.Name,
                string.Join(") or (", inherited.Select(overload => ParameterList(pc, overload.Function, hasSelf)))];
            if (inherited is [{ Function: var only }] && !OverloadSignature.TakesCallbackOf(function, only))
                pc.Diag.ReportWithHelp(method.Name.Span, DiagnosticCode.ErrOverrideParameters, string.Format(CallbackHelp, inherited[0].Owner.Name), null, arguments);
            else
                pc.Diag.Report(method.Name.Span, DiagnosticCode.ErrOverrideParameters, arguments);
            return;
        }

        var (owner, declared) = (replaced[0].Owner, replaced[0].Function);
        if (function.IsAsync != declared.IsAsync)
        {
            pc.Diag.Report(method.Name.Span, DiagnosticCode.ErrOverrideAsync, name, cd.Name.Name, $"method of class '{owner.Name}'");
            return;
        }

        CheckReplacedResult(pc, cd, method, function, name, owner, declared);
    }

    /// <summary>
    /// Compares an operator with the inherited one for the same operands, whose place it takes without being marked
    /// with <c>override</c>.
    /// </summary>
    private void CheckOperatorOverride(PassContext pc, ClassDecl cd, ClassType baseClass, ClassMethodNode method, FunctionType function)
    {
        if (cd.IsDeclare) return;

        var key = OverloadSignature.Key(function, hasSelf: true);
        foreach (var (owner, declared) in OverloadSignature.VisibleOverloads(baseClass, method.Name.Name, isStatic: false).Select(overload => (overload.Owner, overload.Function)).Where(overload => OverloadSignature.Key(overload.Function, hasSelf: true) == key))
            CheckReplacedResult(pc, cd, method, function, "operator " + OperatorSymbol(method.Name.Name), owner, declared);
    }

    /// <summary>Reports a method whose result is no <paramref name="declared"/> one, which callers that know <paramref name="owner"/> rely on.</summary>
    private void CheckReplacedResult(PassContext pc, ClassDecl cd, ClassMethodNode method, FunctionType function, string name, ClassType owner, FunctionType declared)
    {
        if (method.ReturnType == null) return;

        var returned = WithTypeParametersOf(pc, function, declared).ReturnType;
        if (declared.ReturnType.ID == pc.Types.PrimNil.ID || IsTypeAssignable(pc, declared.ReturnType.ID, returned.ID)) return;

        pc.Diag.Report(method.ReturnType.Span, DiagnosticCode.ErrOverrideType, name, cd.Name.Name,
            TypeName(pc, returned.ID), owner.Name, TypeName(pc, declared.ReturnType.ID));
    }

    /// <summary>
    /// Whether <paramref name="method"/> takes the place of <paramref name="inherited"/> at
    /// runtime and accepts every call it accepts. Optional parameters may only be added, and the type of
    /// <c>...</c> only be changed, for the <paramref name="only"/> overload it can mean, as calls reach one
    /// of several by its exact types.
    /// </summary>
    private bool ReplacesOverload(PassContext pc, FunctionType method, FunctionType inherited, bool hasSelf, bool only)
    {
        var sameParameters = OverloadSignature.Key(method, hasSelf) == OverloadSignature.Key(inherited, hasSelf);
        if (!sameParameters && !(only && (OverloadSignature.AddsOptionalParameters(method, inherited, hasSelf) || OverloadSignature.DiffersInVarargs(method, inherited, hasSelf)))) return false;
        if (inherited.DefaultParams.Any(index => index < method.ParamTypes.Count && NeedsArgument(pc, method, index))) return false;

        return inherited.ParamTypes.Zip(method.ParamTypes).Skip(hasSelf ? 1 : 0).All(pair => IsTypeAssignable(pc, pair.Second.ID, pair.First.ID))
            && TakesVarargsOf(pc, method, inherited);
    }

    /// <summary>Whether a call has to pass the parameter at <paramref name="index"/>, which has neither a default nor a type that allows nil.</summary>
    private bool NeedsArgument(PassContext pc, FunctionType function, int index) =>
        !function.DefaultParams.Contains(index) && RequiresValue(pc, function.ParamTypes[index]);

    /// <summary>The parameter types of a method as a call sees them, those that may be left out marked with <c>?</c>.</summary>
    private string ParameterList(PassContext pc, FunctionType function, bool hasSelf)
    {
        var parameters = function.ParamTypes
            .Select((type, index) => TypeName(pc, type.ID) + (function.DefaultParams.Contains(index) && !IsNullable(pc, type.ID) ? "?" : ""))
            .Skip(hasSelf ? 1 : 0).ToList();
        if (function.IsVararg) parameters.Add("..." + (function.VarargType == null ? "" : TypeName(pc, function.VarargType.ID)));
        return string.Join(", ", parameters);
    }

    private void CheckAccessorOverride(PassContext pc, ClassDecl cd, ClassType classType, ClassAccessorNode accessor, MemberKind kind)
    {
        var name = accessor.Name.Name;
        if (classType.InheritedMembersNamed(name).FirstOrDefault(member => member.Kind == kind) is not { } inherited)
        {
            if (accessor.IsOverride) pc.Diag.Report(accessor.Span, DiagnosticCode.ErrOverrideNoParent, name);
            return;
        }

        if (cd.IsDeclare) return;

        var own = classType.OwnMembersNamed(name).First(member => member.Kind == kind).ValueType;
        var fits = kind == MemberKind.Getter
            ? IsTypeAssignable(pc, inherited.ValueType.ID, own.ID)
            : IsTypeAssignable(pc, own.ID, inherited.ValueType.ID);
        if (!fits)
            pc.Diag.Report(accessor.Name.Span, DiagnosticCode.ErrOverrideType, name, cd.Name.Name,
                TypeName(pc, own.ID), inherited.OwnerName, TypeName(pc, inherited.ValueType.ID));
    }

    /// <summary>
    /// Reports the abstract methods a class that is not abstract itself still has: each one that no
    /// class between it and the one declaring the method implements.
    /// </summary>
    private void CheckAbstractImplementation(PassContext pc, ClassDecl cd, ClassType classType)
    {
        if (cd.IsAbstract || cd.IsDeclare || classType.BaseClass == null) return;

        var implemented = new List<(string Name, FunctionType Function)>();
        var chain = Type.ClassChainOf(classType).ToList();
        foreach (var current in chain)
        {
            foreach (var (name, signatures) in current.AbstractOverloads)
            {
                var isOnly = OverloadSignature.VisibleOverloads(current, name, false).Count == 1;
                foreach (var signature in signatures)
                {
                    if (implemented.Any(method => method.Name == name
                        && ReplacesOverload(pc, WithTypeParametersOf(pc, method.Function, signature), signature, true, isOnly))) continue;
                    if (current == classType || cd.Methods.Any(method => method.IsOverride && !method.IsStatic && method.Name.Name == name) && isOnly) continue;

                    pc.Diag.Report(cd.Span, DiagnosticCode.ErrMissingAbstractMember, cd.Name.Name,
                        isOnly ? name : $"{name}({ParameterList(pc, signature, true)})", current.Name);
                    implemented.Add((name, signature));
                }
            }

            foreach (var (name, overloads) in current.MethodOverloads)
            {
                var signatures = current.AbstractOverloads.GetValueOrDefault(name) ?? [];
                implemented.AddRange(overloads.Where(overload => !signatures.Contains(overload)).Select(overload => (name, overload)));
            }
        }
    }
}
