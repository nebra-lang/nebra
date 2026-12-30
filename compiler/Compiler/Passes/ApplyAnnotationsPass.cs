using Nebra.Compiler.Annotations;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Runs the compile-time annotations of a file and replaces their targets with what they return.
/// Runs before <see cref="BindDeclarePass"/>, so the code an annotation produces goes through the
/// rest of the pipeline as if it had been written by hand.
/// </summary>
public sealed class ApplyAnnotationsPass()
    : Pass(PassName, PassScope.PerFile, noErrors: false, ResolveAnnotationsPass.PassName)
{
    public const string PassName = "ApplyAnnotations";

    /// <summary>
    /// A file is walked even when the project defines no annotations: one that is neither builtin
    /// nor defined is a typo that would otherwise do nothing at all. That goes for the declaration
    /// files of the project as well, while those of packages concern their authors. An annotation
    /// file with errors ends a build here, since what it would have declared is missing in the rest
    /// of the program.
    /// </summary>
    public override bool Run(PassContext context)
    {
        if (context.File == null || context.Config.AnnotationFile || !context.File.Content.Contains('@')) return true;
        if (context.File.IsDeclarationFile && !SourcePaths.IsOwn(context.File.Filename, context.Config.ProjectRoot)) return true;

        var registry = context.Cache.GetValueOrDefault(AnnotationRegistry.CacheKey) as AnnotationRegistry ?? new AnnotationRegistry();
        if (registry.Unusable.Count > 0 && !context.IsAnalysis) return false;

        new AnnotationRewriter(context, registry).Rewrite(context.File.Hir);
        return true;
    }
}
