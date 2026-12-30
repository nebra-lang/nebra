namespace Nebra.IR;

public sealed partial class TypeTable
{
    private readonly HashSet<(Type Value, Type Place)> _sharedShapes = [];

    /// <summary>
    /// The pairs of types that turned out to describe the same tables while the program was
    /// checked: a table type and what it was accepted for, or what it was derived from. Their
    /// fields of the same name are the same field, which renaming one of them has to know.
    /// </summary>
    public IReadOnlyCollection<(Type Value, Type Place)> SharedShapes => _sharedShapes;

    /// <summary>Records that a table of type <paramref name="value"/> is also described by <paramref name="place"/>.</summary>
    public void NoteSharedShape(Type value, Type place) => _sharedShapes.Add((value, place));
}
