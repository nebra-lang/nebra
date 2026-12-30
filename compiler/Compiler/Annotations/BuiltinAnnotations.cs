using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Annotations;

/// <summary>
/// The annotations the compiler knows itself. They are read by the passes they concern and need no
/// annotation file.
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
    /// generated code: <see cref="Initializer"/> and <see cref="Qualified"/>. On a variable it only
    /// says that it is a <see cref="Constant"/>.
    /// </summary>
    public const string Compiled = "compiled";

    /// <summary>
    /// An argument of <c>@compiled</c> on a class with a <see cref="ClassType.HasInitializer">function
    /// constructing a given instance</see>.
    /// </summary>
    public const string Initializer = "initializer";

    /// <summary>An argument of <c>@compiled</c> on a type that <see cref="Type.SharesName">shares its name</see> with another one of the library.</summary>
    public const string Qualified = "qualified";

    /// <summary>An argument of <c>@compiled</c> on a variable that is declared with <c>&lt;const&gt;</c> or <c>&lt;close&gt;</c>, so importers cannot assign to it.</summary>
    public const string Constant = "constant";

    /// <summary>
    /// The named argument of <c>@compiled</c> on a type that another library keeps to itself and that
    /// is declared here because an export mentions it: the module it belongs to.
    /// </summary>
    public const string Origin = "origin";

    /// <summary>
    /// The named argument of <c>@compiled</c> on a <c>declare module</c> whose Lua returns a value of
    /// its own instead of a table of exports: the member that describes the value.
    /// </summary>
    public const string Returned = "returns";

    /// <summary>
    /// The named argument of <c>@compiled</c> on a class for the names of its <see cref="ClassType.InheritedOverloadNames"/> that the
    /// parameter types do not give, see <see cref="WriteNames"/>.
    /// </summary>
    public const string Inherited = "inherited";

    /// <summary>The named argument of <c>@compiled</c> on a class for the names of its <see cref="ClassType.OverloadPickers"/>, see <see cref="WriteNames"/>.</summary>
    public const string Pickers = "pickers";

    private const string Template = "template";

    private static readonly HashSet<string> Names = new(StringComparer.Ordinal) { Side, OverrideCtor, OverrideInherit, OverrideIs, Reflectable, Compiled };

    public static bool IsBuiltin(string name) => Names.Contains(name);

    private static readonly HashSet<AnnotationTargetKind> Recorded =
    [
        AnnotationTargetKind.Class, AnnotationTargetKind.Interface, AnnotationTargetKind.Enum,
        AnnotationTargetKind.Function, AnnotationTargetKind.LocalFunction, AnnotationTargetKind.Variable,
    ];

    /// <summary>The builtin annotations with fixed targets and parameters.</summary>
    private static readonly Dictionary<string, (HashSet<AnnotationTargetKind> Targets, AnnotationParamSpec[] Parameters)> Signatures = new(StringComparer.Ordinal)
    {
        [OverrideCtor] = ([AnnotationTargetKind.Class], [Text(Template)]),
        [OverrideInherit] = ([AnnotationTargetKind.Class], [Text(Template), Text("index", required: false), Text("newindex", required: false)]),
        [OverrideIs] = ([AnnotationTargetKind.Class, AnnotationTargetKind.Interface], [Text(Template)]),
        [Reflectable] = (Recorded, []),
    };

    private static AnnotationParamSpec Text(string name, bool required = true) => new(name, "string", null, required);

    /// <summary>Reports a builtin annotation written on what it has no meaning for, or with arguments it does not take.</summary>
    public static void Check(DiagnosticsBag diagnostics, Annotation annotation, IAnnotated target)
    {
        if (annotation.Name.Name == Side) CheckSide(diagnostics, annotation);
        if (!Signatures.TryGetValue(annotation.Name.Name, out var signature)) return;

        var kind = AnnotationTargets.KindOf(target);
        if (target is InterfaceDecl { IsContract: true } && annotation.Name.Name == OverrideIs)
            diagnostics.ReportWithHelp(annotation.Span, DiagnosticCode.ErrAnnotationTargetMismatch, "a contract is tested by its fields and their rules", null, annotation.Name.Name, "contracts");
        else if (kind is not { } known || !signature.Targets.Contains(known))
            diagnostics.Report(annotation.Span, DiagnosticCode.ErrAnnotationTargetMismatch, annotation.Name.Name, AnnotationTargets.Describe(kind));
        else if (signature.Parameters.Length > 0 && !ReferenceEquals(target.Annotations.Find(first => first.Name.Name == annotation.Name.Name), annotation))
            diagnostics.ReportWithHelp(annotation.Span, DiagnosticCode.ErrAnnotationArgRepeated, "only one of these annotations can be written on a declaration", null, annotation.Name.Name, Template);
        else
            AnnotationArguments.Read(diagnostics, annotation, signature.Parameters);
    }

    private static void CheckSide(DiagnosticsBag diagnostics, Annotation annotation)
    {
        if (annotation.Args.Count == 0) diagnostics.Report(annotation.Span, DiagnosticCode.ErrAnnotationArgMissing, Side, "client, server or shared");
        foreach (var argument in annotation.Args)
        {
            if (argument.Name != null) diagnostics.ReportWithHelp(argument.Span, DiagnosticCode.ErrAnnotationArgUnknown, "write the side alone, such as '@side(client)'", null, Side, $"argument '{argument.Name}'");
            else if (ExtractNameLiteral(argument.Value) is not { } name)
                diagnostics.Report(argument.Span, DiagnosticCode.ErrAnnotationArgTypeMismatch, Side, "side", "client, server or shared", AnnotationArguments.Describe(argument.Value));
            else if (SideExtensions.ParseSideName(name) == Configuration.Side.None) diagnostics.Report(argument.Span, DiagnosticCode.ErrUnknownSideName, name);
        }
    }

    /// <summary>
    /// The sides <c>@side(client, server, ...)</c> among <paramref name="annotations"/> names, or
    /// <see cref="Configuration.Side.All"/> without one. <see cref="Check"/> reports what names none.
    /// </summary>
    public static Side ExtractSide(List<Annotation> annotations)
    {
        var named = annotations.Where(annotation => annotation.Name.Name == Side)
            .SelectMany(annotation => annotation.Args)
            .Select(argument => SideExtensions.ParseSideName(ExtractNameLiteral(argument.Value) ?? ""))
            .Aggregate(Configuration.Side.None, (sides, side) => sides | side);
        return named == Configuration.Side.None ? Configuration.Side.All : named;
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
    /// <c>new ClassName(args)</c> lowers to Lua at codegen, see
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
        return ExtractText(annotations, OverrideInherit, hook);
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
        var mark = annotations?.FirstOrDefault(annotation => annotation.Name.Name == Compiled);
        return mark?.Args is [{ Name: null, Value: StringLiteralExpr name }, ..] ? name.Value : null;
    }

    /// <summary>The named argument <paramref name="name"/> of <c>@compiled</c>, such as <see cref="Origin"/>, or <c>null</c> without it.</summary>
    public static string? ExtractCompiled(List<Annotation> annotations, string name)
    {
        var argument = annotations.Where(annotation => annotation.Name.Name == Compiled).SelectMany(annotation => annotation.Args).FirstOrDefault(argument => argument.Name == name);
        return argument?.Value is StringLiteralExpr text ? text.Value : null;
    }

    /// <summary>The names of Lua functions by the methods they belong to, as an argument of <c>@compiled</c> holds them: <c>add=add__Item_2, put=put__in_Shelf</c>.</summary>
    public static string WriteNames(IEnumerable<(string Method, string LuaName)> names) => string.Join(", ", names.Select(name => $"{name.Method}={name.LuaName}"));

    /// <summary>What <see cref="WriteNames"/> wrote for the named argument <paramref name="name"/> of <c>@compiled</c>.</summary>
    public static Dictionary<string, string> ReadNames(List<Annotation> annotations, string name) =>
        (ExtractCompiled(annotations, name) ?? "").Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(entry => entry.Split('=')).Where(entry => entry.Length == 2)
            .DistinctBy(entry => entry[0]).ToDictionary(entry => entry[0], entry => entry[1], StringComparer.Ordinal);

    /// <summary>Whether <c>@compiled</c> carries <paramref name="mark"/> behind the namespace.</summary>
    public static bool IsCompiledWith(List<Annotation> annotations, string mark) =>
        annotations.Any(annotation => annotation.Name.Name == Compiled
            && annotation.Args.Skip(1).Any(argument => argument is { Name: null, Value: StringLiteralExpr text } && text.Value == mark));

    private static string? ExtractTemplate(List<Annotation>? annotations, string annotationName)
    {
        return ExtractText(annotations, annotationName, Template);
    }

    /// <summary>The string that the first <c>@</c><paramref name="annotationName"/> gives for <paramref name="parameter"/>, by its name or its place.</summary>
    private static string? ExtractText(List<Annotation>? annotations, string annotationName, string parameter)
    {
        if (annotations?.FirstOrDefault(annotation => annotation.Name.Name == annotationName) is not { } annotation) return null;

        var position = Array.FindIndex(Signatures[annotationName].Parameters, declared => declared.Name == parameter);
        return AnnotationArguments.ValueOf(annotation, parameter, position) is StringLiteralExpr text ? text.Value : null;
    }
}
