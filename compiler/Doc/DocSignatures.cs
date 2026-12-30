using Nebra.IR;
using Nebra.LPS;

namespace Nebra.Doc;

/// <summary>
/// Writes declarations the way their source does, without their bodies, with the types the
/// compiler resolved or inferred.
/// </summary>
internal sealed class DocSignatures(PackageContext package)
{
    public string OfType(TypID id) => NebraProject.FormatType(package.Types, id);

    public string OfType(IR.Type type) => NebraProject.FormatType(package.Types, type);

    /// <summary>The type of a name with a symbol of its own, such as a function or a parameter.</summary>
    public string OfSymbol(NameRef name) => TypeOf(name) is { } type ? OfType(type) : "any";

    /// <summary>The type <paramref name="name"/> was declared with, such as the class it names.</summary>
    public IR.Type? TypeOf(NameRef name)
    {
        return package.Syms.GetByID(name.Sym, out var symbol) && package.Types.GetByID(symbol.Type, out var type) ? type : null;
    }

    public IR.Type? TypeOf(TypID id) => package.Types.GetByID(id, out var type) ? type : null;

    /// <summary>
    /// The type of a member. It has no symbol, so its annotation holds the type when there is one.
    /// </summary>
    public string OfMember(TypeRef? annotation, IR.Type? inferred)
    {
        if (annotation != null && annotation.ResolvedType != TypID.Invalid) return OfType(annotation.ResolvedType);
        return inferred == null ? "any" : OfType(inferred);
    }

    public string OfParameter(Parameter parameter)
    {
        return parameter.TypeAnnotation is { } annotation && annotation.ResolvedType != TypID.Invalid
            ? OfType(annotation.ResolvedType)
            : parameter.IsVararg ? "any" : OfSymbol(parameter.Name);
    }

    /// <summary>What a function returns: as annotated, or as <paramref name="signature"/> says when it is inferred.</summary>
    public string OfReturn(TypeRef? annotation, FunctionType? signature)
    {
        if (annotation is TypePredicateRef predicate) return $"{predicate.ParamName.Name} is {OfType(predicate.TargetType.ResolvedType)}";
        if (annotation != null && annotation.ResolvedType != TypID.Invalid) return OfType(annotation.ResolvedType);
        return signature == null ? "any" : OfType(signature.ReturnType);
    }

    public string Parameters(IEnumerable<Parameter> parameters) => string.Join(", ", parameters.Select(parameter =>
    {
        var name = !parameter.IsVararg ? parameter.Name.Name : parameter.Name.Name == "..." ? "..." : "..." + parameter.Name.Name;
        return $"{name}: {OfParameter(parameter)}{(parameter.DefaultValue != null ? " = ..." : "")}";
    }));

    /// <summary>The type parameters of a generic declaration with their bounds, or an empty text.</summary>
    public string TypeParameters(IReadOnlyCollection<TypeParamDef> parameters)
    {
        return parameters.Count == 0 ? "" : "<" + string.Join(", ", parameters.Select(TypeParameter)) + ">";
    }

    private string TypeParameter(TypeParamDef parameter)
    {
        var text = parameter.Name.Name;
        if (parameter.ExtendsBound != null) text += " extends " + OfType(parameter.ExtendsBound.ResolvedType);
        if (parameter.ImplementsBounds.Count > 0) text += " implements " + string.Join(", ", parameter.ImplementsBounds.Select(bound => OfType(bound.ResolvedType)));
        return text;
    }
}
