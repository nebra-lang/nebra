using Nebra.IR;

namespace Nebra.Compiler.Annotations;

/// <summary>Finds what annotations are written on.</summary>
public static class AnnotationTargets
{
    /// <summary>The kind of target <paramref name="annotated"/> is, or <c>null</c> for one that only describes what the host provides, such as a <c>declare function</c>.</summary>
    public static AnnotationTargetKind? KindOf(IAnnotated annotated) => annotated switch
    {
        FunctionDecl => AnnotationTargetKind.Function,
        LocalFunctionDecl => AnnotationTargetKind.LocalFunction,
        LocalDecl => AnnotationTargetKind.Variable,
        ClassDecl => AnnotationTargetKind.Class,
        EnumDecl => AnnotationTargetKind.Enum,
        InterfaceDecl => AnnotationTargetKind.Interface,
        ExtendDecl => AnnotationTargetKind.Extend,
        Parameter => AnnotationTargetKind.Parameter,
        EnumMember => AnnotationTargetKind.EnumMember,
        ClassFieldNode => AnnotationTargetKind.ClassField,
        ClassMethodNode => AnnotationTargetKind.ClassMethod,
        ClassConstructorNode => AnnotationTargetKind.ClassConstructor,
        ClassAccessorNode => AnnotationTargetKind.ClassAccessor,
        InterfaceFieldNode => AnnotationTargetKind.InterfaceField,
        InterfaceMethodNode => AnnotationTargetKind.InterfaceMethod,
        ExtensionMethodNode => AnnotationTargetKind.ExtensionMethod,
        _ => null,
    };

    /// <summary>The targets of one kind, in words.</summary>
    public static string Describe(AnnotationTargetKind? target) => target switch
    {
        AnnotationTargetKind.Function => "functions",
        AnnotationTargetKind.LocalFunction => "local functions",
        AnnotationTargetKind.Variable => "variables",
        AnnotationTargetKind.Parameter => "parameters",
        AnnotationTargetKind.Enum => "enums",
        AnnotationTargetKind.EnumMember => "enum members",
        AnnotationTargetKind.Class => "classes",
        AnnotationTargetKind.ClassMethod => "class methods",
        AnnotationTargetKind.ClassField => "class fields",
        AnnotationTargetKind.ClassConstructor => "constructors",
        AnnotationTargetKind.ClassAccessor => "getters and setters",
        AnnotationTargetKind.Interface => "interfaces",
        AnnotationTargetKind.InterfaceMethod => "interface methods",
        AnnotationTargetKind.InterfaceField => "interface fields",
        AnnotationTargetKind.Extend => "extend blocks",
        AnnotationTargetKind.ExtensionMethod => "extension methods",
        _ => "declared functions, variables and modules",
    };

    /// <summary>Every declaration in <paramref name="script"/>, with its members and parameters, wherever it is nested.</summary>
    public static IEnumerable<IAnnotated> In(IRScript script) => NodeTree.Index(script).Values.SelectMany(AnnotatedAt);

    private static IEnumerable<IAnnotated> AnnotatedAt(Node node)
    {
        IEnumerable<IAnnotated> members = node switch
        {
            ClassDecl declaration => [.. declaration.Fields, .. declaration.Methods, .. declaration.Constructors, .. declaration.Accessors],
            InterfaceDecl declaration => [.. declaration.Fields, .. declaration.Methods],
            EnumDecl declaration => declaration.Members,
            ExtendDecl declaration => declaration.Methods,
            _ => [],
        };
        return node is IAnnotated annotated ? members.Prepend(annotated) : members;
    }
}
