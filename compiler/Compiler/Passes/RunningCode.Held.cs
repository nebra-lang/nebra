using Nebra.IR;

namespace Nebra.Compiler.Passes;

internal sealed partial class RunningCode
{
    /// <summary>A place of a table, or the variable <paramref name="Variable"/> itself when <paramref name="Path"/> is empty.</summary>
    private readonly record struct Place(SymID Variable, string Path)
    {
        public Place At(string field) => this with { Path = $"{Path}.{field}" };

        /// <summary>The tables around the place, up to the variable.</summary>
        public IEnumerable<Place> Around()
        {
            for (var end = Path.LastIndexOf('.'); end >= 0; end = end == 0 ? -1 : Path.LastIndexOf('.', end - 1)) yield return this with { Path = Path[..end] };
        }
    }

    /// <summary>The field of a place whose key is only known at runtime.</summary>
    private const string AnyField = "?";

    private readonly Dictionary<object, int> _heldSince = [];

    /// <summary>The table a <c>function table:method()</c> gets as <c>self</c>, while its body is read.</summary>
    private Place? _self;

    /// <summary>
    /// Records the functions the block keeps in a variable or a table. Only one that nothing else of the block is
    /// assigned over is known to be the one a call runs.
    /// </summary>
    private void AddHeldFunctions(List<Stmt> statements)
    {
        var held = new List<(Place Place, FunctionParts Function, bool IsAsync, Place? Self, int Index, bool IsAssigned)>();
        for (var index = 0; index < statements.Count; index++)
        {
            switch (statements[index])
            {
                case FunctionDecl function when function.NamePath.Count > 1 || function.MethodName != null:
                    held.Add((PlaceOf(function), NodeTree.FunctionsOf(function).First(), function.IsAsync, function.MethodName == null ? null : TableOf(function), index, true));
                    break;
                case LocalDecl local:
                    foreach (var (variable, value) in local.Variables.Zip(local.Values)) AddValue(new Place(variable.Name.Sym, ""), value, index, false);
                    break;
                case AssignStmt assignment:
                    foreach (var (target, value) in assignment.Targets.Zip(assignment.Values))
                    {
                        if (PlaceOf(target) is { } place) AddValue(place, value, index, true);
                    }
                    break;
            }
        }

        if (held.Count == 0) return;

        var assigned = statements.SelectMany(AssignedPlaces).GroupBy(place => place).ToDictionary(places => places.Key, places => places.Count());
        foreach (var (place, function, isAsync, self, index, isAssigned) in held)
        {
            if (assigned.GetValueOrDefault(place) > (isAssigned ? 1 : 0)) continue;
            if (place.Around().Any(table => assigned.ContainsKey(table) || assigned.ContainsKey(table.At(AnyField)))) continue;

            object body = place.Path == "" ? place.Variable : place;
            if (!_bodies.ContainsKey(body)) _heldSince[body] = index;
            _self = self;
            Add(body, function, isAsync);
            _self = null;
        }

        void AddValue(Place place, Expr value, int index, bool isAssigned)
        {
            switch (Unwrap(value))
            {
                case FunctionDefExpr function:
                    held.Add((place, NodeTree.FunctionsOf(function).First(), function.IsAsync, null, index, isAssigned));
                    break;
                case TableConstructorExpr table:
                    foreach (var field in table.Fields)
                    {
                        if ((field.Name?.Name ?? (field.Key as StringLiteralExpr)?.Value) is { } name) AddValue(place.At(name), field.Value, index, isAssigned);
                    }
                    break;
            }
        }
    }

    private static IEnumerable<Place> AssignedPlaces(Node node)
    {
        var own = node switch
        {
            FunctionDecl function => [PlaceOf(function)],
            AssignStmt assignment => assignment.Targets.Select(AssignedPlace).OfType<Place>(),
            _ => [],
        };
        return own.Concat(NodeTree.Children(node).SelectMany(AssignedPlaces));
    }

    private static Place? AssignedPlace(Expr target) =>
        target is IndexAccessExpr { Index: not StringLiteralExpr } access ? PlaceOf(access.Object, null)?.At(AnyField) : PlaceOf(target, null);

    private static Place PlaceOf(FunctionDecl function) =>
        function.MethodName is { } method ? TableOf(function).At(method.Name) : TableOf(function);

    private static Place TableOf(FunctionDecl function) =>
        function.NamePath.Skip(1).Aggregate(new Place(function.NamePath[0].Sym, ""), (table, field) => table.At(field.Name));

    private Place? PlaceOf(Expr expression) => PlaceOf(expression, _self);

    private static Place? PlaceOf(Expr expression, Place? self) => Unwrap(expression) switch
    {
        NameExpr { Name.Name: "self" } when self != null => self,
        NameExpr { Name.Sym: var symbol } when symbol != SymID.Invalid => new Place(symbol, ""),
        DotAccessExpr { Extension: null } access => PlaceOf(access.Object, self)?.At(access.FieldName.Name),
        IndexAccessExpr { Extension: null, Index: StringLiteralExpr key } access => PlaceOf(access.Object, self)?.At(key.Value),
        _ => null,
    };

    /// <summary>The function a call of <paramref name="name"/> on <paramref name="table"/> runs, if it stands in a table.</summary>
    private IEnumerable<Reference> HeldBy(Expr table, NameRef name) =>
        PlaceOf(table) is { } place ? [new Reference(new Call(place.At(name.Name)), name.Name, name.Span)] : [];
}
