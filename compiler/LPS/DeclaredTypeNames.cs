using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Names the types a snapshot declares so that the names mean the same in another snapshot: the ids
/// of a type depend on what else is compiled, and the place of one declared in a block moves with
/// every edit above it.
/// </summary>
internal sealed class DeclaredTypeNames(TypeTable types)
{
    private Dictionary<TypID, int>? _positions;

    /// <summary>The name of the type <paramref name="id"/>, the same for the same declaration in every snapshot.</summary>
    public string Of(TypID id)
    {
        return types.GetByID(id, out var type) ? Of(NameResolver.Definition(type)) : "";
    }

    private string Of(Type type)
    {
        if (NameAndOrigin(type) is not var (name, origin)) return type.Key.Value;
        if (origin == null) return name;
        return PlaceOf(type) == origin ? $"{name}@{type.DeclaredAt!.Span.File}#{Positions[type.ID]}" : $"{name}@{origin}";
    }

    private static (string Name, string? Origin)? NameAndOrigin(Type type) => type switch
    {
        ClassType declared => (declared.Name, declared.Origin),
        InterfaceType declared => (declared.Name, declared.Origin),
        EnumType declared => (declared.Name, declared.Origin),
        _ => null
    };

    private static string? PlaceOf(Type type)
    {
        return type.DeclaredAt is { Span: var span } ? $"{span.File}:{span.StartLn}:{span.StartCol}" : null;
    }

    /// <summary>Which one of its name each type declared in a block is, counted through its file.</summary>
    private Dictionary<TypID, int> Positions => _positions ??= types.All
        .Where(type => NameAndOrigin(type) is { Origin: { } origin } && PlaceOf(type) == origin)
        .Select(NameResolver.Definition)
        .Distinct()
        .GroupBy(type => (type.DeclaredAt!.Name, type.DeclaredAt.Span.File))
        .SelectMany(group => group.OrderBy(type => type.DeclaredAt!.Span.StartLn).ThenBy(type => type.DeclaredAt!.Span.StartCol).Index())
        .ToDictionary(entry => entry.Item.ID, entry => entry.Index);
}
