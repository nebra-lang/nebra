namespace Nebra.LPS.Tests.Programs.Random;

/// <summary>What a value of a random program is, and how its type is written.</summary>
internal abstract record Kind(string Written)
{
    public static readonly Kind Number = new NumberKind();
    public static readonly Kind Text = new TextKind();
    public static readonly Kind Flag = new FlagKind();

    /// <summary>What <c>catch</c> gets, which only <c>print</c> takes.</summary>
    public static readonly Kind Unknown = new UnknownKind();

    public sealed record UnknownKind() : Kind("any");

    public sealed record NumberKind() : Kind("number");

    public sealed record TextKind() : Kind("string");

    public sealed record FlagKind() : Kind("boolean");

    public sealed record Optional(Kind Inner) : Kind($"{Inner.Written}?");

    public sealed record List(Kind Item) : Kind($"{Item.Written}[]");

    public sealed record Map(Kind Item) : Kind($"{{ [string]: {Item.Written} }}");

    public sealed record Choice(EnumShape Enum) : Kind(Enum.Name);

    public sealed record Thing(ClassShape Class) : Kind(Class.Name);

    public sealed record Callback(Kind Parameter, Kind Result) : Kind($"(({Parameter.Written}) -> {Result.Written})");
}

/// <summary>A variable, parameter or field. Two of the same name are different variables.</summary>
internal sealed class Variable(string name, Kind kind, bool isMutable = false)
{
    public string Name { get; } = name;

    public Kind Kind { get; } = kind;

    public bool IsMutable { get; } = isMutable;
}

internal sealed class EnumShape(string name, List<(string Name, object Value)> members)
{
    public string Name { get; set; } = name;

    public List<(string Name, object Value)> Members { get; } = members;

    public bool IsText => Members[0].Value is string;
}

/// <summary>Takes the arguments of a call, of a method the instance first, and gives the results.</summary>
internal delegate object?[] Body(object?[] arguments);

/// <summary>
/// A function or method. A method calls only what has a lower <see cref="Order"/>, so none recurses.
/// </summary>
internal sealed class FunctionShape(string name, int order, List<Parameter> parameters, List<Kind> results)
{
    public string Name { get; set; } = name;

    public int Order { get; } = order;

    public List<Parameter> Parameters { get; } = parameters;

    public List<Kind> Results { get; } = results;

    public Kind? Rest { get; init; }

    public bool Raises { get; set; }

    /// <summary>Holds the <see cref="Body"/> of a function while the program runs.</summary>
    public Variable Variable { get; } = new(name, Kind.Flag);

    /// <summary>What a method does. A function has its body in <see cref="Variable"/>, once for every closure.</summary>
    public Body Run { get; set; } = _ => throw new InvalidOperationException("the method has no body yet");
}

/// <summary>A parameter, with the constant that stands for it when it is left out.</summary>
internal sealed record Parameter(Variable Variable, string? DefaultText = null, object? DefaultValue = null);

internal sealed class ClassShape(string name, ClassShape? parent)
{
    public string Name { get; set; } = name;

    public ClassShape? Parent { get; } = parent;

    public List<Variable> OwnFields { get; } = [];

    public List<FunctionShape> OwnMethods { get; } = [];

    public List<FunctionShape> OwnGetters { get; } = [];

    public Variable? Counter { get; set; }

    public bool HasText { get; set; }

    public bool HasAddition { get; set; }

    public List<Kind> ConstructorParameters { get; } = [];

    public Action<Instance, object?[]> Construct { get; set; } = (_, _) => { };

    public IEnumerable<ClassShape> Line => Parent == null ? [this] : [this, .. Parent.Line];

    public IEnumerable<Variable> Fields => Line.SelectMany(shape => shape.OwnFields);

    public IEnumerable<FunctionShape> Methods => Line.SelectMany(shape => shape.OwnMethods).DistinctBy(method => method.Name);

    public IEnumerable<FunctionShape> Getters => Line.SelectMany(shape => shape.OwnGetters).DistinctBy(getter => getter.Name);

    public bool Is(ClassShape other) => Line.Contains(other);
}

internal sealed class Instance(ClassShape shape)
{
    public ClassShape Class { get; } = shape;

    public Dictionary<Variable, object?> Fields { get; } = [];

    public object?[] Call(string method, params object?[] arguments) =>
        Class.Methods.First(candidate => candidate.Name == method).Run([this, .. arguments]);
}
