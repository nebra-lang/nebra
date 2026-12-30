using Nebra.Compiler.Passes;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Annotations;

/// <summary>An annotation that ran, with the arguments its <c>apply</c> received.</summary>
public sealed record AppliedAnnotation(string Name, TextSpan Span, IReadOnlyDictionary<string, object?> Arguments);

/// <summary>
/// The annotations that ran in a build, by the declaration or member each one left behind. They are
/// gone from the program, but reflection still tells about them.
/// </summary>
public sealed class AppliedAnnotations
{
    private const string CacheKey = "AppliedAnnotations";

    private readonly Dictionary<IAnnotated, IReadOnlyList<AppliedAnnotation>> _byTarget = new(ReferenceEqualityComparer.Instance);

    public static AppliedAnnotations In(PassContext context)
    {
        if (context.Cache.TryGetValue(CacheKey, out var existing) && existing is AppliedAnnotations recorded) return recorded;

        var applied = new AppliedAnnotations();
        context.Cache[CacheKey] = applied;
        return applied;
    }

    public void Record(IAnnotated target, IReadOnlyList<AppliedAnnotation> annotations) => _byTarget[target] = annotations;

    public IReadOnlyList<AppliedAnnotation> On(IAnnotated target) => _byTarget.GetValueOrDefault(target, []);
}
