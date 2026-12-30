using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The parameters of a function as its type holds them: the named ones, those among them that may
    /// be left out, and what <c>...</c> takes, which is <c>null</c> for anything.
    /// </summary>
    private sealed record ParameterTypes(List<Tuple<string, Type>> Named, List<int> Defaults, bool IsVararg, Type? VarargType)
    {
        /// <summary>
        /// The type of a function with these parameters that declares <paramref name="typeParams"/>, passed
        /// <paramref name="self"/> first if it is a method.
        /// </summary>
        public FunctionType Returning(PassContext pc, Type returnType, IEnumerable<TypeParamDef> typeParams, bool isAsync = false, TypePredicate? predicate = null, Type? self = null)
        {
            var named = self == null ? Named : [new Tuple<string, Type>("self", self), .. Named];
            var defaults = Defaults.Count == 0 ? null : self == null ? Defaults : Defaults.Select(index => index + 1).ToList();
            var declared = typeParams.Select(typeParam => pc.Types.GetByID(typeParam.ResolvedType, out var resolved) ? resolved : null).OfType<TypeParameterType>().ToList();
            pc.Types.GetByID(pc.Types.FuncOf(named, returnType, IsVararg, VarargType, defaults, isAsync, predicate, declared), out var type);
            return (FunctionType)type!;
        }
    }

    /// <summary>
    /// Gives the names of <paramref name="parameters"/> their types: the annotated ones, or those of
    /// the signature <paramref name="expected"/> the function is written for. The name of a
    /// <c>...rest</c> holds a list of the arguments. One with a default value may be left out, and as
    /// in Lua one without a type too, unless every type has to be spelled out.
    /// </summary>
    private ParameterTypes TypeParameters(PassContext pc, List<Parameter> parameters, FunctionType? expected = null)
    {
        var named = new List<Tuple<string, Type>>();
        var defaults = new List<int>();
        var isVararg = false;
        Type? varargType = null;
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            var given = ParamTypeFrom(expected, parameter, i);
            var type = given ?? ResolveParamType(pc, parameter);
            if (parameter.Name.Sym != SymID.Invalid)
                pc.Pkg!.Syms.SetType(parameter.Name.Sym, parameter.IsVararg ? pc.Types.ArrayOf(type) : type.ID);
            if (parameter.IsVararg)
            {
                isVararg = true;
                varargType = type.Kind == TypeKind.PrimitiveAny ? null : type;
                if (varargType != null) _varargTypes[parameter] = varargType;
                continue;
            }

            named.Add(new Tuple<string, Type>(parameter.Name.Name, type));
            if (parameter.DefaultValue != null || given == null && parameter.TypeAnnotation == null && pc.Config.Rules.AllowAny) defaults.Add(i);
        }

        return new ParameterTypes(named, defaults, isVararg, varargType);
    }

    /// <summary>
    /// The default values that are checked. A method takes those of the interface method it
    /// implements, so one may belong to several functions.
    /// </summary>
    private readonly HashSet<Expr> _checkedDefaults = new(ReferenceEqualityComparer.Instance);

    /// <summary>Types the default values of <paramref name="parameters"/> and checks that they fit.</summary>
    private void CheckDefaultValues(PassContext pc, List<Parameter> parameters)
    {
        foreach (var parameter in parameters)
        {
            if (parameter.DefaultValue is not { } value || !_checkedDefaults.Add(value)) continue;

            var expected = LookupSymbolType(pc, parameter.Name.Sym);
            CheckValue(pc, value, value.Span, expected, FirstValue(pc, SynthesizeFor(pc, value, expected)));
        }
    }
}
