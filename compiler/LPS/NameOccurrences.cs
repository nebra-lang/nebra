using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>What a name written in a file stands for.</summary>
public enum NameRole
{
    /// <summary>Nothing the tree tells about, such as a contextual keyword or a name in broken code.</summary>
    Unknown,

    /// <summary>A variable, function, type or module, found in <see cref="NameOccurrence.Symbol"/> if it is known.</summary>
    Symbol,

    /// <summary>A type in a place where only a type can stand.</summary>
    Type,

    /// <summary>A type parameter where it is declared.</summary>
    TypeParameter,

    /// <summary>A field of a table, a class or an interface.</summary>
    Field,

    /// <summary>A method, or a member holding a function.</summary>
    Method,

    /// <summary>A member of an enum, with or without the name of the enum in front of it.</summary>
    EnumMember,

    /// <summary>The name of an annotation.</summary>
    Annotation,

    /// <summary>The label a <c>goto</c> jumps to.</summary>
    Label
}

/// <summary>One name written in a file.</summary>
public sealed record NameOccurrence(SourceToken Token, NameRole Role, SymID Symbol)
{
    public string Name => Token.Text;

    /// <summary>Whether the name may refer to something declared under it, going by its place alone.</summary>
    public bool IsReference => Role is NameRole.Symbol or NameRole.Type or NameRole.Unknown or NameRole.Annotation;
}

/// <summary>
/// Every name written in a file with what it stands for. The names come from the tokens of the
/// file, the code inside of interpolated strings included, and what they mean from the tree. A
/// name the tree does not tell about is listed as unknown instead of being missed.
/// </summary>
public sealed class NameOccurrences
{
    private readonly Dictionary<(int Line, int Column), (string Name, NameRole Role, SymID Symbol)> _meanings = new();
    private readonly HashSet<(int Line, int Column)> _builtInTypes = [];
    private readonly TypeTable _types;

    private NameOccurrences(AnalysisResult result)
    {
        _types = result.Types;
        foreach (var statement in result.Hir.Body) Visit(statement);
        if (result.Hir.Return != null) Visit(result.Hir.Return);

        All = SourceTokens.WithInterpolations(result).Select(Occurrence).OfType<NameOccurrence>().ToList();
    }

    /// <summary>The names in the order they are written, a keyword among them where it is used as one.</summary>
    public IReadOnlyList<NameOccurrence> All { get; }

    public static NameOccurrences Of(AnalysisResult result) => new(result);

    private NameOccurrence? Occurrence(SourceToken token)
    {
        var position = (token.Line, token.Column + 1);
        if (_meanings.TryGetValue(position, out var meaning) && meaning.Name == token.Text)
            return new NameOccurrence(token, meaning.Role, meaning.Symbol);

        if (token.Type != NebraLexer.NAME) return null;
        return new NameOccurrence(token, _builtInTypes.Contains(position) ? NameRole.Type : NameRole.Unknown, SymID.Invalid);
    }

    private void Note(NameRef? name, NameRole role)
    {
        if (name != null) _meanings[(name.Span.StartLn, name.Span.StartCol)] = (name.Name, role, name.Sym);
    }

    private void Note(IEnumerable<NameRef> names, NameRole role)
    {
        foreach (var name in names) Note(name, role);
    }

    private void Visit(Node node)
    {
        NoteNames(node);
        foreach (var child in NodeTree.Children(node)) Visit(child);
    }

    private void NoteNames(Node node)
    {
        switch (node)
        {
            case NameExpr name:
                Note(name.Name, name.EnumMember != null ? NameRole.EnumMember : NameRole.Symbol);
                break;
            case DotAccessExpr access:
                Note(access.FieldName, MemberRole(access));
                break;
            case MethodCallExpr call:
                Note(call.MethodName, NameRole.Method);
                break;
            case TableConstructorExpr table:
                foreach (var field in table.Fields) Note(field.Name, field.Value is FunctionDefExpr ? NameRole.Method : NameRole.Field);
                break;
            case FunctionDefExpr function:
                VisitSignature(function.TypeParams, [], function.ReturnType);
                break;
            case TypeCheckExpr check:
                VisitType(check.TargetType);
                break;
            case TypeCastExpr cast:
                VisitType(cast.TargetType);
                break;
            case InstanceOfExpr instanceOf:
                Note(instanceOf.ClassName, NameRole.Type);
                break;
            case NewExpr creation:
                Note(creation.ClassName, NameRole.Type);
                break;
            case MatchExpr match:
                foreach (var arm in match.Arms) VisitPattern(arm.Pattern);
                break;
            case Parameter parameter:
                Note(parameter.Name, NameRole.Symbol);
                VisitAnnotations(parameter.Annotations);
                VisitType(parameter.TypeAnnotation);
                break;
            case CatchClause clause:
                Note(clause.Name, NameRole.Symbol);
                break;
            case Decl declaration:
                VisitDeclaration(declaration);
                break;
            case Stmt statement:
                VisitStatement(statement);
                break;
        }
    }

    private void VisitStatement(Stmt statement)
    {
        switch (statement)
        {
            case ImportStmt import:
                Note(import.Alias, NameRole.Symbol);
                foreach (var specifier in import.Specifiers)
                {
                    Note(specifier.Name, NameRole.Symbol);
                    Note(specifier.Alias, NameRole.Symbol);
                }
                break;
            case NumericForStmt loop:
                Note(loop.VarName, NameRole.Symbol);
                break;
            case GenericForStmt loop:
                Note(loop.VarNames, NameRole.Symbol);
                break;
            case MatchStmt match:
                foreach (var arm in match.Arms) VisitPattern(arm.Pattern);
                break;
            case LabelStmt label:
                Note(label.Name, NameRole.Label);
                break;
            case GotoStmt jump:
                Note(jump.LabelName, NameRole.Label);
                break;
        }
    }

    private void VisitDeclaration(Decl declaration)
    {
        switch (declaration)
        {
            case FunctionDecl function:
                NotePath(function.NamePath, function.MethodName);
                VisitSignature(function.TypeParams, function.Annotations, function.ReturnType);
                break;
            case LocalFunctionDecl function:
                Note(function.Name, NameRole.Symbol);
                VisitSignature(function.TypeParams, function.Annotations, function.ReturnType);
                break;
            case DeclareFunctionDecl function:
                NotePath(function.NamePath, function.MethodName);
                VisitSignature(function.TypeParams, function.Annotations, function.ReturnType);
                break;
            case LocalDecl local:
                VisitAnnotations(local.Annotations);
                foreach (var variable in local.Variables)
                {
                    Note(variable.Name, NameRole.Symbol);
                    VisitType(variable.TypeAnnotation);
                }
                break;
            case DeclareVariableDecl variable:
                Note(variable.Name, NameRole.Symbol);
                VisitAnnotations(variable.Annotations);
                VisitType(variable.TypeAnnotation);
                break;
            case DeclareModuleDecl module:
                VisitAnnotations(module.Annotations);
                break;
            case EnumDecl enumeration:
                Note(enumeration.Name, NameRole.Type);
                VisitAnnotations(enumeration.Annotations);
                foreach (var member in enumeration.Members)
                {
                    Note(member.Name, NameRole.EnumMember);
                    VisitAnnotations(member.Annotations);
                    VisitType(member.TypeAnnotation);
                }
                break;
            case ClassDecl classDecl:
                VisitClass(classDecl);
                break;
            case InterfaceDecl interfaceDecl:
                VisitInterface(interfaceDecl);
                break;
            case ExtendDecl extend:
                VisitAnnotations(extend.Annotations);
                VisitType(extend.TargetType);
                foreach (var method in extend.Methods)
                {
                    Note(method.Name, method.Kind == ExtensionMemberKind.Getter ? NameRole.Field : NameRole.Method);
                    VisitSignature(method.TypeParams, method.Annotations, method.ReturnType);
                }
                break;
        }
    }

    private void VisitClass(ClassDecl declaration)
    {
        Note(declaration.Name, NameRole.Type);
        Note(declaration.BaseClass, NameRole.Type);
        Note(declaration.Interfaces, NameRole.Type);
        VisitAnnotations(declaration.Annotations);
        VisitTypeParameters(declaration.TypeParams);
        VisitTypeArguments(declaration.BaseClassTypeArgs.Concat(declaration.InterfaceTypeArgs.SelectMany(arguments => arguments)));

        foreach (var field in declaration.Fields)
        {
            Note(field.Name, NameRole.Field);
            VisitAnnotations(field.Annotations);
            VisitType(field.TypeAnnotation);
        }

        foreach (var classConstructor in declaration.Constructors) VisitAnnotations(classConstructor.Annotations);
        foreach (var accessor in declaration.Accessors)
        {
            Note(accessor.Name, NameRole.Field);
            VisitSignature([], accessor.Annotations, accessor.ReturnType);
        }

        foreach (var method in declaration.Methods)
        {
            Note(method.Name, NameRole.Method);
            VisitSignature(method.TypeParams, method.Annotations, method.ReturnType);
        }
    }

    private void VisitInterface(InterfaceDecl declaration)
    {
        Note(declaration.Name, NameRole.Type);
        Note(declaration.BaseInterfaces, NameRole.Type);
        VisitAnnotations(declaration.Annotations);
        VisitTypeParameters(declaration.TypeParams);
        VisitTypeArguments(declaration.BaseInterfaceTypeArgs.SelectMany(arguments => arguments));

        foreach (var field in declaration.Fields)
        {
            Note(field.Name, NameRole.Field);
            VisitAnnotations(field.Annotations);
            VisitType(field.TypeAnnotation);
        }

        foreach (var method in declaration.Methods)
        {
            Note(method.Name, NameRole.Method);
            VisitSignature(method.TypeParams, method.Annotations, method.ReturnType);
        }
    }

    private void NotePath(List<NameRef> path, NameRef? method)
    {
        for (var index = 0; index < path.Count; index++)
        {
            var isLast = index == path.Count - 1 && method == null;
            Note(path[index], index == 0 ? NameRole.Symbol : isLast ? NameRole.Method : NameRole.Field);
        }

        Note(method, NameRole.Method);
    }

    private NameRole MemberRole(DotAccessExpr access)
    {
        if (_types.GetByID(access.Object.Type, out var owner) && owner is EnumTableType) return NameRole.EnumMember;
        return _types.GetByID(access.Type, out var type) && type is FunctionType ? NameRole.Method : NameRole.Field;
    }

    private void VisitSignature(List<TypeParamDef> typeParameters, List<Annotation> annotations, TypeRef? returnType)
    {
        VisitAnnotations(annotations);
        VisitTypeParameters(typeParameters);
        VisitType(returnType);
    }

    private void VisitAnnotations(List<Annotation> annotations)
    {
        foreach (var annotation in annotations)
        {
            Note(annotation.Name, NameRole.Annotation);
            foreach (var argument in annotation.Args) Visit(argument.Value);
        }
    }

    private void VisitTypeParameters(List<TypeParamDef> parameters)
    {
        foreach (var parameter in parameters)
        {
            Note(parameter.Name, NameRole.TypeParameter);
            VisitType(parameter.ExtendsBound);
            foreach (var bound in parameter.ImplementsBounds) VisitType(bound);
        }
    }

    private void VisitPattern(MatchPattern? pattern)
    {
        Note(pattern?.Binding, NameRole.Symbol);
        VisitType(pattern?.TypeRef);
    }

    private void VisitTypeArguments(IEnumerable<TypeArgRef> arguments)
    {
        foreach (var argument in arguments)
        {
            VisitType(argument switch
            {
                ConcreteTypeArgRef concrete => concrete.Type,
                WildcardTypeArgRef wildcard => wildcard.Bound,
                _ => null
            });
        }
    }

    private void VisitType(TypeRef? type)
    {
        switch (type)
        {
            case NamedTypeRef named:
                Note(named.Name, NameRole.Type);
                break;
            case TypeParamRef parameter:
                Note(parameter.Name, NameRole.Type);
                break;
            case GenericTypeRef generic:
                Note(generic.Name, NameRole.Type);
                VisitTypeArguments(generic.Arguments);
                break;
            case PrimitiveTypeRef builtIn:
                _builtInTypes.Add((builtIn.Span.StartLn, builtIn.Span.StartCol));
                break;
            case ArrayTypeRef array:
                VisitType(array.ElementType);
                break;
            case NullableTypeRef nullable:
                VisitType(nullable.InnerType);
                break;
            case VariadicTypeRef variadic:
                VisitType(variadic.ElementType);
                break;
            case KeyOfTypeRef keyOf:
                VisitType(keyOf.Target);
                break;
            case UnionTypeRef union:
                foreach (var member in union.Types) VisitType(member);
                break;
            case TupleTypeRef tuple:
                foreach (var element in tuple.ElementTypes) VisitType(element);
                break;
            case FunctionTypeRef function:
                foreach (var parameter in function.ParamTypes) VisitType(parameter);
                VisitType(function.ReturnType);
                break;
            case TypePredicateRef predicate:
                Note(predicate.ParamName, NameRole.Symbol);
                VisitType(predicate.TargetType);
                break;
            case MapTypeRef map:
                VisitType(map.KeyType);
                VisitType(map.ValueType);
                break;
            case IndexedAccessTypeRef indexed:
                VisitType(indexed.Target);
                VisitType(indexed.Index);
                break;
            case StructTypeRef structure:
                foreach (var field in structure.Fields)
                {
                    Note(field.Name, NameRole.Field);
                    VisitType(field.Type);
                }
                break;
        }
    }
}
