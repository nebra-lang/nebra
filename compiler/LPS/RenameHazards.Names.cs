using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// The part that finds names the program goes through itself, and those it gives to what a
/// <c>declare</c> describes.
/// </summary>
internal sealed partial class RenameHazards
{
    /// <summary>
    /// A member of the name in a <c>declare</c>, in a program that puts what the <c>declare</c>
    /// describes into <c>_G</c> or <c>package.preload</c> itself. Nothing connects the two.
    /// </summary>
    private string? Implemented()
    {
        if (!_targets.Any(target => target is MemberTarget or PathTarget or UnknownMemberTarget)) return null;
        if (_index.All.FirstOrDefault(occurrence => occurrence.Name == _name && RenamePlanner.IsDeclared(occurrence)) is not { } declared) return null;

        return Nodes<Node>().FirstOrDefault(IsGivenToLua) is { } given
            ? $"{_snapshot.Describe(declared.Span)} declares '{_name}' with 'declare', and {_snapshot.Describe(given.Span)} puts a value there that may be described by it"
            : null;
    }

    /// <summary>Whether <paramref name="node"/> stores a global or a module by its name, as <c>_G["Host"] = host</c> does.</summary>
    private bool IsGivenToLua(Node node)
    {
        return node switch
        {
            AssignStmt assignment => assignment.Targets.Any(target => target is IndexAccessExpr { Object: var table } && IsRegistry(table) || target is DotAccessExpr { Object: var holder } && IsRegistry(holder)),
            FunctionCallExpr { Arguments: [var table, ..] } call => IsRegistry(table) && IsStandard(CalleeOf(call.Callee), "rawset"),
            _ => false,
        };
    }

    private static bool IsRegistry(Expr table)
    {
        return table is NameExpr { Name.Name: "_G" } or DotAccessExpr { Object: NameExpr { Name.Name: "package" }, FieldName.Name: "preload" or "loaded" };
    }

    /// <summary>The enum or module with the name that is given to <c>pairs</c> or another function that goes through the names in it, as it is written there.</summary>
    private string? Listed()
    {
        return (from file in _snapshot.ProjectResults()
            from call in NodeTree.Index(file.Hir).Values.OfType<FunctionCallExpr>()
            where call.Arguments.Count > 0 && CalleeOf(call.Callee) is { } callee && IsStandard(callee, NameReaders)
            where IsNamedIn(file, call.Arguments[0])
            select file.TextAt(call.Arguments[0].Span)).FirstOrDefault();
    }

    private bool IsNamedIn(AnalysisResult file, Expr table)
    {
        if (TypeOf(table.Type) is EnumTableType { Enum: var listed }) return _targets.Contains(new MemberTarget(listed, _name));
        return _snapshot.Names.ModuleBehind(file, table) is { } module && _snapshot.Names.ExportsOf(module).Values.Any(exported => _targets.Contains(_snapshot.Names.TargetOf(_snapshot.Origin(exported))));
    }
}
