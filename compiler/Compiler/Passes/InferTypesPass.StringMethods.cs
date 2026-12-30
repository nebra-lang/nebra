using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Makes the functions of the global <c>string</c> the methods of every string, as the metatable
    /// of strings does in Lua: <c>name:upper()</c> is <c>string.upper(name)</c>.
    /// </summary>
    private static void ConnectStringLibrary(PassContext context)
    {
        var library = context.Pkgs
            .SelectMany(package => package.Files)
            .SelectMany(file => file.Hir.Body)
            .OfType<DeclareVariableDecl>()
            .FirstOrDefault(declaration => declaration.Name.Name == "string");
        if (library != null && context.Types.GetByID(library.TypeAnnotation.ResolvedType, out var type))
            context.Types.PrimString.MethodLibrary = type;
    }

    /// <summary>
    /// The function of the library of <paramref name="type"/> called <paramref name="name"/>, which
    /// its values have as a method; <c>null</c> without one.
    /// </summary>
    private static FunctionType? LibraryMethodOf(Type type, string name) =>
        Type.LibraryMethodsOf(type).FirstOrDefault(method => method.Key == name).Value;

    /// <summary>What every name gives on a value of <paramref name="type"/> whose library does not say what it holds, as after <c>declare string: any</c>.</summary>
    private static Type? OpenLibraryMember(PassContext pc, Type type) => Type.MethodLibraryOf(type) switch
    {
        { Kind: TypeKind.PrimitiveAny } library => library,
        TableMapType { KeyType.Kind: TypeKind.PrimitiveString or TypeKind.PrimitiveAny } library => library.ValueType,
        _ => null,
    };
}
