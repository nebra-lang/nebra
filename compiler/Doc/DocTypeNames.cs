using Nebra.IR;

namespace Nebra.Doc;

/// <summary>
/// Collects the names a file uses for types: those it declares and imports, its type parameters,
/// and those its declarations are annotated with.
/// </summary>
internal sealed class DocTypeNames
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    public static IReadOnlySet<string> In(IRScript script)
    {
        var collector = new DocTypeNames();
        foreach (var statement in script.Body) collector.AddStatement(statement);
        return collector._names;
    }

    private void AddStatement(Stmt statement)
    {
        switch (statement)
        {
            case ExportStmt export:
                AddStatement(export.Declaration);
                break;
            case ImportStmt import:
                foreach (var specifier in import.Specifiers) _names.Add((specifier.Alias ?? specifier.Name).Name);
                break;
            case DeclareModuleDecl module:
                foreach (var member in module.Members) AddStatement(member);
                break;
            case FunctionDecl function:
                AddFunction(function.TypeParams, function.Parameters, function.ReturnType);
                break;
            case LocalFunctionDecl function:
                AddFunction(function.TypeParams, function.Parameters, function.ReturnType);
                break;
            case DeclareFunctionDecl function:
                AddFunction(function.TypeParams, function.Parameters, function.ReturnType);
                break;
            case LocalDecl local:
                foreach (var variable in local.Variables) AddType(variable.TypeAnnotation);
                break;
            case DeclareVariableDecl variable:
                AddType(variable.TypeAnnotation);
                break;
            case EnumDecl enumeration:
                _names.Add(enumeration.Name.Name);
                break;
            case ClassDecl type:
                AddClass(type);
                break;
            case InterfaceDecl type:
                _names.Add(type.Name.Name);
                AddTypeParameters(type.TypeParams);
                foreach (var field in type.Fields) AddType(field.TypeAnnotation);
                foreach (var method in type.Methods) AddFunction(method.TypeParams, method.Parameters, method.ReturnType);
                break;
            case ExtendDecl extension:
                AddType(extension.TargetType);
                foreach (var method in extension.Methods) AddFunction(method.TypeParams, method.Parameters, method.ReturnType);
                break;
        }
    }

    private void AddClass(ClassDecl type)
    {
        _names.Add(type.Name.Name);
        if (type.BaseClass != null) _names.Add(type.BaseClass.Name);
        foreach (var implemented in type.Interfaces) _names.Add(implemented.Name);
        AddTypeParameters(type.TypeParams);
        foreach (var field in type.Fields) AddType(field.TypeAnnotation);
        foreach (var constructor in type.Constructors) AddFunction([], constructor.Parameters, null);
        foreach (var method in type.Methods) AddFunction(method.TypeParams, method.Parameters, method.ReturnType);
        foreach (var accessor in type.Accessors) AddFunction([], accessor.Parameters, accessor.ReturnType);
    }

    private void AddFunction(List<TypeParamDef> typeParameters, List<Parameter> parameters, TypeRef? returnType)
    {
        AddTypeParameters(typeParameters);
        foreach (var parameter in parameters) AddType(parameter.TypeAnnotation);
        AddType(returnType);
    }

    private void AddTypeParameters(List<TypeParamDef> typeParameters)
    {
        foreach (var parameter in typeParameters)
        {
            _names.Add(parameter.Name.Name);
            AddType(parameter.ExtendsBound);
            foreach (var bound in parameter.ImplementsBounds) AddType(bound);
        }
    }

    private void AddType(TypeRef? type)
    {
        switch (type)
        {
            case NamedTypeRef named:
                _names.Add(named.Name.Name);
                break;
            case GenericTypeRef generic:
                _names.Add(generic.Name.Name);
                foreach (var argument in generic.Arguments) AddType((argument as ConcreteTypeArgRef)?.Type ?? (argument as WildcardTypeArgRef)?.Bound);
                break;
            case ArrayTypeRef array:
                AddType(array.ElementType);
                break;
            case NullableTypeRef nullable:
                AddType(nullable.InnerType);
                break;
            case VariadicTypeRef variadic:
                AddType(variadic.ElementType);
                break;
            case TypePredicateRef predicate:
                AddType(predicate.TargetType);
                break;
            case MapTypeRef map:
                AddType(map.KeyType);
                AddType(map.ValueType);
                break;
            case UnionTypeRef union:
                foreach (var member in union.Types) AddType(member);
                break;
            case TupleTypeRef tuple:
                foreach (var element in tuple.ElementTypes) AddType(element);
                break;
            case StructTypeRef structure:
                foreach (var field in structure.Fields) AddType(field.Type);
                break;
            case FunctionTypeRef function:
                foreach (var parameter in function.ParamTypes) AddType(parameter);
                AddType(function.ReturnType);
                break;
        }
    }
}
