using Nebra.Configuration;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Whether a method written without a return type takes it from its body: it returns a value,
    /// and what it overrides, if anything, does not promise a value of its own.
    /// </summary>
    private static bool InfersReturnType(PassContext pc, ClassDecl cd, ClassMethodNode method, Type inherited)
    {
        if (cd.IsDeclare || method.IsAbstract || method.ReturnType != null) return false;

        return !PromisesValue(pc, inherited) && ReturnsValue(method.Body, method.ReturnStmt);
    }

    private static bool PromisesValue(PassContext pc, Type? result) => result != null && result.ID != pc.Types.PrimNil.ID && result.ID != pc.Types.PrimAny.ID;

    /// <summary>
    /// The return type of the method of a base class or an implemented interface that
    /// <paramref name="method"/> stands in for, which it has as well when it is written without one.
    /// </summary>
    private static Type? InheritedReturnType(ClassType classType, ClassMethodNode method)
    {
        if (method.IsStatic) return null;

        var name = method.Name.Name;
        return Type.ClassChainOf(classType).Skip(1).Select(current => current.Methods.GetValueOrDefault(name))
            .Concat(Type.ImplementedInterfaces(classType).Select(contract => contract.Methods.GetValueOrDefault(name)))
            .FirstOrDefault(function => function != null)?.ReturnType;
    }

    private static Type? InheritedGetterType(ClassType classType, ClassAccessorNode getter) =>
        Type.ClassChainOf(classType).Skip(1).Select(current => current.Getters.GetValueOrDefault(getter.Name.Name)).FirstOrDefault(function => function != null)?.ReturnType;

    /// <summary>The return type of a signature written without one, whose body may return a value.</summary>
    private static Type UnannotatedReturnType(PassContext pc, List<Stmt>? body, ReturnStmt? returnStmt)
    {
        return ReturnsValue(body ?? [], returnStmt) ? pc.Types.PrimAny : pc.Types.PrimNil;
    }

    /// <summary>The type of a getter written without one, as far as it is known before its body is resolved, and what a setter returns.</summary>
    private static Type UnannotatedGetterType(PassContext pc, ClassDecl cd, ClassType classType, ClassAccessorNode accessor)
    {
        if (accessor.Kind != AccessorKind.Getter) return pc.Types.PrimNil;
        if (InheritedGetterType(classType, accessor) is { } inherited) return inherited;

        return cd.IsDeclare ? pc.Types.PrimAny : UnannotatedReturnType(pc, accessor.Body, accessor.ReturnStmt);
    }

    /// <summary>
    /// Resolves the body of a method without a return type and gives its signature the type the body returns, or the one
    /// a base class resolved in the meantime has found out for the method it overrides.
    /// </summary>
    private void ResolveMethodInferringReturn(PassContext pc, ClassDecl cd, ClassType classType, ClassMethodNode method)
    {
        var inherited = InheritedReturnType(classType, method);
        if (PromisesValue(pc, inherited))
        {
            ResolveMethodBody(pc, method.Parameters, method.Body, method.ReturnStmt, method.IsAsync, inherited!, method.Name.Span);
            AdoptReturnType(pc, cd, classType, method, inherited!);
            return;
        }

        var inferred = ResolveBodyForResult(pc, method.Parameters, method.Body, method.ReturnStmt, method.IsAsync, out _);
        var isSingle = method.IsOperator && method.Name.Name != "__op_call";
        AdoptReturnType(pc, cd, classType, method, isSingle ? GetType(pc, FirstValue(pc, inferred.ID)) : inferred);
    }

    /// <summary>The same for a getter without a type.</summary>
    private void ResolveGetterInferringType(PassContext pc, ClassType classType, ClassAccessorNode getter)
    {
        var inherited = InheritedGetterType(classType, getter);
        if (PromisesValue(pc, inherited))
            ResolveMethodBody(pc, getter.Parameters, getter.Body, getter.ReturnStmt, isAsync: false, inherited!, getter.Name.Span);
        else
            inherited = GetType(pc, FirstValue(pc, ResolveBodyForResult(pc, getter.Parameters, getter.Body, getter.ReturnStmt, isAsync: false, out _).ID));

        classType.Getters[getter.Name.Name] = WithReturnType(pc, classType.Getters[getter.Name.Name], inherited!);
    }

    /// <summary>Resolves the body of a function without a return type and gives the type of what it returns.</summary>
    private Type ResolveBodyForResult(PassContext pc, List<Parameter> parameters, List<Stmt> body, ReturnStmt? returnStmt, bool isAsync, out bool reachesEnd)
    {
        using var function = EnterFunction(isAsync);
        reachesEnd = ResolveFunctionBody(pc, parameters, body, returnStmt);
        return InferReturnType(pc, body, returnStmt, reachesEnd);
    }

    private void AdoptReturnType(PassContext pc, ClassDecl cd, ClassType classType, ClassMethodNode method, Type returnType)
    {
        var name = method.Name.Name;
        var primary = method.IsStatic ? classType.StaticMethods : classType.Methods;
        var overloads = (method.IsStatic ? classType.StaticMethodOverloads : classType.MethodOverloads)[name];
        var index = cd.Methods.Where(candidate => candidate.IsStatic == method.IsStatic && candidate.Name.Name == name).ToList().IndexOf(method);

        var updated = WithReturnType(pc, overloads[index], returnType);
        overloads[index] = updated;
        if (index == overloads.Count - 1)
        {
            primary[name] = updated;
        }

        if (method.IsStatic)
        {
            SetStaticMemberType(pc, cd, name, index, updated);
        }
    }

    /// <summary>Gives a default method of an interface the return type its body turned out to have, also in the classes that have taken it over.</summary>
    private void AdoptReturnType(PassContext pc, InterfaceDecl declaration, InterfaceMethodNode method, Type returnType)
    {
        if (LookupSymbolType(pc, declaration.Name.Sym) is var id && GetType(pc, id) is not InterfaceType contract) return;

        var name = method.Name.Name;
        var overloads = contract.MethodOverloads[name];
        var index = contract.MethodOverloadNodes[name].IndexOf(method);
        overloads[index] = WithReturnType(pc, overloads[index], returnType);
        contract.Methods[name] = overloads[^1];
        pc.Types.CompleteMembers(contract);

        foreach (var classType in _classesWithDefaults)
        {
            if (classType.InheritedDefaults.Find(taken => taken.Method == method) is not { } taken) continue;

            ReplaceDefault(pc, classType, taken, new ContractMethod(taken.Contract, name, taken.Contract.MethodOverloads[name][index], method, Side.All, IsOnly: false));
            pc.Types.CompleteMembers(classType);
        }
    }

    private FunctionType WithReturnType(PassContext pc, FunctionType function, Type returnType)
    {
        return (FunctionType)pc.Types.DeclareType(function.With(function.ParamTypes, function.ParamNames, returnType, function.VarargType, function.DefaultParams, function.Predicate));
    }

    /// <summary>
    /// The type of what a function without a return type returns. Under <c>strict_nil</c> it may be <c>nil</c> when
    /// <paramref name="reachesEnd"/> says that the function can end without a <c>return</c>, or when one of them has no value.
    /// </summary>
    private Type InferReturnType(PassContext pc, List<Stmt> body, ReturnStmt? tail, bool reachesEnd)
    {
        var collected = CollectReturnTypes(pc, body, tail);
        if (!pc.Config.Rules.StrictNil) return SharedReturnType(pc, collected);

        var values = collected.FindAll(type => type != pc.Types.PrimNil.ID);
        var shared = SharedReturnType(pc, values);
        var mayBeMissing = values.Count > 0 && (values.Count < collected.Count || (reachesEnd && !pc.File!.HasSyntaxErrors));
        return mayBeMissing && shared.ID != pc.Types.PrimAny.ID ? GetType(pc, NullableResults(pc, shared.ID)) : shared;
    }

    /// <summary>
    /// The type shared by everything a body returns: the widest of them, or <c>any</c> when they have
    /// nothing in common or one of them is unknown.
    /// </summary>
    private Type SharedReturnType(PassContext pc, List<TypID> collected)
    {
        if (collected.Count == 0) return pc.Types.PrimNil;
        if (collected.Contains(pc.Types.PrimAny.ID)) return pc.Types.PrimAny;

        var inferred = collected[0];
        foreach (var returned in collected.Skip(1))
        {
            if (WiderType(pc, inferred, returned) is not { } wider) return pc.Types.PrimAny;

            inferred = wider;
        }

        return GetType(pc, inferred);
    }
}
