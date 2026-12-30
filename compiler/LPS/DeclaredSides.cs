using Nebra.Configuration;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Tells the side what a name stands for runs on: the one its declaration is annotated with, else
/// that of the type or module around it, else the one <c>[sides]</c> gives the file it is declared
/// in. <see cref="SideMarkers"/> marks declarations by the same rule.
/// </summary>
public sealed class DeclaredSides(AnalysisResult result)
{
    /// <summary>
    /// The side of <paramref name="symbol"/>. A variable has none of its own unless it is annotated
    /// or declared for code outside the program.
    /// </summary>
    public Side Of(Symbol symbol)
    {
        if (IsRestricted(symbol.Side)) return symbol.Side;
        if (!result.Snapshot.TryGetDeclaration(symbol.DeclaringNode, out var node)) return Side.All;

        var hasSide = symbol.Kind is SymbolKind.Function or SymbolKind.Class or SymbolKind.Interface or SymbolKind.Enum || node is DeclareVariableDecl or DeclareModuleDecl;
        return hasSide ? Around(node, node.Span.File) : Side.All;
    }

    /// <summary>The side of the class, interface or enum <paramref name="type"/>; every side for any other type.</summary>
    public Side Of(Type type)
    {
        return NameResolver.Definition(type).DeclaredAt is { } name && result.Snapshot.TryGetSymbol(name.Sym, out var symbol) ? Of(symbol) : Side.All;
    }

    /// <summary>The side of the member <paramref name="name"/> that <paramref name="owner"/> declares.</summary>
    public Side OfMember(Type owner, string name)
    {
        var definition = NameResolver.Definition(owner);
        var side = SideMarkers.MemberSide(result, definition, name);
        if (IsRestricted(side)) return side;

        var declaration = MemberDeclaration(definition, name);
        return declaration != null && result.Snapshot.Names.DeclarationOf(definition) is { } node ? Around(node, declaration.Span.File) : Of(definition);
    }

    /// <summary>The side of one function: of an overload it is the one that overload is annotated with.</summary>
    public Side Of(CallSignature function)
    {
        if (function.Symbol != null) return Of(function.Symbol);
        if (function.Owner is not { } owner || function.Declaration is not { } declaration) return Side.All;

        var own = OwnSide(owner, declaration.Name, function.Function);
        return IsRestricted(own) ? own : function.Created != null ? Of(owner) : OfMember(owner, declaration.Name);
    }

    /// <summary>The side of <paramref name="member"/>, which an <c>extend</c> block adds to a type.</summary>
    public Side Of(ExtensionMethodNode member)
    {
        if (IsRestricted(member.Side)) return member.Side;

        var module = member.DeclaringModule == null ? Side.All : BuiltinSide(member.DeclaringModule);
        return IsRestricted(module) ? module : OfFile(member.Name.Span.File);
    }

    private static Side OwnSide(Type owner, string name, FunctionType function)
    {
        var overloads = owner switch
        {
            ClassType classType => new[]
            {
                (classType.ConstructorOverloads, classType.ConstructorSides),
                (classType.MethodOverloads.GetValueOrDefault(name), classType.MethodOverloadSides.GetValueOrDefault(name)),
                (classType.StaticMethodOverloads.GetValueOrDefault(name), classType.StaticMethodOverloadSides.GetValueOrDefault(name)),
            },
            InterfaceType interfaceType => [(interfaceType.MethodOverloads.GetValueOrDefault(name), interfaceType.MethodOverloadSides.GetValueOrDefault(name))],
            _ => [],
        };

        foreach (var (functions, sides) in overloads)
        {
            var index = functions?.IndexOf(function) ?? -1;
            if (index >= 0 && index < sides?.Count) return sides[index];
        }

        return Side.All;
    }

    private static NameRef? MemberDeclaration(Type owner, string name) => owner switch
    {
        ClassType classType => classType.MemberDeclarations.GetValueOrDefault(name),
        InterfaceType interfaceType => interfaceType.MemberDeclarations.GetValueOrDefault(name),
        _ => null,
    };

    /// <summary>The side <paramref name="declaration"/> takes from the module it is declared in, or else from <paramref name="file"/>.</summary>
    private Side Around(Node declaration, string? file)
    {
        var module = result.Snapshot.Nodes.OfType<DeclareModuleDecl>().FirstOrDefault(module => module.Members.Contains(declaration));
        var side = module == null ? Side.All : BuiltinSide(module);
        return IsRestricted(side) ? side : OfFile(file);
    }

    private static Side BuiltinSide(DeclareModuleDecl module) => Compiler.Annotations.BuiltinAnnotations.ExtractSide(module.Annotations);

    private Side OfFile(string? file)
    {
        var config = result.Snapshot.Config;
        return string.IsNullOrEmpty(file) || !Path.IsPathRooted(file) ? Side.All : SidesResolver.ResolveFileSide(config.Sides, file, config.ProjectRoot);
    }

    private static bool IsRestricted(Side side) => side is not (Side.All or Side.None);
}
