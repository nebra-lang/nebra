using Nebra.Diagnostics;

namespace Nebra.Syntax;

/// <summary>Thrown when a program is nested deeper than the compiler can follow, at <paramref name="span"/>.</summary>
internal sealed class NestingException(TextSpan span) : Exception("The program is nested too deeply.")
{
    public TextSpan Span { get; } = span;
}
