using Nebra.IR;

namespace Nebra.Compiler;

/// <summary>Looks up the names <c>[stdlib] disabled</c> can hold in the declarations of the standard library.</summary>
internal static class StdlibNames
{
    /// <summary>Whether <paramref name="script"/> declares <paramref name="name"/>, a global or package, or a member as in <c>string.dump</c>.</summary>
    public static bool IsDeclared(IRScript script, string name)
    {
        var dot = name.IndexOf('.');
        if (dot < 0) return script.Body.Exists(statement => NameOf(statement) == name);

        return script.Body
            .Where(statement => NameOf(statement) == name[..dot])
            .SelectMany(statement => MembersOf(script, statement))
            .Contains(name[(dot + 1)..]);
    }

    private static string? NameOf(Stmt statement) => statement switch
    {
        DeclareFunctionDecl { NamePath: [var name] } => name.Name,
        DeclareVariableDecl variable => variable.Name.Name,
        DeclareModuleDecl module => module.ModuleName.Name,
        InterfaceDecl @interface => @interface.Name.Name,
        ClassDecl @class => @class.Name.Name,
        EnumDecl @enum => @enum.Name.Name,
        _ => null,
    };

    private static IEnumerable<string?> MembersOf(IRScript script, Stmt statement) => statement switch
    {
        InterfaceDecl @interface => @interface.Methods.Select(method => method.Name.Name).Concat(@interface.Fields.Select(field => field.Name.Name)),
        ClassDecl @class => @class.Methods.Select(method => method.Name.Name)
            .Concat(@class.Fields.Select(field => field.Name.Name))
            .Concat(@class.Accessors.Select(accessor => accessor.Name.Name)),
        DeclareModuleDecl module => module.Members.Select(NameOf),
        DeclareVariableDecl { TypeAnnotation: StructTypeRef structure } => structure.Fields.Select(field => field.Name.Name),
        DeclareVariableDecl { TypeAnnotation: NamedTypeRef type } => script.Body
            .Where(candidate => candidate is InterfaceDecl or ClassDecl && NameOf(candidate) == type.Name.Name)
            .SelectMany(candidate => MembersOf(script, candidate)),
        _ => [],
    };
}
