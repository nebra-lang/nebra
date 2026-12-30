namespace Nebra.LPS.Tests.Programs.Random;

/// <summary>
/// A valid program made up from a number, together with what it prints. Every expression and
/// statement is written and given its meaning in C# at the same time, so the expected output does not
/// come from the compiler. The same number always gives the same program.
/// </summary>
internal sealed partial class RandomProgram
{
    private const int Deepest = 3;

    private static readonly string[] NamePool =
    [
        "a", "b", "c", "x", "y", "count", "item", "name", "value", "list", "index", "total", "result", "key", "data",
        "type", "next", "table", "string", "tostring", "pairs", "ipairs", "select", "error", "setmetatable", "math", "_t0", "contract", "get",
    ];

    private readonly System.Random _random;
    private readonly List<EnumShape> _enums = [];
    private readonly List<ClassShape> _classes = [];

    private Names _names = new(null);
    private Surroundings _around = new();
    private int _declared;

    private RandomProgram(int seed) => _random = new System.Random(seed);

    /// <summary>The program of <paramref name="seed"/> as files, with its output as comments at the end of <c>main.neb</c>.</summary>
    public static (string Name, string Source)[] Create(int seed)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new RandomProgram(seed * 1000 + attempt).Write();
            }
            catch (Exception exception) when (exception is TooLongException or RaisedError)
            {
            }
        }
    }

    private (string Name, string Source)[] Write()
    {
        var library = new List<Statement>();
        for (var index = Between(1, 3); index > 0; index--) library.Add(EnumDeclaration());
        for (var index = Between(1, 3); index > 0; index--) library.Add(FunctionDeclaration("export local function"));
        for (var index = Between(1, 3); index > 0; index--) library.Add(ClassDeclaration());

        var exported = _names.Functions.ToList();
        var import = Import(exported);
        _names = new Names(null);
        foreach (var function in exported) _names.Add(function);

        var main = new List<Statement>();
        for (var index = Between(4, 8); index > 0; index--)
            main.Add(Chance(4) ? FunctionDeclaration("local function") : Chance(6) ? ClassDeclaration() : Local(0));
        for (var index = Between(8, 14); index > 0; index--) main.Add(Any(0));
        foreach (var variable in _names.Visible.Where(IsPrintable)) main.Add(Print([Read(variable)]));
        main.Add(Print([Constant("\"end\"", "end")]));

        var machine = new Machine();
        var scope = new Scope(machine);
        Statement.Block(library).Run(scope);
        Statement.Block(main).Run(scope);

        var output = string.Concat(machine.Output.Select(line => $"--> {line}\n"));
        return [("lib.neb", Text(library)), ("main.neb", $"{import}\n\n{Text(main)}{output}")];
    }

    private static string Text(IEnumerable<Statement> statements) =>
        string.Concat(statements.Select(statement => statement.Text.Replace("local class", "class") + "\n"));

    /// <summary>Imports everything the library declares, some of it under another name.</summary>
    private string Import(List<FunctionShape> functions)
    {
        var names = new List<string>();
        foreach (var function in functions) names.Add(Renamed(function.Name, name => function.Name = name));
        foreach (var shape in _classes) names.Add(Renamed(shape.Name, name => shape.Name = name));
        foreach (var shape in _enums) names.Add(Renamed(shape.Name, name => shape.Name = name));
        return $"import {{ {string.Join(", ", names)} }} from \"lib\"";
    }

    private string Renamed(string name, Action<string> rename)
    {
        if (!Chance(3)) return name;

        rename($"Other{name}");
        return $"{name} as Other{name}";
    }

    private int Between(int least, int most) => _random.Next(least, most + 1);

    private bool Chance(int outOf) => _random.Next(outOf) == 0;

    private T Pick<T>(IReadOnlyList<T> choices) => choices[_random.Next(choices.Count)];

    private T Pick<T>(params Func<T>[] choices) => choices[_random.Next(choices.Length)]();

    private string Unique(string prefix) => $"{prefix}{++_declared}";

    /// <summary>A name the current block does not declare yet. It may hide a variable of a block around it or a library.</summary>
    private Variable NewVariable(Kind kind, bool isMutable = false)
    {
        var free = NamePool.Where(name => !_names.DeclaresHere(name)).ToList();
        return new Variable(free.Count == 0 ? Unique("v") : Pick(free), kind, isMutable);
    }

    /// <summary>Whether <paramref name="library"/>, such as <c>table</c>, still means what it does in Lua here.</summary>
    private bool Has(string library) => !_names.Hides(library);

    private T Within<T>(Surroundings around, Func<T> write)
    {
        var (names, before) = (_names, _around);
        _names = new Names(names);
        _around = around;
        try
        {
            return write();
        }
        finally
        {
            (_names, _around) = (names, before);
        }
    }

    private T InBlock<T>(Func<T> write) => Within(_around, write);

    private static bool IsPrintable(Variable variable) => IsPrintable(variable.Kind);

    private static bool IsPrintable(Kind kind) => kind switch
    {
        Kind.Optional optional => IsPrintable(optional.Inner),
        Kind.Thing thing => thing.Class.Line.Any(shape => shape.HasText),
        Kind.List or Kind.Map or Kind.Callback or Kind.UnknownKind => false,
        _ => true,
    };

    private Kind SimpleKind() => Pick([Kind.Number, Kind.Number, Kind.Text, Kind.Flag]);

    private Kind AnyKind()
    {
        return Between(0, 11) switch
        {
            0 or 1 => new Kind.Optional(Pick([Kind.Number, Kind.Text])),
            2 or 3 => new Kind.List(Pick([Kind.Number, Kind.Text])),
            4 => new Kind.Map(Kind.Number),
            5 when _enums.Count > 0 => new Kind.Choice(Pick(_enums)),
            6 or 7 when _classes.Count > 0 => new Kind.Thing(Pick(_classes)),
            8 => new Kind.Callback(Pick([Kind.Number, Kind.Text]), SimpleKind()),
            _ => SimpleKind(),
        };
    }

    /// <summary>What may be written at a place besides the names it can use.</summary>
    private sealed record Surroundings
    {
        /// <summary>Whether <c>break</c> and <c>continue</c> have a loop to act on.</summary>
        public bool InLoop { get; init; }

        /// <summary>The results of the function around, or <c>null</c> outside of functions.</summary>
        public List<Kind>? Results { get; init; }

        public bool CanDefer { get; init; }

        /// <summary>Whether something catches an error raised here.</summary>
        public bool CanRaise { get; init; }

        /// <summary>The instance a method runs on.</summary>
        public Variable? Self { get; init; }

        /// <summary>Methods from here on may lead back to the one being written.</summary>
        public int Order { get; init; } = int.MaxValue;

        /// <summary>Notes that an error may leave the function being written.</summary>
        public Action Raised { get; init; } = () => { };
    }

    /// <summary>The variables and functions of a block, of which the innermost of a name is the one that counts.</summary>
    private sealed class Names(Names? outer)
    {
        private readonly List<(string Name, object Meaning)> _own = [];

        public void Add(Variable variable) => _own.Add((variable.Name, variable));

        public void Add(FunctionShape function) => _own.Add((function.Name, function));

        public bool DeclaresHere(string name) => _own.Any(entry => entry.Name == name);

        public bool Hides(string name) => DeclaresHere(name) || outer?.Hides(name) == true;

        public IEnumerable<Variable> Visible => Meanings.OfType<Variable>();

        public IEnumerable<FunctionShape> Functions => Meanings.OfType<FunctionShape>();

        private IEnumerable<object> Meanings => All.DistinctBy(entry => entry.Name).Select(entry => entry.Meaning);

        private IEnumerable<(string Name, object Meaning)> All => _own.Concat(outer?.All ?? []);
    }
}
