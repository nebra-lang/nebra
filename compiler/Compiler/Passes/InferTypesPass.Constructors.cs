using Nebra.Compiler.Annotations;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Records the signature of every constructor <paramref name="cd"/> declares on
    /// <paramref name="classType"/>: the first as its <see cref="ClassType.ConstructorType"/>, all
    /// of them as its overloads.
    /// </summary>
    private void RegisterConstructors(PassContext pc, ClassDecl cd, ClassType classType)
    {
        classType.ConstructorOverloads.Clear();
        classType.ConstructorSides.Clear();
        classType.LocalConstructors.Clear();
        foreach (var constructor in cd.Constructors)
        {
            var signature = ConstructorTypeOf(pc, constructor, classType);
            classType.ConstructorOverloads.Add(signature);
            classType.ConstructorSides.Add(BuiltinAnnotations.ExtractSide(constructor.Annotations));
            if (constructor.IsLocal) classType.LocalConstructors.Add(signature);
        }

        classType.ConstructorType = classType.ConstructorOverloads.Count > 0 ? classType.ConstructorOverloads[0] : null;
    }

    /// <summary>Reports a constructor taking the same parameter types as one declared before it.</summary>
    private void ReportDuplicateConstructors(PassContext pc, ClassDecl cd, ClassType classType)
    {
        var suffixes = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < classType.ConstructorOverloads.Count; i++)
        {
            if (!suffixes.Add(OverloadSignature.Suffix(classType.ConstructorOverloads[i], false)))
                pc.Diag.Report(cd.Constructors[i].Span, DiagnosticCode.ErrDuplicateConstructor, cd.Name.Name);
        }
    }

    /// <summary>
    /// The constructors a <c>new</c> on <paramref name="classType"/> may run, with the class that
    /// declares them: its own, or else those of the nearest base class declaring any.
    /// </summary>
    private static (ClassType Owner, List<FunctionType> Overloads)? ResolveConstructorOverloads(ClassType classType)
    {
        for (var current = classType; current != null; current = current.BaseClass)
        {
            if (current.ConstructorOverloads.Count > 0) return (current, current.ConstructorOverloads);
            if (current.ConstructorType != null) return (current, [current.ConstructorType]);
        }

        return null;
    }

    /// <summary>
    /// The constructor of <paramref name="overloads"/> the arguments pick, and the name of its Lua
    /// function when the call can be bound to it at compile time, such as <c>new__string</c>.
    /// Reports arguments no constructor takes and returns <c>null</c> for them. One of a side this
    /// file does not run on is only picked when no other fits, and reported.
    /// </summary>
    private FunctionType? PickConstructor(PassContext pc, string className, ClassType owner, List<FunctionType> overloads,
        CallArguments arguments, out string? overloadName)
    {
        overloadName = null;
        if (overloads.Count == 1)
        {
            CheckConstructorSide(pc, owner, 0, arguments.Span);
            return overloads[0];
        }

        if ((PickOverload(pc, overloads, owner.ConstructorSides, arguments) ?? PickOverload(pc, overloads, [], arguments)) is not { } picked)
        {
            pc.Diag.Report(arguments.Span, DiagnosticCode.ErrNoMatchingConstructor, className, ArgumentTypes(pc, arguments), Signatures(pc, overloads, false));
            return null;
        }

        CheckConstructorSide(pc, owner, picked.Index, arguments.Span);
        var definition = owner.Definition;
        var index = picked.Index;
        if (picked.IsCertain && definition.IsCompiledFromSource && index < definition.ConstructorOverloads.Count
            && OverloadSignature.AreDistinct(definition.ConstructorOverloads, false))
            overloadName = OverloadSignature.VariantName("new", definition.ConstructorOverloads[index], false);

        return picked.Function;
    }

    private static Side SideOfConstructor(ClassType owner, int index) => index < owner.ConstructorSides.Count ? owner.ConstructorSides[index] : Side.All;

    /// <summary>Reports the constructor of <paramref name="owner"/> at <paramref name="index"/> when this file does not run where it exists.</summary>
    private void CheckConstructorSide(PassContext pc, ClassType owner, int index, TextSpan span)
    {
        var side = SideOfConstructor(owner, index);
        if (!IsReachable(pc, side))
            pc.Diag.Report(span, DiagnosticCode.ErrSymbolWrongSide, $"{owner.Name}.constructor", side.Format(), ResolveFileSideMask(pc).Format());
    }

    /// <summary>
    /// The constructor <paramref name="access"/> reads as a function of its class. <c>new</c> takes the
    /// name of a class, so this is how objects of a class are created whose module is imported as a
    /// whole: <c>shapes.Circle.new(1)</c>. Anywhere else it is reported, <c>new Circle(1)</c> does it.
    /// </summary>
    private TypID ConstructorValue(PassContext pc, ClassType classType, DotAccessExpr access)
    {
        if (ClassReference.MemberOfModule(pc.Pkg!, access.Object as DotAccessExpr) == null || classType.CtorTemplate != null)
        {
            pc.Diag.ReportWithHelp(access.FieldName.Span, DiagnosticCode.ErrNoSuchField, $"create an object with 'new {classType.Name}(...)'", null, classType.Name, "new");
            return pc.Types.PrimAny.ID;
        }

        if (classType.IsAbstract) pc.Diag.Report(access.Span, DiagnosticCode.ErrInstantiateAbstract, classType.Name);

        var typeParameters = classType.TypeParams.ToDictionary(own => own.ID, own => (Type)pc.Types.TypeParamOf(own.Name, own.OwnerKey + ".new", own.Index, own.ExtendsBound, own.ImplementsBounds));
        var created = pc.Types.Instantiate(classType, typeParameters.Values.ToList());
        var constructors = ResolveConstructorOverloads(classType);
        if (constructors == null) return pc.Types.DeclareType(new FunctionType([], [], created, false, null, null)).ID;

        var (owner, overloads) = constructors.Value;
        var callable = Enumerable.Range(0, overloads.Count).Where(index => !owner.LocalConstructors.Contains(overloads[index])).ToList();
        if (callable.Count == 0) pc.Diag.Report(access.Span, DiagnosticCode.ErrLocalConstructor, classType.Name);

        var reachable = callable.Where(index => IsReachable(pc, SideOfConstructor(owner, index))).ToList();
        if (reachable.Count > 0) callable = reachable;
        else if (callable.Count > 0) CheckConstructorSide(pc, owner, callable[0], access.FieldName.Span);

        var values = callable.Select(index => overloads[index])
            .Select(constructor => (FunctionType)pc.Types.Substitute(constructor, typeParameters))
            .Select(constructor => (FunctionType)pc.Types.DeclareType(new FunctionType(constructor.ParamTypes, constructor.ParamNames, created, constructor.IsVararg, constructor.VarargType, constructor.DefaultParams)))
            .ToList();
        return ValueOfOverloads(pc, values) ?? values.FirstOrDefault()?.ID ?? pc.Types.PrimAny.ID;
    }

    /// <summary>Whether the base class of a class with its own constructor can be created without arguments.</summary>
    private static bool HasArgumentlessConstructor(ClassType classType)
    {
        var inherited = ResolveConstructorOverloads(classType);
        return inherited == null || inherited.Value.Overloads.Any(constructor => constructor.MinParamCount == 0);
    }
}
