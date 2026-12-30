using Nebra.IR;

namespace Nebra.LPS;

/// <summary>What a name does at the place it is written.</summary>
public enum WrittenRole
{
    /// <summary>Introduces a variable, a function, a parameter or a type.</summary>
    Declaration,

    /// <summary>Uses a variable, a function or a type.</summary>
    Use,

    /// <summary>Introduces a type parameter.</summary>
    TypeParameter,

    /// <summary>Names the parameter a type predicate such as <c>value is Player</c> narrows, which is the owner.</summary>
    PredicateParameter,

    /// <summary>Introduces a field, method, accessor or enum member.</summary>
    MemberDeclaration,

    /// <summary>Names a member of the value before it, as in <c>value.name</c> and <c>value:name()</c>.</summary>
    MemberAccess,

    /// <summary>Names a part after the first of <c>function a.b:c()</c>.</summary>
    FunctionPath,

    /// <summary>Is the key of a field in a table constructor.</summary>
    TableKey,

    /// <summary>Is the text of an index such as <c>value["name"]</c> or of a table key such as <c>["name"] = 1</c>.</summary>
    IndexKey,

    /// <summary>Introduces a field of a table type such as <c>{ name: string }</c>.</summary>
    StructField,

    /// <summary>Is a string in a type, such as the keys in <c>Pick&lt;Player, "name"&gt;</c>.</summary>
    TypeKey,

    /// <summary>Is the name at the end of an id <c>reflect</c> knows a declaration by, such as <c>"main::Weapon"</c>. The owner is the text.</summary>
    ReflectionId,

    /// <summary>Names what an import takes from a module.</summary>
    ImportedName,

    /// <summary>Names a module.</summary>
    Module,

    /// <summary>Introduces a label.</summary>
    Label,

    /// <summary>Names the label a <c>goto</c> jumps to.</summary>
    LabelUse,

    /// <summary>Names an annotation.</summary>
    Annotation,

    /// <summary>Names the parameter of an annotation an argument is for, as in <c>@tag(caption = "x")</c>. The owner is the name of the annotation.</summary>
    AnnotationArgument
}

/// <summary>
/// A name as it stands in a file: what it does there and the node it belongs to. The owner is the
/// declaration, expression, statement or type that writes the name.
/// </summary>
public readonly record struct WrittenName(NameRef Name, WrittenRole Role, object Owner);

/// <summary>
/// Lists every name written in a program: in declarations, statements and expressions, in types
/// wherever one can stand, and in annotations. Everything that looks for names in a file goes
/// through here, so a form of the language is either known to all of it or to none.
/// </summary>
public static class NameWalker
{
    /// <summary>Every name in <paramref name="script"/>.</summary>
    public static List<WrittenName> In(IRScript script)
    {
        var names = new List<WrittenName>();
        foreach (var statement in script.Body) Visit(statement, names);
        if (script.Return != null) Visit(script.Return, names);
        return names;
    }

    /// <summary>Every name in <paramref name="node"/> and the nodes nested inside it.</summary>
    public static List<WrittenName> In(Node node)
    {
        var names = new List<WrittenName>();
        Visit(node, names);
        return names;
    }

    private static void Visit(Node node, List<WrittenName> names)
    {
        switch (node)
        {
            case Stmt statement:
                VisitStatement(statement, names);
                break;
            case Expr expression:
                VisitExpression(expression, names);
                break;
            case Parameter parameter:
                Add(names, parameter.Name, WrittenRole.Declaration, parameter);
                VisitType(parameter.TypeAnnotation, names);
                VisitAnnotations(parameter.Annotations, names);
                break;
            case CatchClause clause:
                Add(names, clause.Name, WrittenRole.Declaration, clause);
                break;
        }

        foreach (var child in NodeTree.Children(node)) Visit(child, names);
    }

    private static void VisitStatement(Stmt statement, List<WrittenName> names)
    {
        switch (statement)
        {
            case FunctionDecl function:
                VisitFunctionName(function, function.NamePath, function.MethodName, names);
                VisitSignature(function.TypeParams, function.Parameters, function.ReturnType, names);
                VisitAnnotations(function.Annotations, names);
                break;
            case LocalFunctionDecl function:
                Add(names, function.Name, WrittenRole.Declaration, function);
                VisitSignature(function.TypeParams, function.Parameters, function.ReturnType, names);
                VisitAnnotations(function.Annotations, names);
                break;
            case DeclareFunctionDecl function:
                VisitFunctionName(function, function.NamePath, function.MethodName, names);
                VisitSignature(function.TypeParams, function.Parameters, function.ReturnType, names);
                VisitAnnotations(function.Annotations, names);
                break;
            case LocalDecl local:
                foreach (var variable in local.Variables)
                {
                    Add(names, variable.Name, WrittenRole.Declaration, local);
                    VisitType(variable.TypeAnnotation, names);
                }
                VisitAnnotations(local.Annotations, names);
                break;
            case DeclareVariableDecl variable:
                Add(names, variable.Name, WrittenRole.Declaration, variable);
                VisitType(variable.TypeAnnotation, names);
                VisitAnnotations(variable.Annotations, names);
                break;
            case DeclareModuleDecl module:
                Add(names, module.ModuleName, WrittenRole.Module, module);
                VisitAnnotations(module.Annotations, names);
                break;
            case EnumDecl enumeration:
                VisitEnum(enumeration, names);
                break;
            case ClassDecl classDecl:
                VisitClass(classDecl, names);
                break;
            case InterfaceDecl interfaceDecl:
                VisitInterface(interfaceDecl, names);
                break;
            case ExtendDecl extend:
                VisitType(extend.TargetType, names);
                foreach (var method in extend.Methods)
                {
                    if (method.Kind != ExtensionMemberKind.Operator) Add(names, method.Name, WrittenRole.MemberDeclaration, extend);
                    VisitSignature(method.TypeParams, method.Parameters, method.ReturnType, names);
                    VisitAnnotations(method.Annotations, names);
                }
                VisitAnnotations(extend.Annotations, names);
                break;
            case NumericForStmt loop:
                Add(names, loop.VarName, WrittenRole.Declaration, loop);
                break;
            case GenericForStmt loop:
                foreach (var variable in loop.VarNames) Add(names, variable, WrittenRole.Declaration, loop);
                break;
            case MatchStmt match:
                foreach (var arm in match.Arms) VisitPattern(match, arm.Pattern, names);
                break;
            case ImportStmt import:
                Add(names, import.Module, WrittenRole.Module, import);
                Add(names, import.Alias, WrittenRole.Declaration, import);
                foreach (var specifier in import.Specifiers)
                {
                    Add(names, specifier.Name, WrittenRole.ImportedName, import);
                    Add(names, specifier.Alias, WrittenRole.Declaration, import);
                }
                break;
            case LabelStmt label:
                Add(names, label.Name, WrittenRole.Label, label);
                break;
            case GotoStmt jump:
                Add(names, jump.LabelName, WrittenRole.LabelUse, jump);
                break;
        }
    }

    private static void VisitEnum(EnumDecl enumeration, List<WrittenName> names)
    {
        Add(names, enumeration.Name, WrittenRole.Declaration, enumeration);
        foreach (var member in enumeration.Members)
        {
            Add(names, member.Name, WrittenRole.MemberDeclaration, enumeration);
            VisitType(member.TypeAnnotation, names);
            VisitAnnotations(member.Annotations, names);
        }
        VisitAnnotations(enumeration.Annotations, names);
    }

    private static void VisitClass(ClassDecl classDecl, List<WrittenName> names)
    {
        Add(names, classDecl.Name, WrittenRole.Declaration, classDecl);
        VisitTypeParameters(classDecl.TypeParams, names);
        Add(names, classDecl.BaseClass, WrittenRole.Use, classDecl);
        VisitTypeArguments(classDecl.BaseClassTypeArgs, names);
        foreach (var implemented in classDecl.Interfaces) Add(names, implemented, WrittenRole.Use, classDecl);
        foreach (var arguments in classDecl.InterfaceTypeArgs) VisitTypeArguments(arguments, names);
        foreach (var field in classDecl.Fields)
        {
            Add(names, field.Name, WrittenRole.MemberDeclaration, classDecl);
            VisitType(field.TypeAnnotation, names);
            VisitAnnotations(field.Annotations, names);
        }
        foreach (var constructor in classDecl.Constructors) VisitAnnotations(constructor.Annotations, names);
        foreach (var method in classDecl.Methods)
        {
            if (!method.IsOperator) Add(names, method.Name, WrittenRole.MemberDeclaration, classDecl);
            VisitSignature(method.TypeParams, method.Parameters, method.ReturnType, names);
            VisitAnnotations(method.Annotations, names);
        }
        foreach (var accessor in classDecl.Accessors)
        {
            Add(names, accessor.Name, WrittenRole.MemberDeclaration, classDecl);
            VisitType(accessor.ReturnType, names);
            VisitAnnotations(accessor.Annotations, names);
        }
        VisitAnnotations(classDecl.Annotations, names);
    }

    private static void VisitInterface(InterfaceDecl interfaceDecl, List<WrittenName> names)
    {
        Add(names, interfaceDecl.Name, WrittenRole.Declaration, interfaceDecl);
        VisitTypeParameters(interfaceDecl.TypeParams, names);
        foreach (var extended in interfaceDecl.BaseInterfaces) Add(names, extended, WrittenRole.Use, interfaceDecl);
        foreach (var arguments in interfaceDecl.BaseInterfaceTypeArgs) VisitTypeArguments(arguments, names);
        foreach (var field in interfaceDecl.Fields)
        {
            Add(names, field.Name, WrittenRole.MemberDeclaration, interfaceDecl);
            VisitType(field.TypeAnnotation, names);
            VisitAnnotations(field.Annotations, names);
        }
        foreach (var method in interfaceDecl.Methods)
        {
            Add(names, method.Name, WrittenRole.MemberDeclaration, interfaceDecl);
            VisitSignature(method.TypeParams, method.Parameters, method.ReturnType, names);
            VisitAnnotations(method.Annotations, names);
        }
        VisitAnnotations(interfaceDecl.Annotations, names);
    }

    private static void VisitExpression(Expr expression, List<WrittenName> names)
    {
        switch (expression)
        {
            case NameExpr name:
                Add(names, name.Name, WrittenRole.Use, name);
                break;
            case DotAccessExpr access:
                Add(names, access.FieldName, WrittenRole.MemberAccess, access);
                break;
            case MethodCallExpr call:
                Add(names, call.MethodName, WrittenRole.MemberAccess, call);
                break;
            case IndexAccessExpr { Index: StringLiteralExpr key } access:
                names.Add(new WrittenName(new NameRef(key.Value, key.Span), WrittenRole.IndexKey, access));
                break;
            case NewExpr creation:
                Add(names, creation.ClassName, WrittenRole.Use, creation);
                break;
            case FunctionDefExpr function:
                VisitSignature(function.TypeParams, function.Parameters, function.ReturnType, names);
                break;
            case TableConstructorExpr table:
                foreach (var field in table.Fields)
                {
                    Add(names, field.Name, WrittenRole.TableKey, table);
                    if (field.Key is StringLiteralExpr key) names.Add(new WrittenName(new NameRef(key.Value, key.Span), WrittenRole.IndexKey, table));
                }
                break;
            case TypeCheckExpr check:
                VisitType(check.TargetType, names);
                break;
            case TypeCastExpr cast:
                VisitType(cast.TargetType, names);
                break;
            case InstanceOfExpr { TargetType: { } target }:
                VisitType(target, names);
                break;
            case InstanceOfExpr check:
                Add(names, check.ClassName, WrittenRole.Use, check);
                break;
            case MatchExpr match:
                foreach (var arm in match.Arms) VisitPattern(match, arm.Pattern, names);
                break;
        }
    }

    private static void VisitFunctionName(Decl function, List<NameRef> path, NameRef? method, List<WrittenName> names)
    {
        for (var index = 0; index < path.Count; index++)
        {
            var role = index > 0 ? WrittenRole.FunctionPath : path.Count == 1 && method == null ? WrittenRole.Declaration : WrittenRole.Use;
            Add(names, path[index], role, function);
        }

        Add(names, method, WrittenRole.FunctionPath, function);
    }

    private static void VisitPattern(Node match, MatchPattern? pattern, List<WrittenName> names)
    {
        if (pattern == null) return;
        Add(names, pattern.Binding, WrittenRole.Declaration, match);
        VisitType(pattern.TypeRef, names);
    }

    private static void VisitSignature(List<TypeParamDef> typeParameters, List<Parameter> parameters, TypeRef? returnType, List<WrittenName> names)
    {
        VisitTypeParameters(typeParameters, names);
        if (returnType is not TypePredicateRef predicate)
        {
            VisitType(returnType, names);
            return;
        }

        var narrowed = parameters.Find(parameter => parameter.Name.Name == predicate.ParamName.Name);
        Add(names, predicate.ParamName, WrittenRole.PredicateParameter, (object?)narrowed ?? predicate);
        VisitType(predicate.TargetType, names);
    }

    private static void VisitTypeParameters(List<TypeParamDef> typeParameters, List<WrittenName> names)
    {
        foreach (var typeParameter in typeParameters)
        {
            Add(names, typeParameter.Name, WrittenRole.TypeParameter, typeParameter);
            VisitType(typeParameter.ExtendsBound, names);
            foreach (var bound in typeParameter.ImplementsBounds) VisitType(bound, names);
        }
    }

    private static void VisitTypeArguments(List<TypeArgRef> arguments, List<WrittenName> names)
    {
        foreach (var argument in arguments)
        {
            switch (argument)
            {
                case ConcreteTypeArgRef concrete:
                    VisitType(concrete.Type, names);
                    break;
                case WildcardTypeArgRef wildcard:
                    VisitType(wildcard.Bound, names);
                    break;
            }
        }
    }

    private static void VisitType(TypeRef? type, List<WrittenName> names)
    {
        switch (type)
        {
            case NamedTypeRef named:
                Add(names, named.Name, WrittenRole.Use, named);
                break;
            case TypeParamRef parameter:
                Add(names, parameter.Name, WrittenRole.Use, parameter);
                break;
            case GenericTypeRef generic:
                Add(names, generic.Name, WrittenRole.Use, generic);
                VisitTypeArguments(generic.Arguments, names);
                foreach (var argument in generic.Arguments.OfType<ConcreteTypeArgRef>().Skip(1)) VisitTypeKeys(generic, argument.Type, names);
                break;
            case ArrayTypeRef array:
                VisitType(array.ElementType, names);
                break;
            case NullableTypeRef nullable:
                VisitType(nullable.InnerType, names);
                break;
            case UnionTypeRef union:
                foreach (var member in union.Types) VisitType(member, names);
                break;
            case FunctionTypeRef function:
                foreach (var parameter in function.ParamTypes) VisitType(parameter, names);
                VisitType(function.ReturnType, names);
                break;
            case TypePredicateRef predicate:
                Add(names, predicate.ParamName, WrittenRole.PredicateParameter, predicate);
                VisitType(predicate.TargetType, names);
                break;
            case MapTypeRef map:
                VisitType(map.KeyType, names);
                VisitType(map.ValueType, names);
                break;
            case StructTypeRef structure:
                foreach (var field in structure.Fields)
                {
                    Add(names, field.Name, WrittenRole.StructField, structure);
                    VisitType(field.Type, names);
                }
                break;
            case TupleTypeRef tuple:
                foreach (var element in tuple.ElementTypes) VisitType(element, names);
                break;
            case VariadicTypeRef variadic:
                VisitType(variadic.ElementType, names);
                break;
            case KeyOfTypeRef keyOf:
                VisitType(keyOf.Target, names);
                break;
            case IndexedAccessTypeRef indexed:
                VisitType(indexed.Target, names);
                VisitType(indexed.Index, names);
                VisitTypeKeys(indexed, indexed.Index, names);
                break;
        }
    }

    private static void VisitTypeKeys(TypeRef owner, TypeRef keys, List<WrittenName> names)
    {
        switch (keys)
        {
            case LiteralTypeRef { Value.StringValue: { } key } literal:
                names.Add(new WrittenName(new NameRef(key, literal.Span), WrittenRole.TypeKey, owner));
                break;
            case UnionTypeRef union:
                foreach (var member in union.Types) VisitTypeKeys(owner, member, names);
                break;
        }
    }

    private static void VisitAnnotations(List<Annotation> annotations, List<WrittenName> names)
    {
        foreach (var annotation in annotations)
        {
            Add(names, annotation.Name, WrittenRole.Annotation, annotation);
            foreach (var argument in annotation.Args) Visit(argument.Value, names);
        }
    }

    private static void Add(List<WrittenName> names, NameRef? name, WrittenRole role, object owner)
    {
        if (name != null) names.Add(new WrittenName(name, role, owner));
    }
}
