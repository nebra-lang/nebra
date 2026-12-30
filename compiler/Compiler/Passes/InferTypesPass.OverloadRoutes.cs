using Nebra.Compiler.Codegen;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>Which overload a call runs that uses the plain name of a method, see <see cref="MethodRoutes"/>.</summary>
public sealed partial class InferTypesPass
{
    /// <summary>
    /// Settles which overloads run for calls of the methods of <paramref name="classType"/> that do not say which they
    /// mean: those through its interfaces, and those whose arguments have no type. The function for the latter is named around
    /// the members in <paramref name="taken"/>. The declaration of a class compiled elsewhere gives all of them in <paramref name="written"/>.
    /// </summary>
    private void RouteOverloads(PassContext pc, ClassType classType, IReadOnlyList<string> taken, Dictionary<string, string>? written)
    {
        classType.PromisedOverloads.Clear();
        classType.OverloadPickers.Clear();
        if (!classType.IsCompiledFromSource) return;

        foreach (var method in ContractsOf(classType).SelectMany(MethodsOf))
        {
            var visible = OverloadSignature.VisibleOverloads(classType, method.Name, !method.HasSelf);
            if (visible.Count > 1 && ImplementationOf(pc, classType, method, visible) is { } implementation && !LeavesOut(pc, implementation.Function, method, IsAny))
                classType.PromisedOverloads.Add(new PromisedOverload(method.Name, !method.HasSelf, method.Contract, method.Signature, implementation.Owner, implementation.Index));
        }

        foreach (var (name, isStatic) in MethodRoutes.RoutedIn(classType))
        {
            if (written != null)
            {
                classType.OverloadPickers[(name, isStatic)] = written.GetValueOrDefault(name);
                continue;
            }

            var plain = MethodRoutes.OfPlainName(classType, name, isStatic, pc.Types);
            classType.OverloadPickers[(name, isStatic)] = MethodRoutes.Differ(plain, MethodRoutes.Best(classType, classType, name, isStatic, pc.Types), pc.Types) ? PickerName(name, isStatic) : null;
        }

        string PickerName(string name, bool isStatic)
        {
            var addsNone = classType.BaseClass is { } baseClass
                && OverloadSignature.VisibleOverloads(baseClass, name, isStatic).Count == OverloadSignature.VisibleOverloads(classType, name, isStatic).Count;
            return (addsNone ? OverloadNames.PickerOf(classType.BaseClass!, name, isStatic) : null)
                ?? OverloadNames.Free(classType, MethodRoutes.PickerName(classType, name), taken);
        }
    }

    /// <summary>
    /// The name of the Lua function that a call of <paramref name="picked"/>, an overload of <paramref name="name"/>, reaches on an object
    /// of <paramref name="receiver"/>: the one holding it, or the one that picks among all when that is only known at runtime.
    /// </summary>
    private static string? FunctionNameOf(ClassType receiver, string name, PickedOverload picked, bool isStatic) =>
        picked.IsCertain ? OverloadNameOf(receiver, name, picked.Index, isStatic) : OverloadNames.PickerOf(receiver, name, isStatic);

    /// <summary>The function that a method <paramref name="name"/> with several overloads is read as from an object of <paramref name="classType"/>, or from the class itself.</summary>
    private static string? PickerReadAs(ClassType classType, string name, bool throughClass) =>
        (throughClass ? OverloadNames.PickerOf(classType, name, isStatic: true) : null) ?? OverloadNames.PickerOf(classType, name, isStatic: false);

    /// <summary>
    /// What a call that uses the plain name <paramref name="name"/> on an object of <paramref name="receiver"/> gives, where
    /// <paramref name="picked"/> fits its arguments by their types: also what an overload returns that
    /// the values may be for as well and that is tried before.
    /// </summary>
    private PickedOverload ThroughPlainName(PassContext pc, ClassType receiver, string name, PickedOverload picked, CallArguments arguments, bool isStatic) =>
        GivingAnyOf(pc, picked, TriedBefore(pc, receiver, name, picked, arguments, isStatic));

    /// <summary>
    /// The function to call for the operator <paramref name="metamethod"/> of <paramref name="receiver"/> where the one Lua
    /// calls by itself might run another overload than <paramref name="picked"/>, and <c>null</c> where that one does.
    /// </summary>
    private string? OperatorNameOf(PassContext pc, ClassType receiver, string metamethod, PickedOverload picked, CallArguments arguments) =>
        !picked.IsCertain || TriedBefore(pc, receiver, metamethod, picked, arguments, isStatic: false).Count > 0 || MayMissOperand(pc, receiver, metamethod, picked, arguments)
            ? FunctionNameOf(receiver, metamethod, picked, isStatic: false)
            : null;

    /// <summary>
    /// Whether an operand of <paramref name="metamethod"/> may be missing whatever its type says, and would then go to an
    /// inherited operator instead of <paramref name="picked"/>. Lua compares nothing missing by <c>__eq</c>.
    /// </summary>
    private bool MayMissOperand(PassContext pc, ClassType receiver, string metamethod, PickedOverload picked, CallArguments arguments)
    {
        if (metamethod == "__eq" || arguments.Types.Count == arguments.Receivers) return false;
        if (arguments.Written.Count > 0 && arguments.Written.All(operand => Presence.IsNeverNil(pc.Types, operand, strictNil: false))) return false;

        return OverloadAt(receiver, metamethod, picked.Index, isStatic: false) is { } overload
            && MethodRoutes.OfPlainName(receiver, metamethod, isStatic: false, pc.Types).TakeWhile(route => !route.Runs(overload)).Any(route => route.TakesMissing);
    }

    /// <summary>The overloads the function under the plain name <paramref name="name"/> may run for <paramref name="arguments"/> before it comes to <paramref name="picked"/>.</summary>
    private List<FunctionType> TriedBefore(PassContext pc, ClassType receiver, string name, PickedOverload picked, CallArguments arguments, bool isStatic)
    {
        if (!picked.IsCertain || OverloadAt(receiver, name, picked.Index, isStatic) is not { } overload) return [];

        return MethodRoutes.OfPlainName(receiver, name, isStatic, pc.Types).TakeWhile(route => !route.Runs(overload))
            .Where(route => MayRunBefore(pc, route.HasSelf || isStatic ? route.Signature : WithReceiver(pc, receiver, route.Signature), picked, arguments))
            .Select(route => route.Overload.Function).ToList();
    }

    /// <summary>Whether <see cref="MayRun"/> holds for an overload tried before <paramref name="picked"/>, which none dropping more of the arguments is.</summary>
    private bool MayRunBefore(PassContext pc, FunctionType overload, PickedOverload picked, CallArguments arguments)
    {
        var taken = Math.Min(arguments.Types.Count, picked.Declared.IsVararg ? int.MaxValue : picked.Declared.ParamTypes.Count);
        return (arguments.Rest != null || overload.IsVararg || overload.ParamTypes.Count >= taken) && MayRun(pc, overload, arguments);
    }

    /// <summary>
    /// What a call of a method with several <paramref name="overloads"/> gives on a <paramref name="receiver"/> that is no class, see
    /// <see cref="ThroughDispatcher"/>. A declared interface stands for functions that pick by rules of their own.
    /// </summary>
    private PickedOverload ThroughValue(PassContext pc, Type receiver, PickedOverload picked, IReadOnlyList<FunctionType> overloads, CallArguments arguments) =>
        receiver is InterfaceType { Definition.Origin: null } ? picked : ThroughDispatcher(pc, picked, overloads, arguments);

    /// <summary>
    /// What a call gives that goes to a function trying all <paramref name="overloads"/> in the order of
    /// <see cref="OverloadOrder"/>, where <paramref name="picked"/> fits its arguments by their types.
    /// </summary>
    private PickedOverload ThroughDispatcher(PassContext pc, PickedOverload picked, IReadOnlyList<FunctionType> overloads, CallArguments arguments)
    {
        if (!picked.IsCertain) return picked;

        var before = OverloadOrder.Sort(Enumerable.Range(0, overloads.Count).ToList(), index => overloads[index], _ => arguments.Receivers > 0).TakeWhile(index => index != picked.Index);
        return GivingAnyOf(pc, picked, before.Select(index => overloads[index]).Where(overload => MayRunBefore(pc, overload, picked, arguments)).ToList());
    }

    /// <summary><paramref name="picked"/> with a result that also holds for <paramref name="others"/>, which may run in its place.</summary>
    private PickedOverload GivingAnyOf(PassContext pc, PickedOverload picked, List<FunctionType> others)
    {
        var function = picked.Function;
        if (others.TrueForAll(other => other.ReturnType.ID == function.ReturnType.ID)) return picked;

        var result = function.With(function.ParamTypes, function.ParamNames, ResultOfAny(pc, [function, .. others]), function.VarargType, function.DefaultParams, null);
        result.CallbackParamIndex = function.CallbackParamIndex;
        return picked with { Function = (FunctionType)pc.Types.DeclareType(result) };
    }

    /// <summary>
    /// The one of the <paramref name="overloads"/> of <paramref name="classType"/> that runs for calls of <paramref name="method"/> through
    /// its interface: the method every caller of the plain name means, if it takes them, and otherwise the best that does. One that
    /// takes <c>any</c> or a missing value where the interface has them goes before those that do not.
    /// </summary>
    private VisibleOverload? ImplementationOf(PassContext pc, ClassType classType, ContractMethod method, List<VisibleOverload> overloads)
    {
        var taking = overloads.FindAll(overload => AcceptsCallsOf(pc, overload.Function, method));
        if (taking.Count == 0) return null;

        foreach (var isLeftOut in new Func<Type, bool>[] { IsAny, type => RuntimeValues.MayBe(type, "nil") })
        {
            var complete = taking.FindAll(overload => !LeavesOut(pc, overload.Function, method, isLeftOut));
            if (complete.Count > 0) taking = complete;
        }

        if (taking.Count > 1 && MethodRoutes.OnlyKnown(classType, method.Name, !method.HasSelf) is { } known && taking.Contains(known)) return known;

        return OverloadOrder.Sort(taking, overload => overload.Function, _ => method.HasSelf)[0];
    }

    private static bool IsAny(Type type) => type.Kind == TypeKind.PrimitiveAny;

    /// <summary>Whether <paramref name="method"/> has a parameter whose type <paramref name="holds"/>, unlike the one <paramref name="implementation"/> has in its place.</summary>
    private static bool LeavesOut(PassContext pc, FunctionType implementation, ContractMethod method, Func<Type, bool> holds)
    {
        var offset = method.HasSelf ? 1 : 0;
        return method.Signature.ParamTypes.Index().Any(parameter => holds(parameter.Item) && ParameterAt(pc, implementation, parameter.Index + offset) is { } own && !holds(own)
            && (parameter.Item.Kind == TypeKind.PrimitiveAny || !implementation.DefaultParams.Contains(parameter.Index + offset)));
    }

    /// <summary>
    /// Reports an overload of <paramref name="classType"/> that is tried before <paramref name="implementation"/>, as code knowing the object
    /// by another type means it, where some calls of <paramref name="method"/> through its interface fit it and get a result they do not expect.
    /// </summary>
    private void CheckOverloadsTriedBefore(PassContext pc, ClassDecl cd, ClassType classType, ContractMethod method, VisibleOverload implementation)
    {
        var promised = method.Signature.ReturnType;
        if (cd.IsDeclare || promised.ID == pc.Types.PrimNil.ID || ContainsTypeParameter(promised)) return;
        if (!classType.PromisedOverloads.Exists(known => known.Name == method.Name && known.Signature == method.Signature)) return;

        var before = MethodRoutes.OfPlainName(classType, method.Name, !method.HasSelf, pc.Types).TakeWhile(route => !route.Runs(implementation))
            .FirstOrDefault(route => TakesSomeCallsOf(route) && !ContainsTypeParameter(route.Overload.Function.ReturnType) && !IsTypeAssignable(pc, promised.ID, route.Overload.Function.ReturnType.ID));
        if (before == null) return;

        var tried = $"{method.Name}({ParameterList(pc, before.Overload.Function, method.HasSelf)})";
        pc.Diag.ReportWithHelp(MethodSpan(cd, method), DiagnosticCode.ErrInterfaceMethodReturnType,
            $"calls through '{method.Contract.Name}' that fit '{tried}' of '{before.Overload.Owner.Name}' run that one, as others know the object by it; give one of the methods another name", null,
            method.Name, cd.Name.Name, TypeName(pc, before.Overload.Function.ReturnType.ID), method.Contract.Name, TypeName(pc, promised.ID));

        bool TakesSomeCallsOf(MethodRoute route)
        {
            var (offset, declared, taken) = (route.HasSelf ? 1 : 0, method.Signature.ParamTypes, route.Signature);
            if (taken.IsAsync != method.Signature.IsAsync) return false;

            var least = Math.Max(method.Signature.MinParamCount, taken.MinParamCount - offset);
            var most = taken.IsVararg ? declared.Count : Math.Min(declared.Count, taken.ParamTypes.Count - offset);
            return least <= most && declared.Take(least).Index().All(parameter => ParameterAt(pc, taken, parameter.Index + offset) is { } own && RuntimeValues.Overlap(own, parameter.Item));
        }
    }
}
