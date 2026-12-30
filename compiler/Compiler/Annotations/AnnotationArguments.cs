using System.Collections;
using System.Globalization;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Annotations;

/// <summary>Reads the arguments of an annotation, which are literals and tables of them, against its declared parameters.</summary>
public static class AnnotationArguments
{
    /// <summary>The types a parameter can be declared with.</summary>
    public static readonly string[] TypeNames = ["string", "number", "boolean", "table", "any"];

    /// <summary>
    /// The <c>args</c> table handed to <c>apply</c>, defaults filled in, or <c>null</c> when an
    /// argument is reported.
    /// </summary>
    public static Dictionary<string, object?>? Read(DiagnosticsBag diagnostics, Annotation annotation, IReadOnlyList<AnnotationParamSpec> parameters)
    {
        var name = annotation.Name.Name;
        var values = new Dictionary<string, object?>();
        var position = 0;
        foreach (var argument in annotation.Args)
        {
            var parameter = argument.Name != null ? parameters.FirstOrDefault(candidate => candidate.Name == argument.Name) : parameters.ElementAtOrDefault(position++);
            if (parameter == null)
            {
                ReportUnknown(diagnostics, annotation, argument, parameters.Select(known => known.Name).ToList());
                return null;
            }

            if (values.ContainsKey(parameter.Name))
            {
                diagnostics.Report(argument.Span, DiagnosticCode.ErrAnnotationArgRepeated, name, parameter.Name);
                return null;
            }

            if (argument.Value is MissingExpr) return null;
            if (!TryFold(argument.Value, out var value))
            {
                diagnostics.Report(argument.Span, DiagnosticCode.ErrAnnotationArgNotLiteral, name, parameter.Name);
                return null;
            }

            if (!Fits(parameter.TypeName, value))
            {
                diagnostics.Report(argument.Span, DiagnosticCode.ErrAnnotationArgTypeMismatch, name, parameter.Name, parameter.TypeName, LuaTypeOf(value));
                return null;
            }

            values[parameter.Name] = value;
        }

        foreach (var parameter in parameters)
        {
            if (values.GetValueOrDefault(parameter.Name) != null) continue;
            if (parameter.Required)
            {
                diagnostics.Report(annotation.Span, DiagnosticCode.ErrAnnotationArgMissing, name, parameter.Name);
                return null;
            }

            values[parameter.Name] = parameter.DefaultValue;
        }

        return values;
    }

    /// <summary>Reports an argument that none of the <paramref name="parameters"/> takes.</summary>
    public static void ReportUnknown(DiagnosticsBag diagnostics, Annotation annotation, AnnotationArg argument, IReadOnlyList<string> parameters)
    {
        var refused = argument.Name != null ? $"argument '{argument.Name}'"
            : parameters.Count == 0 ? "arguments"
            : parameters.Count == 1 ? "more than one argument"
            : $"more than {parameters.Count} arguments";
        var help = argument.Name == null ? null
            : parameters.Count == 0 ? "it takes no arguments"
            : $"it takes '{string.Join("', '", parameters)}'";
        diagnostics.ReportWithHelp(argument.Span, DiagnosticCode.ErrAnnotationArgUnknown, help, null, annotation.Name.Name, refused);
    }

    /// <summary>
    /// Reports what gives <paramref name="annotation"/> an argument none of the
    /// <paramref name="parameters"/> takes, or one of them for the second time, and returns whether
    /// there is something of that kind.
    /// </summary>
    public static bool ReportMisplaced(DiagnosticsBag diagnostics, Annotation annotation, IReadOnlyList<string> parameters)
    {
        var given = new HashSet<string>(StringComparer.Ordinal);
        var position = 0;
        foreach (var argument in annotation.Args)
        {
            var parameter = argument.Name ?? parameters.ElementAtOrDefault(position++);
            if (parameter == null || !parameters.Contains(parameter)) ReportUnknown(diagnostics, annotation, argument, parameters);
            else if (!given.Add(parameter)) diagnostics.Report(argument.Span, DiagnosticCode.ErrAnnotationArgRepeated, annotation.Name.Name, parameter);
            else continue;

            return true;
        }

        return false;
    }

    /// <summary>The value given for the parameter <paramref name="name"/>, the one at <paramref name="position"/>, by its name or its place.</summary>
    public static Expr? ValueOf(Annotation annotation, string name, int position) =>
        (annotation.Args.FirstOrDefault(argument => argument.Name == name) ?? annotation.Args.Where(argument => argument.Name == null).ElementAtOrDefault(position))?.Value;

    /// <summary>The name of an entry in a table of literals, written as <c>name = value</c> or <c>["name"] = value</c>.</summary>
    public static string? NameOf(TableField field) => field.Name?.Name ?? (field.Key as StringLiteralExpr)?.Value;

    /// <summary>Whether <paramref name="value"/> may be given for a parameter of the type <paramref name="typeName"/>; <c>nil</c> leaves it out.</summary>
    public static bool Fits(string typeName, object? value) => value == null || typeName == "any" || typeName == LuaTypeOf(value);

    /// <summary>What <c>type</c> returns for a folded <paramref name="value"/>.</summary>
    public static string LuaTypeOf(object? value) => value switch
    {
        null => "nil",
        string or byte[] => "string",
        bool => "boolean",
        long or double => "number",
        _ => "table",
    };

    /// <summary>
    /// The value of a literal, or of a table that is a list of them or has a name for each. A name
    /// is no literal, since nothing it stands for is known while annotations run.
    /// </summary>
    public static bool TryFold(Expr expression, out object? value)
    {
        value = null;
        switch (expression)
        {
            case NilLiteralExpr:
                return true;
            case ParenExpr parenthesized:
                return TryFold(parenthesized.Inner, out value);
            case TableConstructorExpr table:
                value = FoldTable(table);
                return value != null;
        }

        if (LiteralValue.Of(expression) is not { } literal) return false;

        value = literal.Kind switch
        {
            LiteralKind.String => LuaString.ToLua(literal.StringValue),
            LiteralKind.Boolean => literal.Text == "true",
            _ when !IsFloat(expression) && long.TryParse(literal.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) => whole,
            _ => double.Parse(literal.Text, CultureInfo.InvariantCulture),
        };
        return true;
    }

    /// <summary>What an argument is, for a message about a wrong one.</summary>
    public static string Describe(Expr expression) => TryFold(expression, out var value) ? LuaTypeOf(value) : "an expression";

    private static bool IsFloat(Expr number) => number switch
    {
        UnaryExpr sign => IsFloat(sign.Operand),
        ParenExpr parenthesized => IsFloat(parenthesized.Inner),
        NumberLiteralExpr literal => literal.Kind is NumberKind.Float or NumberKind.HexFloat,
        _ => false,
    };

    private static object? FoldTable(TableConstructorExpr table)
    {
        var names = table.Fields.Select(NameOf).ToList();
        var values = new List<object?>();
        foreach (var field in table.Fields)
        {
            if (!TryFold(field.Value, out var value)) return null;
            values.Add(value);
        }

        if (table.Fields.All(field => field.Kind == TableFieldKind.Positional)) return values;
        if (names.Contains(null)) return null;

        var entries = new Dictionary<string, object?>();
        for (var index = 0; index < values.Count; index++) entries[names[index]!] = values[index];
        return entries;
    }
}
