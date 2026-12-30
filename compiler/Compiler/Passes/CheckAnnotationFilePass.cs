using Nebra.Compiler.Annotations;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Checks an annotation definition file the way the annotation loader reads it, with every
/// problem placed where it is written: annotations inside the file, an <c>annotation</c> table
/// the loader cannot read, a missing <c>apply</c> function. Gives the <c>args</c> parameter of
/// <c>apply</c> the shape the table's <c>params</c> declare, so its fields are checked and
/// completed. Runs only for annotation files.
/// </summary>
public sealed class CheckAnnotationFilePass() : Pass(PassName, PassScope.PerFile, noErrors: false, ResolveLibsPass.PassName)
{
    public const string PassName = "CheckAnnotationFile";

    public override bool Run(PassContext context)
    {
        if (!context.Config.AnnotationFile || context.File == null || context.File.IsDeclarationFile) return true;

        var body = context.File.Hir.Body;
        var name = Path.GetFileNameWithoutExtension(context.File.Filename ?? "");
        var fileStart = new TextSpan(context.File.Filename, 1, 1, 1, 1);

        if (context.File.Content.Contains('@'))
        {
            foreach (var annotation in AnnotationTargets.In(context.File.Hir).SelectMany(target => target.Annotations))
                context.Diag.Report(annotation.Span, DiagnosticCode.ErrAnnotationInAnnotationFile, annotation.Name.Name);
        }

        if (!ResolveAnnotationsPass.LooksLikeAnnotationSource(context.File.Content)) return true;

        var meta = AnnotationMeta.Read(body);
        foreach (var (span, problem) in meta.Problems) context.Diag.Report(span ?? fileStart, DiagnosticCode.ErrAnnotationMetaInvalid, name, problem);

        var parameters = AnnotationMeta.ApplyParameters(body);
        if (parameters == null) context.Diag.Report(fileStart, DiagnosticCode.ErrAnnotationMissingApply, name);
        else TypeArguments(context, parameters, meta.Parameters);

        return true;
    }

    /// <summary>
    /// Annotates the second parameter of <c>apply</c>, when it has no type of its own, with a
    /// table type holding one field per declared parameter, written where <c>params</c> declares it;
    /// one that is optional and has no default may be nil.
    /// </summary>
    private static void TypeArguments(PassContext context, List<Parameter> apply, List<AnnotationParamSpec> parameters)
    {
        if (apply is not { Count: >= 2 } || apply[1].TypeAnnotation != null || apply[1].IsVararg) return;

        var original = apply[1];
        var span = original.Span;
        var fields = parameters
            .DistinctBy(parameter => parameter.Name)
            .Select(parameter => new StructTypeField(new NameRef(parameter.Name, parameter.Span ?? span), FieldType(context, parameter, span), false, parameter.Span ?? span))
            .ToList();

        apply[1] = new Parameter(original.ID, original.Name, new StructTypeRef(context.NodeAlloc.Next(), span, fields), false, original.DefaultValue, span);
    }

    private static TypeRef FieldType(PassContext context, AnnotationParamSpec parameter, TextSpan span)
    {
        var type = parameter.TypeName switch
        {
            "string" => new PrimitiveTypeRef(context.NodeAlloc.Next(), span, TypeKind.PrimitiveString),
            "number" => new PrimitiveTypeRef(context.NodeAlloc.Next(), span, TypeKind.PrimitiveNumber),
            "boolean" => new PrimitiveTypeRef(context.NodeAlloc.Next(), span, TypeKind.PrimitiveBool),
            _ => new PrimitiveTypeRef(context.NodeAlloc.Next(), span, TypeKind.PrimitiveAny),
        };

        var mayBeNil = !parameter.Required && parameter.DefaultValue == null && type.Kind != TypeKind.PrimitiveAny;
        return mayBeNil ? new NullableTypeRef(context.NodeAlloc.Next(), span, type) : type;
    }
}
