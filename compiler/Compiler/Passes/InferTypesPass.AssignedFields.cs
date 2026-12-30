using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The fields a file gives to tables after it created them, as <c>function config.load()</c> and
    /// <c>config.path = "x"</c> do, by the table and the name of the field.
    /// </summary>
    private sealed class FieldAssignments
    {
        private readonly Dictionary<AccessPath, Dictionary<string, List<(NameRef Name, Node Source)>>> _fields = [];
        private readonly Dictionary<SymID, AccessPath> _receivers = [];
        private readonly HashSet<AccessPath> _objects = [];

        public FieldAssignments(PackageContext package, IRScript script)
        {
            foreach (var statement in script.Body) Collect(package, statement);
        }

        /// <summary>The fields given to <paramref name="table"/>, each with the functions and assignments that do.</summary>
        public IReadOnlyDictionary<string, List<(NameRef Name, Node Source)>> Of(AccessPath table) =>
            _fields.GetValueOrDefault(Resolve(table)) ?? [];

        /// <summary>Whether <c>setmetatable</c> gives <paramref name="table"/> a metatable, through which it may have any field and operator.</summary>
        public bool HasMetatable(AccessPath table) => _objects.Contains(Resolve(table));

        /// <summary><paramref name="place"/> with the <c>self</c> of a method as the table it is declared on.</summary>
        public AccessPath Resolve(AccessPath place) => place switch
        {
            SymPath variable => _receivers.GetValueOrDefault(variable.Sym) ?? place,
            FieldPath field => new FieldPath(Resolve(field.Base), field.Field),
            _ => place,
        };

        private void Collect(PackageContext package, Node node)
        {
            switch (node)
            {
                case FunctionDecl { NamePath: [var variable, ..] } function when function.NamePath.Count > 1 || function.MethodName != null:
                    var names = function.MethodName != null ? function.NamePath.Append(function.MethodName).ToList() : function.NamePath;
                    var table = names.Skip(1).SkipLast(1).Aggregate((AccessPath)new SymPath(variable.Sym), (path, name) => new FieldPath(path, name.Name));
                    if (function.MethodName != null && package.Scopes.EnclosingScope(function.ID, out var scope) && package.Scopes.LookupOnlyCurrent(scope, "self", out var self))
                        _receivers[self] = Resolve(table);
                    Add(table, names[^1], function);
                    break;
                case AssignStmt assignment:
                    foreach (var target in assignment.Targets)
                    {
                        if (GetAccessPath(target) is FieldPath field)
                            Add(field.Base, target is DotAccessExpr access ? access.FieldName : new NameRef(field.Field, target.Span), assignment);
                    }

                    break;
                case FunctionCallExpr { Callee: NameExpr { Name: { Name: "setmetatable" } function }, Arguments: [var changed, ..] }
                    when package.Syms.GetByID(function.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.External) && GetAccessPath(changed) is { } path:
                    _objects.Add(Resolve(path));
                    break;
            }

            foreach (var child in NodeTree.Children(node)) Collect(package, child);
        }

        private void Add(AccessPath table, NameRef name, Node source)
        {
            table = Resolve(table);
            if (!_fields.TryGetValue(table, out var fields)) _fields[table] = fields = [];
            if (!fields.TryGetValue(name.Name, out var sources)) fields[name.Name] = sources = [];
            sources.Add((name, source));
        }
    }

    private readonly Dictionary<IRScript, FieldAssignments> _fieldAssignments = new(ReferenceEqualityComparer.Instance);

    /// <summary>The fields a file adds to the type of a table, which one single place gives its value.</summary>
    private readonly HashSet<AccessPath> _addedFields = [];

    private FieldAssignments? AssignmentsOf(PassContext pc)
    {
        if (pc.File is not { } file) return null;
        if (!_fieldAssignments.TryGetValue(file.Hir, out var assignments)) _fieldAssignments[file.Hir] = assignments = new FieldAssignments(pc.Pkg!, file.Hir);
        return assignments;
    }

    /// <summary>
    /// The type of the table <paramref name="value"/> creates in <paramref name="place"/>, which has
    /// no type of its own: the fields written in it and those the file gives to it further down, as
    /// Lua code builds its modules and objects. One that gets a metatable may be anything.
    /// </summary>
    private TypID WithAssignedFields(PassContext pc, AccessPath place, Expr value, TypID type)
    {
        if (Unparen(value) is not TableConstructorExpr table || AssignmentsOf(pc) is not { } assignments) return type;

        place = assignments.Resolve(place);
        if (assignments.HasMetatable(place)) return pc.Types.PrimAny.ID;
        if (GetType(pc, type) is not StructType { Fields.Count: > 0 } structure) return type;

        var written = table.Fields.Where(field => TableFieldName(field) != null).GroupBy(field => TableFieldName(field)!).ToDictionary(group => group.Key, group => group.Last().Value);
        var fields = structure.Fields.Select(field => written.TryGetValue(field.Name.Name, out var inner)
            ? new StructType.Field(field.Name, GetType(pc, WithAssignedFields(pc, new FieldPath(place, field.Name.Name), inner, field.Type.ID)), field.IsMeta)
            : field).ToList();

        foreach (var (name, sources) in assignments.Of(place))
        {
            if (fields.Any(field => field.Name.Name == name)) continue;
            if (sources.Count == 1) _addedFields.Add(new FieldPath(place, name));
            fields.Add(new StructType.Field(sources[0].Name, sources is [(_, FunctionDecl function)] ? DeclaredSignature(pc, function) : pc.Types.PrimAny));
        }

        return pc.Types.StructOf(fields);
    }

    /// <summary>What the annotations of <paramref name="function"/> tell before its body is checked: its signature, or nothing where the result has no type.</summary>
    private Type DeclaredSignature(PassContext pc, FunctionDecl function)
    {
        if (function.ReturnType is not { } result || result.ResolvedType == TypID.Invalid) return pc.Types.PrimAny;

        return TypeParameters(pc, function.Parameters).Returning(pc, GetType(pc, result.ResolvedType), function.IsAsync, BuildPredicate(pc, result, function.Parameters),
            function.MethodName != null ? pc.Types.PrimAny : null);
    }

    /// <summary>
    /// Gives a field a file adds to a table the type of its value, once that is known. One that is
    /// assigned in several places may hold any of them and stays untyped.
    /// </summary>
    private void TypeAddedField(PassContext pc, AccessPath? target, Expr? value, TypID type)
    {
        if (target is not FieldPath field || _addedFields.Count == 0 || AssignmentsOf(pc) is not { } assignments) return;

        var place = (FieldPath)assignments.Resolve(field);
        if (type == TypID.Invalid || type == pc.Types.PrimNil.ID || !_addedFields.Remove(place)) return;

        type = WithoutLiterals(pc, type);
        ReplaceField(pc, place, value == null ? type : WithAssignedFields(pc, place, value, type));
    }

    /// <summary>
    /// The type of a field a table with an <c>__index</c> does not have itself, as such a table is
    /// the metatable of objects that have further ones. <c>null</c> for a table without it.
    /// </summary>
    private static TypID? FieldBehindIndex(PassContext pc, StructType table) => table.Fields.Find(field => field.Name.Name == "__index") switch
    {
        null => null,
        { IsMeta: true, Type: FunctionType lookup } => lookup.ReturnType.ID,
        _ => pc.Types.PrimAny.ID,
    };

    private void ReplaceField(PassContext pc, FieldPath place, TypID type)
    {
        var table = Knowing(_narrowed.Clear(), () => ResolveAccessPathType(pc, place.Base));
        if (GetType(pc, table) is not StructType structure) return;

        var fields = structure.Fields.Select(field => field.Name.Name == place.Field ? new StructType.Field(field.Name, GetType(pc, type), field.IsMeta) : field);
        var changed = pc.Types.StructOf(fields.ToList());
        if (place.Base is SymPath variable) pc.Pkg!.Syms.SetType(variable.Sym, changed);
        else if (place.Base is FieldPath owner) ReplaceField(pc, owner, changed);
    }

    /// <summary>The place <c>function a.b.c()</c> puts the function in; <c>null</c> for one that is no field.</summary>
    private static AccessPath? FieldOf(FunctionDecl function)
    {
        if (function.NamePath.Count < 2 && function.MethodName == null) return null;

        var names = function.NamePath.Skip(1).Concat(function.MethodName != null ? [function.MethodName] : []);
        return names.Aggregate((AccessPath)new SymPath(function.NamePath[0].Sym), (path, name) => new FieldPath(path, name.Name));
    }
}
