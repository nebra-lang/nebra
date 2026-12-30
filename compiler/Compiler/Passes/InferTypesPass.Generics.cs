using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The type parameters of the generic declarations whose body is being checked. Inside such a
    /// body a type parameter stands for one type the caller chooses, so only a value of that type
    /// parameter fits it, and it fits only what its bounds fit.
    /// </summary>
    private readonly HashSet<TypID> _fixedTypeParams = [];

    /// <summary>
    /// Marks <paramref name="typeParams"/> as fixed until the returned scope is disposed, for the
    /// body of the declaration that declares them.
    /// </summary>
    internal IDisposable FixTypeParams(IEnumerable<TypeParamDef> typeParams)
    {
        var added = typeParams
            .Select(typeParam => typeParam.ResolvedType)
            .Where(id => id != TypID.Invalid && _fixedTypeParams.Add(id))
            .ToList();
        return new FixedTypeParamScope(_fixedTypeParams, added);
    }

    private bool IsFixed(TypeParameterType typeParam) => _fixedTypeParams.Contains(typeParam.ID);

    /// <summary>
    /// <paramref name="function"/> as a call sees it. Its type parameters are filled in by each call,
    /// also in its own body, where they stand for one type: a function may call itself with another.
    /// </summary>
    private FunctionType Opened(PassContext pc, FunctionType function) =>
        function.TypeParams.Any(IsFixed) ? (FunctionType)pc.Types.Substitute(function, pc.Types.CopiesOf(function.TypeParams, ".call")) : function;

    /// <summary>
    /// What replaces the type parameters of the generic class <paramref name="classType"/>, and the
    /// class itself, in a constructor or static member reached through its name: a call fills them in
    /// as it does those of a function. <c>null</c> for a class without any.
    /// </summary>
    private static Dictionary<TypID, Type>? OpenedClass(PassContext pc, ClassType classType)
    {
        if (classType.TypeParams.Count == 0) return null;

        var copies = pc.Types.CopiesOf(classType.TypeParams, ".new");
        copies[classType.ID] = pc.Types.Instantiate(classType, classType.TypeParams.Select(typeParam => copies[typeParam.ID]).ToList());
        return copies;
    }

    /// <summary>
    /// A static function or constructor of <paramref name="classType"/> as it is reached through the name
    /// of the class, whose type parameters it declares then like a function its own.
    /// </summary>
    private static FunctionType ThroughClass(PassContext pc, ClassType classType, FunctionType function)
    {
        if (OpenedClass(pc, classType) is not { } opened) return function;

        var reached = (FunctionType)pc.Types.Substitute(function, opened);
        return (FunctionType)pc.Types.DeclareType(reached.Declaring(reached.TypeParams.Concat(classType.TypeParams.Select(typeParam => (TypeParameterType)opened[typeParam.ID]))));
    }

    /// <summary>
    /// The generic <paramref name="function"/> as it is called where <paramref name="expected"/> is
    /// wanted: <c>identity</c> given for a <c>(string) -> R</c> takes and returns a <c>string</c>.
    /// </summary>
    private FunctionType CalledAs(PassContext pc, FunctionType function, FunctionType expected)
    {
        if (function.TypeParams.Count == 0) return function;

        function = Opened(pc, function);
        var bindings = new Dictionary<TypID, Type>();
        foreach (var (own, given) in function.ParamTypes.Zip(expected.ParamTypes)) Bind(pc, own, given, bindings);
        if (bindings.Count == 0) return function;

        return (FunctionType)pc.Types.DeclareType(new FunctionType(function.ParamTypes.Select(type => pc.Types.Substitute(type, bindings)), function.ParamNames,
            pc.Types.Substitute(function.ReturnType, bindings), function.IsVararg,
            function.VarargType == null ? null : pc.Types.Substitute(function.VarargType, bindings), function.DefaultParams, function.IsAsync));
    }

    /// <summary>
    /// Assignability to a fixed type parameter: only a value of that type parameter fits it, or of
    /// another one bounded by it, and <c>nil</c> while nil is not strict, or what a test told such a value
    /// to be. Returns <c>null</c> for a union source, which is checked member by member.
    /// </summary>
    private bool? AssignableToFixedTypeParam(PassContext pc, TypID dst, TypID src)
    {
        if (!pc.Config.Rules.StrictNil && src == pc.Types.PrimNil.ID) return true;
        return GetType(pc, src) switch
        {
            UnionType => null,
            TypeParameterType source => BoundsOf(source).Any(bound => IsTypeAssignable(pc, dst, bound)),
            _ => IsToldToBe(pc, dst, src),
        };
    }

    /// <summary>
    /// Assignability of a fixed type parameter to another type: it fits what one of its bounds
    /// fits. Returns <c>null</c> for a union destination none of them fits, which may still have the
    /// type parameter itself as a member.
    /// </summary>
    private bool? AssignableFromFixedTypeParam(PassContext pc, TypeParameterType typeParam, TypID dst)
    {
        if (BoundsOf(typeParam).Any(bound => IsTypeAssignable(pc, dst, bound))) return true;
        return GetType(pc, dst) is UnionType ? null : false;
    }

    /// <summary>Whether a value of type <paramref name="source"/> fits <paramref name="destination"/>, for the passes after this one.</summary>
    internal bool Fits(PassContext pc, TypID destination, TypID source) => IsTypeAssignable(pc, destination, source);

    /// <summary>Whether <paramref name="key"/> names a field of <paramref name="target"/>, as <c>keyof T</c> does and a type parameter bounded by it.</summary>
    private bool NamesFieldOf(PassContext pc, Type target, TypID key)
    {
        var type = GetType(pc, key);
        if (type is TypeParameterType { ExtendsBound: { } bound }) type = GetType(pc, bound);
        return type is KeyOfType keyOf && keyOf.Target.ID == target.ID;
    }

    /// <summary>
    /// The cache key under which the build records that it checks a value against an
    /// instantiation such as <c>Box&lt;number&gt;</c> at runtime, so <c>new</c> records the type
    /// arguments of what it creates. Its value are the types they are checked for, by their ID.
    /// </summary>
    public const string GenericTypeChecksKey = "generic_type_checks";

    /// <summary>
    /// Notes an <c>is</c> or <c>instanceof</c> check against an instantiation. Arguments that are
    /// type parameters are not known at runtime, so such a check only tests the class and says so.
    /// Inside of <c>Box&lt;T&gt;</c>, a <c>Box&lt;T&gt;</c> is the class itself.
    /// </summary>
    private void NoteGenericTypeCheck(PassContext pc, TypeRef? target, TextSpan span)
    {
        if (target is not GenericTypeRef || !pc.Types.GetByID(target.ResolvedType, out var type)) return;

        List<Nebra.IR.Type>? arguments = type switch
        {
            ClassType { GenericDefinition: not null } classType => classType.TypeArguments,
            InterfaceType { GenericDefinition: not null } interfaceType => interfaceType.TypeArguments,
            ClassType { TypeParams.Count: > 0 } enclosing => [.. enclosing.TypeParams],
            InterfaceType { TypeParams.Count: > 0 } enclosing => [.. enclosing.TypeParams],
            _ => null,
        };
        if (arguments == null) return;

        if (arguments.Any(ContainsTypeParameter) || !Codegen.RuntimeTypeNames.AreKnown(arguments))
        {
            pc.Diag.Report(span, DiagnosticCode.WarnGenericInstanceOfErased, TypeName(pc, type.ID));
            return;
        }

        if (pc.Cache.GetValueOrDefault(GenericTypeChecksKey) is not Dictionary<TypID, Nebra.IR.Type> tested) pc.Cache[GenericTypeChecksKey] = tested = [];
        foreach (var accepted in arguments.SelectMany(argument => argument is UnionType union ? union.Types : [argument])) tested[accepted.ID] = accepted;
    }

    private sealed class FixedTypeParamScope(HashSet<TypID> fixedTypeParams, List<TypID> added) : IDisposable
    {
        public void Dispose()
        {
            foreach (var id in added) fixedTypeParams.Remove(id);
        }
    }
}
