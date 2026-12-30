using System.Globalization;
using System.Runtime.CompilerServices;

namespace Nebra.LPS.Tests.Programs.Random;

/// <summary>How a statement ends.</summary>
internal enum Flow
{
    Next,
    Break,
    Continue,
    Return,
}

/// <summary>An error raised by a random program.</summary>
internal sealed class RaisedError(object? value) : Exception
{
    public object? Value { get; } = value;
}

/// <summary>The program does more than a test has time for.</summary>
internal sealed class TooLongException : Exception;

/// <summary>What a random program has printed while its statements are carried out in C#, and what it keeps outside of variables.</summary>
internal sealed class Machine
{
    private const int MostSteps = 30_000;
    private const int LongestText = 400;

    private int _steps;

    public List<string> Output { get; } = [];

    public Dictionary<Variable, object?> Statics { get; } = [];

    /// <summary>Counts a call or a pass of a loop. One that calls itself without end may use up the stack before it uses up the steps.</summary>
    public void Step()
    {
        if (++_steps > MostSteps || !RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new TooLongException();
    }

    public void Print(IEnumerable<object?> values) => Output.Add(string.Join("\t", values.Select(Show)));

    public string Show(object? value) => value switch
    {
        null => "nil",
        bool flag => flag ? "true" : "false",
        long number => number.ToString(CultureInfo.InvariantCulture),
        string { Length: > LongestText } => throw new TooLongException(),
        string text => text,
        Instance instance => (string)instance.Call("__tostring")[0]!,
        _ => throw new InvalidOperationException($"{value.GetType()} has no text"),
    };

    public static bool IsTrue(object? value) => value is not (null or false);

    public static long FloorDivide(long left, long right) => (long)Math.Floor((double)left / right);

    public static long Modulo(long left, long right) => left - FloorDivide(left, right) * right;

    public static bool AreEqual(object? left, object? right) => left is Instance || right is Instance ? ReferenceEquals(left, right) : Equals(left, right);
}

/// <summary>The variables of one run of a block. Closures keep the one they were made in.</summary>
internal sealed class Scope
{
    private readonly Scope? _outer;
    private readonly Dictionary<Variable, object?> _values = [];

    public Scope(Machine machine)
    {
        Machine = machine;
        Call = new CallState();
    }

    private Scope(Scope outer, CallState call)
    {
        _outer = outer;
        Machine = outer.Machine;
        Call = call;
    }

    public Machine Machine { get; }

    public CallState Call { get; }

    public Scope Inner() => new(this, Call);

    public Scope Function() => new(this, new CallState());

    public void Declare(Variable variable, object? value) => _values[variable] = value;

    public object? this[Variable variable]
    {
        get => Holder(variable)._values[variable];
        set => Holder(variable)._values[variable] = value;
    }

    private Scope Holder(Variable variable)
    {
        var scope = this;
        while (!scope._values.ContainsKey(variable))
            scope = scope._outer ?? throw new InvalidOperationException($"{variable.Name} is not declared");
        return scope;
    }
}

/// <summary>What belongs to one call of a function: its results and what it has deferred.</summary>
internal sealed class CallState
{
    public object?[] Results { get; set; } = [];

    public Stack<Action> Deferred { get; } = [];
}
