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
    /// Raised while call arguments are checked against a signature. A call fills in the callee's
    /// type parameters from its arguments, so there they stay open even inside the callee's own
    /// body, as a recursive call is.
    /// </summary>
    private int _openTypeParamDepth;

    /// <summary>
    /// Marks <paramref name="typeParams"/> as fixed until the returned scope is disposed, for the
    /// body of the declaration that declares them.
    /// </summary>
    private FixedTypeParamScope FixTypeParams(IEnumerable<TypeParamDef> typeParams)
    {
        var added = typeParams
            .Select(typeParam => typeParam.ResolvedType)
            .Where(id => id != TypID.Invalid && _fixedTypeParams.Add(id))
            .ToList();
        return new FixedTypeParamScope(_fixedTypeParams, added);
    }

    private bool IsFixed(TypeParameterType typeParam) => _openTypeParamDepth == 0 && _fixedTypeParams.Contains(typeParam.ID);

    /// <summary>
    /// Assignability to a fixed type parameter: only a value of that type parameter fits it, and
    /// <c>nil</c> while nil is not strict. Returns <c>null</c> for a union source, which is
    /// checked member by member.
    /// </summary>
    private bool? AssignableToFixedTypeParam(PassContext pc, TypID src)
    {
        if (!pc.Config.Rules.StrictNil && src == pc.Types.PrimNil.ID) return true;
        if (pc.Pkg!.Types.GetByID(src, out var source) && source is UnionType) return null;
        return false;
    }

    /// <summary>
    /// Assignability of a fixed type parameter to another type: it fits what one of its bounds
    /// fits. Returns <c>null</c> for a union destination, which is checked member by member.
    /// </summary>
    private bool? AssignableFromFixedTypeParam(PassContext pc, TypeParameterType typeParam, TypID dst)
    {
        if (pc.Pkg!.Types.GetByID(dst, out var destination) && destination is UnionType) return null;
        if (typeParam.ExtendsBound is { } extendsBound && IsTypeAssignable(pc, dst, extendsBound)) return true;
        return typeParam.ImplementsBounds.Any(bound => IsTypeAssignable(pc, dst, bound));
    }

    /// <summary>The types every type <paramref name="typeParam"/> stands for fits: what it extends, then what it implements.</summary>
    private static List<TypID> BoundsOf(TypeParameterType typeParam) =>
        typeParam.ExtendsBound is { } extended ? [extended, .. typeParam.ImplementsBounds] : typeParam.ImplementsBounds;

    /// <summary>
    /// The first bound of <paramref name="typeParam"/> the type <paramref name="argument"/> does not
    /// fit, or <c>null</c> if it may stand for it. A bound naming other type parameters is not
    /// known without what these stand for.
    /// </summary>
    internal TypID? ViolatedBound(PassContext pc, TypeParameterType typeParam, TypID argument)
    {
        foreach (var bound in BoundsOf(typeParam))
        {
            if (!ContainsTypeParameter(GetType(pc, bound)) && !IsTypeAssignable(pc, bound, argument)) return bound;
        }

        return null;
    }

    /// <summary>Whether a value of type <paramref name="source"/> fits <paramref name="destination"/>, for the passes after this one.</summary>
    internal bool Fits(PassContext pc, TypID destination, TypID source) => IsTypeAssignable(pc, destination, source);

    /// <summary>
    /// Reports an argument that cannot be passed since a type parameter would stand for a type that
    /// violates its bound. A bound listing the names or literals it takes is reported as the type
    /// expected instead.
    /// </summary>
    private bool ReportsBoundViolation(PassContext pc, Type parameter, TypID argument, TextSpan span)
    {
        if (!ContainsTypeParameter(parameter)) return false;

        var bindings = new Dictionary<TypID, Type>();
        Bind(pc, parameter, GetType(pc, argument), bindings);
        foreach (var typeParam in TypeParametersIn(parameter))
        {
            if (!bindings.TryGetValue(typeParam.ID, out var bound)) continue;
            if (ViolatedBound(pc, typeParam, bound.ID) is not { } violated || WantsLiteral(pc, violated)) continue;

            pc.Diag.Report(span, DiagnosticCode.ErrTypeParamBoundViolation, TypeName(pc, WithoutLiterals(pc, bound.ID)), TypeName(pc, violated), typeParam.Name);
            return true;
        }

        return false;
    }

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
    /// arguments of what it creates. Its value is the set of the types they are checked for.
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

        if (pc.Cache.GetValueOrDefault(GenericTypeChecksKey) is not HashSet<string> tested) pc.Cache[GenericTypeChecksKey] = tested = [];
        tested.UnionWith(arguments.SelectMany(Codegen.RuntimeTypeNames.Accepted));
    }

    private sealed class FixedTypeParamScope(HashSet<TypID> fixedTypeParams, List<TypID> added) : IDisposable
    {
        public void Dispose()
        {
            foreach (var id in added) fixedTypeParams.Remove(id);
        }
    }
}
