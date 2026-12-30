using Nebra.Diagnostics;
using Nebra.Doc;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// Finds the names of parameters, type parameters and members in the documentation comments of the
/// declarations they belong to, such as the one behind <c>@param</c>. They follow a rename, although
/// the compiler does not read them.
/// </summary>
public static class DocumentedNames
{
    /// <summary>A declaration a comment can document, with the place it is written at.</summary>
    private sealed class Documented(TextSpan place, object declaration, List<TypeParamDef> typeParameters, List<Parameter> parameters, IReadOnlyList<Documented>? members = null)
    {
        public TextSpan Place { get; } = place;

        public object Declaration { get; } = declaration;

        public List<TypeParamDef> TypeParameters { get; } = typeParameters;

        public List<Parameter> Parameters { get; } = parameters;

        public IReadOnlyList<Documented> Members { get; } = members ?? [];
    }

    /// <summary>The places in the comments of its file that name what <paramref name="declaration"/> declares.</summary>
    public static IEnumerable<TextSpan> Of(Occurrence declaration)
    {
        if (!declaration.IsDeclaration || !declaration.File.SourceText.Contains("--", StringComparison.Ordinal)) return [];

        return declaration.Written.Owner switch
        {
            Parameter parameter => Mentions(declaration, documented => documented.Parameters.Contains(parameter), DocMentionKind.Parameter),
            TypeParamDef parameter => OfTypeParameter(declaration, parameter),
            ClassDecl or InterfaceDecl when declaration.Written.Role == WrittenRole.MemberDeclaration
                => Mentions(declaration, documented => ReferenceEquals(documented.Declaration, declaration.Written.Owner), DocMentionKind.Field),
            _ => []
        };
    }

    /// <summary>A type parameter is also named in the types of the comment, and in those of the members of a class.</summary>
    private static IEnumerable<TextSpan> OfTypeParameter(Occurrence declaration, TypeParamDef parameter)
    {
        var owner = In(declaration.File).FirstOrDefault(documented => documented.TypeParameters.Contains(parameter));
        if (owner == null) return [];

        var members = owner.Members.Where(member => member.TypeParameters.All(other => other.Name.Name != declaration.Name)).Select(member => member.Declaration).ToHashSet(ReferenceEqualityComparer.Instance);
        return Mentions(declaration, documented => ReferenceEquals(documented.Declaration, owner.Declaration), DocMentionKind.TypeParameter, DocMentionKind.Type)
            .Concat(Mentions(declaration, documented => members.Contains(documented.Declaration), DocMentionKind.Type));
    }

    private static IEnumerable<TextSpan> Mentions(Occurrence declaration, Func<Documented, bool> isMeant, params DocMentionKind[] kinds)
    {
        var file = declaration.File;
        var lines = file.SourceText.Split('\n');
        var types = DocTypeNames.In(file.Hir);
        return In(file).Where(isMeant)
            .Where(documented => DocCommentParser.BeginsLine(lines, documented.Place))
            .SelectMany(documented => DocCommentParser.MentionsAbove(lines, documented.Place.StartLn, types))
            .Where(mention => mention.Name == declaration.Name && kinds.Contains(mention.Kind))
            .Select(mention => new TextSpan(file.FilePath, mention.Line, mention.Column, mention.Line, mention.Column + mention.Name.Length));
    }

    private static IEnumerable<Documented> In(AnalysisResult file)
    {
        return NodeTree.Index(file.Hir).Values.OfType<Stmt>().Select(Read).OfType<Documented>().SelectMany(documented => documented.Members.Prepend(documented));
    }

    private static Documented? Read(Stmt statement)
    {
        var place = statement.Span;
        return statement switch
        {
            FunctionDecl function => new Documented(place, function, function.TypeParams, function.Parameters),
            LocalFunctionDecl function => new Documented(place, function, function.TypeParams, function.Parameters),
            DeclareFunctionDecl function => new Documented(place, function, function.TypeParams, function.Parameters),
            LocalDecl { Values: [FunctionDefExpr function] } => new Documented(place, function, function.TypeParams, function.Parameters),
            AssignStmt { Values: [FunctionDefExpr function] } => new Documented(place, function, function.TypeParams, function.Parameters),
            ClassDecl type => new Documented(place, type, type.TypeParams, [],
            [
                .. type.Constructors.Select(constructor => new Documented(constructor.Span, constructor, constructor.TypeParams, constructor.Parameters)),
                .. type.Fields.Select(field => new Documented(field.Span, field, [], [])),
                .. type.Methods.Select(method => new Documented(method.Span, method, method.TypeParams, method.Parameters)),
                .. type.Accessors.Select(accessor => new Documented(accessor.Span, accessor, accessor.TypeParams, accessor.Parameters))
            ]),
            InterfaceDecl type => new Documented(place, type, type.TypeParams, [],
            [
                .. type.Fields.Select(field => new Documented(field.Span, field, [], [])),
                .. type.Methods.Select(method => new Documented(method.Span, method, method.TypeParams, method.Parameters))
            ]),
            ExtendDecl extension => new Documented(place, extension, [], [],
                extension.Methods.Select(method => new Documented(method.Span, method, method.TypeParams, method.Parameters)).ToList()),
            _ => null
        };
    }
}
