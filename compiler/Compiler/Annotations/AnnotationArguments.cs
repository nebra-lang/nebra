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
                diagnostics.Report(argument.Span, DiagnosticCode.ErrAnnotationArgUnknown, name, argument.Name ?? $"<positional #{position}>");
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

    private static string? NameOf(TableField field) => field.Name?.Name ?? (field.Key as StringLiteralExpr)?.Value;
}
