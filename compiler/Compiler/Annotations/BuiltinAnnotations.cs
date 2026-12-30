using Nebra.Configuration;
using Nebra.IR;

namespace Nebra.Compiler.Annotations;

/// <summary>
/// Built-in compiler annotations that bypass the user-script
/// <see cref="AnnotationRegistry"/> pipeline. These are recognised by name
/// and consumed directly by specific compiler passes — they do not require
/// an annotation definition file and are not invoked at runtime.
/// </summary>
public static class BuiltinAnnotations
{
    public const string Side = "side";
    public const string OverrideCtor = "overrideCtor";
    public const string OverrideInherit = "overrideInherit";
    public const string OverrideIs = "overrideIs";

    /// <summary>
    /// Marks a declaration for inclusion under <c>[reflection] mode = "annotated"</c>. Read
    /// directly by the reflection emitter, so it is a builtin like the others: it needs no
    /// definition file, and it has to survive the annotation pass to still be there when the
    /// emitter looks.
    /// </summary>
    public const string Reflectable = "reflectable";

    /// <summary>
    /// Written into generated declarations: Nebra compiled the Lua of the class, interface or enum,
    /// so code using it is compiled the way it is beside its source. On a method of an interface it
    /// names the export holding the default implementation. Further arguments tell more about the
    /// generated code: <see cref="Initializer"/> and <see cref="Qualified"/>.
    /// </summary>
    public const string Compiled = "compiled";

    /// <summary>
    /// An argument of <c>@compiled</c> on a class with a <see cref="ClassType.HasInitializer">function
    /// constructing a given instance</see>.
    /// </summary>
    public const string Initializer = "initializer";

    /// <summary>An argument of <c>@compiled</c> on a type that <see cref="Type.SharesName">shares its name</see> with another one of the library.</summary>
    public const string Qualified = "qualified";

    private static readonly HashSet<string> Names = new(StringComparer.Ordinal) { Side, OverrideCtor, OverrideInherit, OverrideIs, Reflectable, Compiled };

    public static bool IsBuiltin(string name) => Names.Contains(name);

    /// <summary>
    /// Filters the given annotation list down to the subset of builtin
    /// annotations. Used by <see cref="Passes.ApplyAnnotationsPass"/> to
    /// preserve builtin annotations on the decl after user-script
    /// annotations have been processed and cleared.
    /// </summary>
    public static List<Annotation> KeepBuiltins(List<Annotation> annotations)
    {
        if (annotations.Count == 0) return annotations;
        var kept = new List<Annotation>();
        foreach (var ann in annotations)
            if (IsBuiltin(ann.Name.Name)) kept.Add(ann);
        return kept;
    }

    /// <summary>
    /// Extracts the <see cref="Side"/> mask from <c>@side(client, server, ...)</c>
    /// annotations on a decl. Returns <see cref="Configuration.Side.All"/>
    /// when no <c>@side</c> annotation is present (the unannotated default —
    /// "available everywhere"). Diagnostics for unknown side names are
    /// emitted by the caller via the <paramref name="onUnknownName"/> hook so
    /// this helper stays free of <see cref="Diagnostics.DiagnosticsBag"/>
    /// dependencies.
    /// </summary>
    public static Side ExtractSide(List<Annotation> annotations, Action<Annotation, string>? onUnknownName = null)
    {
        if (annotations == null || annotations.Count == 0) return Configuration.Side.All;
        var found = Configuration.Side.None;
        var anyFound = false;
        foreach (var ann in annotations)
        {
            if (ann.Name.Name != Side) continue;
            anyFound = true;

            if (ann.Args.Count == 0)
            {
                onUnknownName?.Invoke(ann, "");
                continue;
            }

            foreach (var arg in ann.Args)
            {
                var name = ExtractNameLiteral(arg.Value);
                if (name == null)
                {
                    onUnknownName?.Invoke(ann, "<non-literal>");
                    continue;
                }

                var parsed = SideExtensions.ParseSideName(name);
                if (parsed == Configuration.Side.None)
                {
                    onUnknownName?.Invoke(ann, name);
                    continue;
                }

                found |= parsed;
            }
        }

        if (!anyFound) return Configuration.Side.All;
        return found == Configuration.Side.None ? Configuration.Side.All : found;
    }

    private static string? ExtractNameLiteral(Expr expr) => expr switch
    {
        NameExpr ne => ne.Name.Name,
        StringLiteralExpr s => s.Value,
        DotAccessExpr { Object: NameExpr } dot => dot.FieldName.Name,
        _ => null,
    };

    /// <summary>
    /// Extracts the format-string template from <c>@overrideCtor("...")</c> on
    /// a class declaration. Returns null when the annotation is absent or its
    /// argument is not a string literal. The template controls how
    /// <c>new ClassName(args)</c> lowers to Lua at codegen — see
    /// <see cref="Passes.CodegenPass"/> for the substitution rules:
    /// <list type="bullet">
    ///   <item><description><c>$class</c> → the resolved class name in Lua.</description></item>
    ///   <item><description><c>$args</c> → the comma-separated rendered arguments.</description></item>
    /// </list>
    /// </summary>
    public static string? ExtractOverrideCtor(List<Annotation>? annotations)
    {
        return ExtractTemplate(annotations, OverrideCtor);
    }

    /// <summary>
    /// Extracts the template from <c>@overrideInherit("...")</c> on a class declaration, or null
    /// when the annotation is absent or its argument is not a string literal. The template is the
    /// Lua expression creating the table of a class extending this one:
    /// <list type="bullet">
    ///   <item><description><c>$base</c> → the resolved name of the class being extended.</description></item>
    ///   <item><description><c>$name</c> → the name of the new class as a quoted string.</description></item>
    /// </list>
    /// </summary>
    public static string? ExtractOverrideInherit(List<Annotation>? annotations)
    {
        return ExtractTemplate(annotations, OverrideInherit);
    }

    /// <summary>
    /// Extracts the named argument <paramref name="hook"/> of <c>@overrideInherit</c>: the method
    /// the host calls on an instance for an operator, such as <c>index = "index"</c>.
    /// </summary>
    public static string? ExtractInheritHook(List<Annotation>? annotations, string hook)
    {
        if (annotations == null) return null;

        var inherit = annotations.FirstOrDefault(annotation => annotation.Name.Name == OverrideInherit);
        var argument = inherit?.Args.FirstOrDefault(candidate => candidate.Name == hook);
        return argument?.Value is StringLiteralExpr literal ? literal.Value : null;
    }

    /// <summary>
    /// Extracts the template from <c>@overrideIs("...")</c> on a class declaration, or null when
    /// the annotation is absent or its argument is not a string literal. The template is the Lua
    /// condition testing a value against the class and the classes extending it:
    /// <list type="bullet">
    ///   <item><description><c>$value</c> → the value being tested.</description></item>
    ///   <item><description><c>$class</c> → the resolved name of the class tested against.</description></item>
    /// </list>
    /// </summary>
    public static string? ExtractOverrideIs(List<Annotation>? annotations)
    {
        return ExtractTemplate(annotations, OverrideIs);
    }

    /// <summary>
    /// The argument of <c>@compiled("...")</c>, the namespace the library's own build registers the
    /// declaration under for reflection, or <c>null</c> without the annotation.
    /// </summary>
    public static string? ExtractCompiled(List<Annotation>? annotations)
    {
        return ExtractTemplate(annotations, Compiled);
    }

    /// <summary>Whether <c>@compiled</c> carries <paramref name="mark"/> behind the namespace.</summary>
    public static bool IsCompiledWith(List<Annotation> annotations, string mark) =>
        annotations.Any(annotation => annotation.Name.Name == Compiled
            && annotation.Args.Skip(1).Any(argument => argument.Value is StringLiteralExpr text && text.Value == mark));

    private static string? ExtractTemplate(List<Annotation>? annotations, string annotationName)
    {
        if (annotations == null || annotations.Count == 0) return null;
        foreach (var ann in annotations)
        {
            if (ann.Name.Name != annotationName) continue;
            if (ann.Args.Count == 0) continue;
            if (ann.Args[0].Value is StringLiteralExpr sl) return sl.Value;
        }
        return null;
    }
}
