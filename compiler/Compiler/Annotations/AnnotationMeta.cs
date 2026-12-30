using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Annotations;

/// <summary>
/// What the <c>annotation</c> table of an annotation file declares: the targets the annotation is
/// written on and the parameters it takes, with every problem in it.
/// </summary>
public sealed class AnnotationMeta
{
    private const string Name = "annotation";
    private const string ApplyName = "apply";

    private readonly List<(TextSpan? Span, string Problem)> _problems = [];

    private AnnotationMeta()
    {
    }

    /// <summary>Without a declared target an annotation is one for functions.</summary>
    public HashSet<AnnotationTargetKind> Targets { get; } = [];

    public List<AnnotationParamSpec> Parameters { get; } = [];

    /// <summary>What is wrong with the declaration and where; without a place when all of it is missing.</summary>
    public IReadOnlyList<(TextSpan? Span, string Problem)> Problems => _problems;

    public static AnnotationMeta Read(List<Stmt> body)
    {
        var meta = new AnnotationMeta();
        var declared = body.OfType<ExportStmt>().Select(export => export.Declaration).OfType<LocalDecl>()
            .FirstOrDefault(local => local.Variables is [{ Name.Name: Name }]);

        if (declared == null) meta._problems.Add((null, "missing `export local annotation = { ... }` declaration"));
        else if (declared.Values is [TableConstructorExpr table]) meta.ReadTable(table);
        else meta._problems.Add((declared.Span, "`annotation` has to be a table written right in its declaration"));

        if (meta.Targets.Count == 0) meta.Targets.Add(AnnotationTargetKind.Function);
        return meta;
    }

    /// <summary>The parameters of the exported <c>apply</c> function, or <c>null</c> without one.</summary>
    public static List<Parameter>? ApplyParameters(List<Stmt> body) => body.OfType<ExportStmt>()
        .Select(export => export.Declaration switch
        {
            FunctionDecl { MethodName: null, NamePath: [{ Name: ApplyName }] } function => function.Parameters,
            LocalFunctionDecl { Name.Name: ApplyName } function => function.Parameters,
            _ => null,
        })
        .FirstOrDefault(parameters => parameters != null);

    private void ReadTable(TableConstructorExpr table)
    {
        CheckEntries(table, "the `annotation` table", ["targets", "target", "params"]);
        foreach (var field in table.Fields)
        {
            switch (AnnotationArguments.NameOf(field))
            {
                case "target" or "targets":
                    ReadTargets(field.Value);
                    break;
                case "params" when field.Value is TableConstructorExpr parameters:
                    foreach (var parameter in parameters.Fields) ReadParameter(parameter);
                    break;
                case "params":
                    Report(field.Value, "`params` has to be a table with an entry for each parameter");
                    break;
            }
        }
    }

    private void ReadTargets(Expr value)
    {
        if (value is not TableConstructorExpr list)
        {
            ReadTarget(value);
            return;
        }

        if (list.Fields.Count == 0) Report(list, "`targets` names no target");
        foreach (var field in list.Fields)
        {
            if (field.Kind == TableFieldKind.Positional) ReadTarget(field.Value);
            else Report(field.Value, "`targets` is a list, its entries have no names");
        }
    }

    private void ReadTarget(Expr value)
    {
        var name = value switch
        {
            StringLiteralExpr text => text.Value,
            DotAccessExpr { Object: NameExpr { Name.Name: "AnnotationTarget" } } member => member.FieldName.Name,
            NameExpr bare => bare.Name.Name,
            _ => null,
        };

        if (name == null) Report(value, "a target is a string such as \"Function\"");
        else if (Enum.GetNames<AnnotationTargetKind>().FirstOrDefault(kind => kind.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known) Targets.Add(Enum.Parse<AnnotationTargetKind>(known));
        else Report(value, $"unknown target '{name}'; the targets are {string.Join(", ", Enum.GetNames<AnnotationTargetKind>())}");
    }

    private void ReadParameter(TableField field)
    {
        if (AnnotationArguments.NameOf(field) is not { } name || field.Value is not TableConstructorExpr declared)
        {
            Report(field.Value, "a parameter is declared as `name = { type = \"string\" }`");
            return;
        }

        if (Parameters.Any(parameter => parameter.Name == name)) Report(field.Value, $"the parameter '{name}' is declared twice");

        CheckEntries(declared, $"the parameter '{name}'", ["type", "default", "required"]);
        var type = ReadType(name, declared);
        var defaultValue = ReadDefault(name, type, declared);
        var required = ReadRequired(name, declared) && ValueOf(declared, "default") == null;
        Parameters.Add(new AnnotationParamSpec(name, type, defaultValue, required) { Span = PlaceOf(field) });
    }

    private string ReadType(string name, TableConstructorExpr declared)
    {
        var value = ValueOf(declared, "type");
        if (value == null) return "any";
        var type = (value as StringLiteralExpr)?.Value.ToLowerInvariant();
        if (type == "bool") return "boolean";
        if (AnnotationArguments.TypeNames.Contains(type)) return type!;

        Report(value, $"the type of the parameter '{name}' has to be one of \"{string.Join("\", \"", AnnotationArguments.TypeNames)}\"");
        return "any";
    }

    private object? ReadDefault(string name, string type, TableConstructorExpr declared)
    {
        if (ValueOf(declared, "default") is not { } value) return null;

        if (!AnnotationArguments.TryFold(value, out var folded)) Report(value, $"the default of the parameter '{name}' has to be a constant literal");
        else if (!AnnotationArguments.Fits(type, folded)) Report(value, $"the default of the parameter '{name}' has to be a {type}, but is a {AnnotationArguments.LuaTypeOf(folded)}");

        return folded;
    }

    private bool ReadRequired(string name, TableConstructorExpr declared)
    {
        if (ValueOf(declared, "required") is not { } value) return true;
        if (value is BoolLiteralExpr required) return required.Value;

        Report(value, $"`required` of the parameter '{name}' has to be true or false");
        return true;
    }

    /// <summary>Reports the entries of <paramref name="table"/> that mean nothing: only those in <paramref name="known"/> do, each once.</summary>
    private void CheckEntries(TableConstructorExpr table, string owner, string[] known)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in table.Fields)
        {
            var name = AnnotationArguments.NameOf(field);
            if (name == null) _problems.Add((PlaceOf(field), $"every entry of {owner} needs one of the names `{string.Join("`, `", known)}`"));
            else if (!known.Contains(name)) _problems.Add((PlaceOf(field), $"{owner} has no entry `{name}`; it takes `{string.Join("`, `", known)}`"));
            else if (!seen.Add(name)) _problems.Add((PlaceOf(field), $"{owner} has the entry `{name}` twice"));
        }
    }

    private static TextSpan PlaceOf(TableField field) => field.Name?.Span ?? field.Key?.Span ?? field.Value.Span;

    private static Expr? ValueOf(TableConstructorExpr table, string name) => table.Fields.FirstOrDefault(field => AnnotationArguments.NameOf(field) == name)?.Value;

    private void Report(Expr value, string problem) => _problems.Add((value.Span, problem));
}
