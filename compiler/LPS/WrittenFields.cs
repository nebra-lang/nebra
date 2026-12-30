using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// Finds the place a field of a plain table is written for one value. Table types with the same
/// fields are one type to the compiler, which knows the place of the first of them only. The
/// variable or parameter the value comes from tells its own one: in the type it is annotated with,
/// or in the table it starts out as.
/// </summary>
public static class WrittenFields
{
    /// <summary>The name of the field <paramref name="name"/> of <paramref name="value"/> where it is written, or null when the variable behind the value does not write it.</summary>
    public static NameRef? Of(WorkspaceSnapshot snapshot, Expr value, string name) => FieldOf(SourceOf(snapshot, value), name)?.Name;

    /// <summary>The name of the field <paramref name="name"/> in the type the variable <paramref name="variable"/> is annotated with.</summary>
    public static NameRef? OfAnnotation(WorkspaceSnapshot snapshot, SymID variable, string name) => FieldOf(AnnotationOf(snapshot, variable), name)?.Name;

    /// <summary>The table type or the table written for <paramref name="value"/>.</summary>
    private static object? SourceOf(WorkspaceSnapshot snapshot, Expr value) => value switch
    {
        ParenExpr paren => SourceOf(snapshot, paren.Inner),
        NameExpr name => AnnotationOf(snapshot, name.Name.Sym) ?? TableOf(snapshot, name.Name.Sym),
        DotAccessExpr access => FieldOf(SourceOf(snapshot, access.Object), access.FieldName.Name)?.Source,
        TableConstructorExpr table => table,
        _ => null,
    };

    private static object? AnnotationOf(WorkspaceSnapshot snapshot, SymID variable)
    {
        if (!TryGetDeclaration(snapshot, variable, out var name, out var node)) return null;
        return WithoutNil(node switch
        {
            Parameter parameter => parameter.TypeAnnotation,
            DeclareVariableDecl declared => declared.TypeAnnotation,
            LocalDecl local => local.Variables.Find(candidate => candidate.Name.Name == name)?.TypeAnnotation,
            _ => null,
        });
    }

    private static object? TableOf(WorkspaceSnapshot snapshot, SymID variable)
    {
        if (!TryGetDeclaration(snapshot, variable, out var name, out var node) || node is not LocalDecl local) return null;

        var index = local.Variables.FindIndex(candidate => candidate.Name.Name == name);
        return local.Values.ElementAtOrDefault(index) as TableConstructorExpr;
    }

    private static bool TryGetDeclaration(WorkspaceSnapshot snapshot, SymID variable, out string name, out Node node)
    {
        name = "";
        node = null!;
        if (!snapshot.TryGetSymbol(snapshot.Origin(variable), out var symbol)) return false;

        name = symbol.Name;
        return snapshot.TryGetDeclaration(symbol.DeclaringNode, out node);
    }

    private static (NameRef Name, object? Source)? FieldOf(object? source, string name)
    {
        return source switch
        {
            StructTypeRef structure when structure.Fields.Find(field => !field.IsMeta && field.Name.Name == name) is { } field => (field.Name, WithoutNil(field.Type)),
            TableConstructorExpr table when table.Fields.Find(field => field.Name?.Name == name) is { Name: { } key } field => (key, field.Value),
            _ => null,
        };
    }

    private static TypeRef? WithoutNil(TypeRef? type) => type is NullableTypeRef nullable ? WithoutNil(nullable.InnerType) : type;
}
