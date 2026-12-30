namespace Nebra.IR;

/// <summary>The types written in a program tree, which <see cref="NodeTree"/> leaves out.</summary>
public static class WrittenTypes
{
    /// <summary>
    /// The types written at <paramref name="node"/> itself: annotations, return types, the targets of
    /// <c>is</c> and <c>as</c>, patterns and the bounds of type parameters. Those of the nodes beneath
    /// it, parameters included, belong to these.
    /// </summary>
    public static IEnumerable<TypeRef> Of(Node node)
    {
        var types = node switch
        {
            Parameter parameter => [parameter.TypeAnnotation],
            LocalDecl local => local.Variables.Select(variable => variable.TypeAnnotation),
            FunctionDecl function => BoundsOf(function.TypeParams).Append(function.ReturnType),
            LocalFunctionDecl function => BoundsOf(function.TypeParams).Append(function.ReturnType),
            DeclareFunctionDecl function => BoundsOf(function.TypeParams).Append(function.ReturnType),
            FunctionDefExpr function => BoundsOf(function.TypeParams).Append(function.ReturnType),
            DeclareVariableDecl variable => [variable.TypeAnnotation],
            EnumDecl enumeration => enumeration.Members.Select(member => member.TypeAnnotation),
            ClassDecl declaration => OfClass(declaration),
            InterfaceDecl declaration => OfInterface(declaration),
            ExtendDecl extend => extend.Methods.SelectMany(method => BoundsOf(method.TypeParams).Append(method.ReturnType)).Prepend(extend.TargetType),
            TypeCheckExpr check => [check.TargetType],
            TypeCastExpr cast => [cast.TargetType],
            InstanceOfExpr instanceOf => [instanceOf.TargetType],
            MatchStmt match => match.Arms.Select(arm => arm.Pattern?.TypeRef),
            MatchExpr match => match.Arms.Select(arm => arm.Pattern?.TypeRef),
            _ => (IEnumerable<TypeRef?>)[],
        };
        return types.OfType<TypeRef>();
    }

    /// <summary>The type parameters the types written at <paramref name="node"/> and beneath it may name because it declares them.</summary>
    public static IEnumerable<TypeParamDef> TypeParamsOf(Node node) => node switch
    {
        FunctionDecl function => function.TypeParams,
        LocalFunctionDecl function => function.TypeParams,
        DeclareFunctionDecl function => function.TypeParams,
        FunctionDefExpr function => function.TypeParams,
        ClassDecl declaration => declaration.Methods.SelectMany(method => method.TypeParams).Concat(declaration.TypeParams),
        InterfaceDecl declaration => declaration.Methods.SelectMany(method => method.TypeParams).Concat(declaration.TypeParams),
        ExtendDecl extend => extend.Methods.SelectMany(method => method.TypeParams),
        _ => [],
    };

    /// <summary>The types <paramref name="type"/> is made of, such as the element type of a list.</summary>
    public static IEnumerable<TypeRef> PartsOf(TypeRef type)
    {
        var parts = type switch
        {
            GenericTypeRef generic => OfArguments(generic.Arguments),
            NullableTypeRef nullable => [nullable.InnerType],
            UnionTypeRef union => union.Types,
            ArrayTypeRef list => [list.ElementType],
            MapTypeRef map => [map.KeyType, map.ValueType],
            TupleTypeRef tuple => tuple.ElementTypes,
            StructTypeRef structure => structure.Fields.Select(field => field.Type),
            FunctionTypeRef function => function.ParamTypes.Append(function.ReturnType),
            VariadicTypeRef variadic => [variadic.ElementType],
            KeyOfTypeRef keyOf => [keyOf.Target],
            IndexedAccessTypeRef indexed => [indexed.Target, indexed.Index],
            TypePredicateRef predicate => [predicate.TargetType],
            _ => (IEnumerable<TypeRef?>)[],
        };
        return parts.OfType<TypeRef>();
    }

    /// <summary>The types written as type arguments, the bounds of wildcards included.</summary>
    public static IEnumerable<TypeRef> OfArguments(IEnumerable<TypeArgRef> arguments) =>
        arguments.Select(argument => argument is ConcreteTypeArgRef concrete ? concrete.Type : (argument as WildcardTypeArgRef)?.Bound).OfType<TypeRef>();

    private static IEnumerable<TypeRef?> OfClass(ClassDecl declaration) =>
        BoundsOf(declaration.TypeParams)
            .Concat(OfArguments(declaration.BaseClassTypeArgs))
            .Concat(declaration.InterfaceTypeArgs.SelectMany(OfArguments))
            .Concat(declaration.Fields.Select(field => field.TypeAnnotation))
            .Concat(declaration.Methods.SelectMany(method => BoundsOf(method.TypeParams).Append(method.ReturnType)))
            .Concat(declaration.Accessors.Select(accessor => accessor.ReturnType));

    private static IEnumerable<TypeRef?> OfInterface(InterfaceDecl declaration) =>
        BoundsOf(declaration.TypeParams)
            .Concat(declaration.BaseInterfaceTypeArgs.SelectMany(OfArguments))
            .Concat(declaration.Fields.Select(field => field.TypeAnnotation))
            .Concat(declaration.Methods.SelectMany(method => BoundsOf(method.TypeParams).Append(method.ReturnType)));

    private static IEnumerable<TypeRef?> BoundsOf(List<TypeParamDef> typeParams) =>
        typeParams.SelectMany(typeParam => typeParam.ImplementsBounds.Prepend(typeParam.ExtendsBound!));
}
