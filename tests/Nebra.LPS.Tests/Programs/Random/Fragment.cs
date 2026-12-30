namespace Nebra.LPS.Tests.Programs.Random;

/// <summary>How tightly the operator of an expression binds, from the loosest to the tightest.</summary>
internal enum Level
{
    Or,
    Coalesce,
    And,
    Compare,
    Check,
    Concat,
    Additive,
    Multiplicative,
    Postfix,
    Unary,
    Power,
    Primary,
}

/// <summary>An expression as it is written, together with what it does.</summary>
/// <param name="Text">The source of the expression.</param>
/// <param name="Level">The operator it consists of, which decides where it needs parentheses.</param>
/// <param name="Value">Works out its value.</param>
/// <param name="Acts">Whether it calls something or changes a variable.</param>
/// <param name="IsVariable">
/// Whether it is only a variable. Lua reads the variable on the left of an operator after the right
/// side has run, so such a pair has no order a program may rely on.
/// </param>
/// <param name="HasMore">Whether it is a call with further results, which a list takes as well when the call ends it.</param>
internal sealed record Fragment(string Text, Level Level, Func<Scope, object?> Value, bool Acts = false, bool IsVariable = false, bool HasMore = false)
{
    public string In(Level level) => Level < level ? $"({Text})" : Text;

    /// <summary>The expressions as a list of just as many values.</summary>
    public static string List(IReadOnlyList<Fragment> fragments) =>
        string.Join(", ", fragments.Select((fragment, index) => fragment.HasMore && index == fragments.Count - 1 ? $"({fragment.Text})" : fragment.Text));
}

/// <summary>A statement as it is written, together with what it does.</summary>
internal sealed record Statement(string Text, Func<Scope, Flow> Run)
{
    public static Statement Block(IReadOnlyList<Statement> statements) => new(string.Join("\n", statements.Select(statement => statement.Text)), scope =>
    {
        foreach (var statement in statements)
        {
            scope.Machine.Step();
            if (statement.Run(scope) is var flow and not Flow.Next) return flow;
        }

        return Flow.Next;
    });

    public string Indented => string.Join("\n", Text.Split('\n').Select(line => line == "" ? "" : "    " + line));
}
