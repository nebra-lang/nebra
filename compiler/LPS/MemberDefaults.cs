using Nebra.Compiler;
using Nebra.Compiler.Passes;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// Writes the default values of a method again for a class that implements it in another place. A
/// value that needs something the class does not see becomes <c>nil</c>: a call may leave the
/// argument out all the same, and what it stands for then is left to write.
/// </summary>
internal sealed class MemberDefaults(AnalysisResult result, ClassDecl declaration)
{
    /// <summary>A default value to write: its source, and the names of other files it uses with the file declaring each.</summary>
    public readonly record struct Written(string Source, IReadOnlyList<(string Name, string File)> Names);

    private static readonly Written Nil = new("nil", []);

    /// <summary>
    /// The default value of <paramref name="parameter"/>, one of <paramref name="declared"/>. With
    /// <paramref name="onlyLiterals"/> everything that names something becomes <c>nil</c>.
    /// </summary>
    public Written Of(Parameter parameter, IReadOnlyList<Parameter> declared, bool onlyLiterals)
    {
        var value = parameter.DefaultValue!;
        if (value.Span.File is not { } file || result.Snapshot.GetResult(file) is not { } source) return Nil;

        var text = SourceText.Slice(source.SourceText, value.Span);
        if (text.Length == 0) return Nil;
        if (InferTypesPass.IsSelfContainedDefault(value)) return new Written(text, []);

        return !onlyLiterals && NamesToImport(value, declared) is { } names ? new Written(text, names) : Nil;
    }

    /// <summary>The names in <paramref name="value"/> the class has to import, or null when one means something else there.</summary>
    private List<(string Name, string File)>? NamesToImport(Expr value, IReadOnlyList<Parameter> declared)
    {
        var imports = new List<(string Name, string File)>();
        var nodes = NodeTree.Index(value);
        foreach (var name in NamesIn(nodes.Values))
        {
            var meant = result.Snapshot.Origin(name.Sym);
            if (declared.Any(parameter => parameter.Name.Name == name.Name)) continue;
            if (result.Snapshot.TryGetSymbol(meant, out var symbol) && nodes.ContainsKey(symbol.DeclaringNode)) continue;

            if (result.Scopes.LookupAt(declaration.ID, name.Name, result.Syms) is [var visible, ..])
            {
                if (result.Snapshot.Origin(visible) != meant) return null;
            }
            else if (result.Snapshot.FileDeclaring(meant) is { } file && !SourcePaths.Comparer.Equals(file, result.FilePath)) imports.Add((name.Name, file));
            else return null;
        }

        return imports.Distinct().ToList();
    }

    private static IEnumerable<NameRef> NamesIn(IEnumerable<Node> nodes)
    {
        return nodes.Select(node => node switch
        {
            NameExpr name => name.Name,
            NewExpr creation => creation.ClassName,
            _ => null,
        }).OfType<NameRef>();
    }
}
