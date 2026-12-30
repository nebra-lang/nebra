using System.Text;

namespace Nebra.LPS.Tests.Programs.Random;

internal sealed partial class RandomProgram
{
    private static readonly string[] Words = ["", "a", "Zed", "two words", "tab\\t", "quote\\\"", "it's", "{b}", "`", "\\\\", "\\65", "ä", "x\\u{e9}", "--", "]]"];

    private Fragment Expression(Kind kind, int depth)
    {
        if (depth >= Deepest || Chance(6)) return Leaf(kind);

        var choices = new List<Func<Fragment?>>
        {
            () => Leaf(kind),
            () => Call(kind, depth),
            () => MethodCall(kind, depth),
            () => Coalesce(kind, depth),
            () => Match(kind, depth),
            () => Element(kind, depth),
            () => CallbackCall(kind, depth),
            () => Conditional(kind, depth),
        };
        choices.AddRange(kind switch
        {
            Kind.NumberKind => [() => Arithmetic(depth), () => Arithmetic(depth), () => Arithmetic(depth), () => Length(depth), () => Step(), () => LibraryNumber(depth), () => Sum(depth)],
            Kind.TextKind => [() => Concatenation(depth), () => Concatenation(depth), () => Interpolation(depth), () => LibraryText(depth), () => Joined()],
            Kind.FlagKind => [() => Comparison(depth), () => Comparison(depth), () => Logic(depth), () => Logic(depth), () => TypeCheck()],
            Kind.Optional => [() => Entry(kind, depth)],
            Kind.List => [() => Mapped(kind, depth)],
            Kind.Thing => [() => Creation(kind, depth), () => Addition(kind, depth)],
            _ => [],
        });

        for (var attempt = 0; attempt < 6; attempt++)
            if (Pick(choices)() is { } fragment) return fragment;
        return Leaf(kind);
    }

    /// <summary>A variable, field or literal.</summary>
    private Fragment Leaf(Kind kind)
    {
        var readable = _names.Visible.Where(variable => Fits(variable.Kind, kind)).ToList();
        if (readable.Count > 0 && !Chance(4)) return Read(Pick(readable));
        if (Chance(2) && Member(kind) is { } member) return member;
        return Literal(kind);
    }

    private static bool Fits(Kind actual, Kind expected) => (actual, expected) switch
    {
        (Kind.Thing thing, Kind.Thing other) => thing.Class.Is(other.Class),
        (_, Kind.Optional optional) => actual == expected || Fits(actual, optional.Inner),
        _ => actual == expected,
    };

    private static Fragment Read(Variable variable) => new(variable.Name, Level.Primary, scope => scope[variable], IsVariable: true);

    private Fragment Literal(Kind kind)
    {
        switch (kind)
        {
            case Kind.NumberKind:
                var number = Pick([0L, 1, 2, 3, 7, 10, 255, 1000, Between(0, 99)]);
                return Constant(Chance(8) ? $"0x{number:X}" : $"{number}", number);
            case Kind.TextKind:
                var word = Pick(Words);
                return word.Contains('"') || word.Contains("\\\"") || Chance(2)
                    ? Constant($"\"{word}\"", Unescape(word))
                    : Constant($"'{word.Replace("'", "\\'")}'", Unescape(word));
            case Kind.FlagKind:
                var flag = Chance(2);
                return Constant(flag ? "true" : "false", flag);
            case Kind.Optional optional:
                return Chance(2) ? Constant("nil", null) : Literal(optional.Inner);
            case Kind.Choice choice:
                var (name, value) = Pick(choice.Enum.Members);
                return Constant($"{choice.Enum.Name}.{name}", value);
            case Kind.List list:
                return Table(Enumerable.Range(0, Between(1, 3)).Select(_ => Literal(list.Item)).ToList());
            case Kind.Map map:
                return MapOf(map, Deepest);
            case Kind.Callback callback:
                return Lambda(callback, Deepest);
            case Kind.Thing thing:
                return Creation(thing, Deepest)!;
            default:
                throw new InvalidOperationException(kind.Written);
        }
    }

    private static Fragment Constant(string text, object? value) => new(text, Level.Primary, _ => value);

    private static string Unescape(string word) => word.Replace("\\t", "\t").Replace("\\\"", "\"").Replace("\\\\", "\\").Replace("\\65", "A").Replace("\\u{e9}", "é");

    private static Fragment Table(List<Fragment> items) => new(
        $"{{ {Fragment.List(items)} }}", Level.Primary,
        scope => items.Select(item => item.Value(scope)).ToList(), items.Any(item => item.Acts));

    private Fragment MapOf(Kind.Map map, int depth)
    {
        var entries = new[] { "one", "two", "three four" }.Take(Between(0, 3)).Select(key => (Key: key, Value: Expression(map.Item, depth))).ToList();
        var text = string.Join(", ", entries.Select(entry => $"{(entry.Key.Contains(' ') || Chance(3) ? $"[\"{entry.Key}\"]" : entry.Key)} = {entry.Value.Text}"));
        return new Fragment($"{{ {text} }}", Level.Primary,
            scope => entries.ToDictionary(entry => entry.Key, entry => entry.Value.Value(scope)), entries.Any(entry => entry.Value.Acts));
    }

    /// <summary>Parameters are named by the type of the function when they are left without one.</summary>
    private Fragment Lambda(Kind.Callback callback, int depth)
    {
        return Within(new Surroundings { Results = [callback.Result], Self = null, Order = _around.Order }, () =>
        {
            var parameter = NewVariable(callback.Parameter);
            _names.Add(parameter);
            var result = Expression(callback.Result, depth);
            return new Fragment($"function({parameter.Name}: {parameter.Kind.Written}): {callback.Result.Written} return {Fragment.List([result])} end", Level.Primary, scope => (Body)(arguments =>
            {
                scope.Machine.Step();
                var inner = scope.Function();
                inner.Declare(parameter, arguments[0]);
                return [result.Value(inner)];
            }));
        });
    }

    /// <summary>A field or getter of an instance, or the counter of a class.</summary>
    private Fragment? Member(Kind kind)
    {
        var choices = new List<Func<Fragment>>();
        foreach (var variable in _names.Visible)
        {
            if (variable.Kind is not Kind.Thing thing) continue;

            foreach (var field in thing.Class.Fields.Where(field => Fits(field.Kind, kind)))
                choices.Add(() => new Fragment($"{variable.Name}.{field.Name}", Level.Primary, scope => ((Instance)scope[variable]!).Fields[field]));
            foreach (var getter in thing.Class.Getters.Where(getter => Fits(getter.Results[0], kind) && getter.Order < _around.Order))
            {
                choices.Add(() => new Fragment($"{variable.Name}.{getter.Name}", Level.Primary, scope =>
                {
                    var instance = (Instance)scope[variable]!;
                    return instance.Class.Getters.First(candidate => candidate.Name == getter.Name).Run([instance])[0];
                }, Acts: true));
            }
        }

        foreach (var shape in _classes.Where(shape => shape.Counter != null && kind == Kind.Number))
            choices.Add(() => new Fragment($"{shape.Name}.{shape.Counter!.Name}", Level.Primary, scope => scope.Machine.Statics[shape.Counter]));
        return choices.Count == 0 ? null : Pick(choices)();
    }

    /// <summary>Joins two operands, unless what the program does would depend on the order Lua reads them in.</summary>
    private static Fragment? Binary(Fragment left, string symbol, Fragment right, Level level, Func<object?, object?, object?> work, bool isRightAssociative = false)
    {
        if (left.IsVariable && right.Acts) return null;

        var text = $"{left.In(isRightAssociative ? level + 1 : level)} {symbol} {right.In(isRightAssociative ? level : level + 1)}";
        return new Fragment(text, level, scope => work(left.Value(scope), right.Value(scope)), left.Acts || right.Acts);
    }

    private Fragment? Arithmetic(int depth)
    {
        var left = Expression(Kind.Number, depth + 1);
        switch (Between(0, 6))
        {
            case 0:
                return WithDivisor(left, "//", Machine.FloorDivide);
            case 1:
                return WithDivisor(left, "%", Machine.Modulo);
            case 2:
                if (IsAlwaysZero(left)) return null;
                return new Fragment(left.Text.StartsWith('-') || left.Level < Level.Unary ? $"-({left.Text})" : $"-{left.Text}", Level.Unary, scope => Negated((long)left.Value(scope)!), left.Acts);
            case 3:
                var product = Binary(left, "*", Expression(Kind.Number, depth + 1), Level.Multiplicative, (a, b) => (long)a! * (long)b!);
                return product == null ? null : WithDivisor(product, "%", Machine.Modulo);
            case 4:
                return Binary(left, "-", Expression(Kind.Number, depth + 1), Level.Additive, (a, b) => Bounded((long)a! - (long)b!));
            default:
                return Binary(left, "+", Expression(Kind.Number, depth + 1), Level.Additive, (a, b) => Bounded((long)a! + (long)b!));
        }
    }

    /// <summary>Before Lua 5.3 the negative of zero is printed as <c>-0</c>, so no program does that.</summary>
    private static long Negated(long number) => number == 0 ? throw new TooLongException() : -number;

    /// <summary>
    /// Whether a number is zero without reading a variable. Lua 5.1 keeps <c>0</c> and <c>-0</c> of
    /// a function as one constant, so its negative would show wherever the function writes zero.
    /// </summary>
    private static bool IsAlwaysZero(Fragment number)
    {
        try
        {
            return number.Value(new Scope(new Machine())) is 0L;
        }
        catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException or TooLongException or RaisedError)
        {
            return false;
        }
    }

    /// <summary>Numbers stay far away from where doubles and integers differ.</summary>
    private static long Bounded(long number) => Math.Abs(number) < 1_000_000_000 ? number : throw new TooLongException();

    private Fragment WithDivisor(Fragment left, string symbol, Func<long, long, long> work)
    {
        long divisor = Pick([2, 3, 7, 10, 97]);
        return Binary(left, symbol, Constant($"{divisor}", divisor), Level.Multiplicative, (a, b) => work((long)a!, (long)b!))!;
    }

    private Fragment? Length(int depth)
    {
        if (Chance(2))
        {
            var text = Expression(Kind.Text, depth + 1);
            return new Fragment($"#{text.In(Level.Unary)}", Level.Unary, scope => (long)Encoding.UTF8.GetByteCount((string)text.Value(scope)!), text.Acts);
        }

        var lists = _names.Visible.Where(variable => variable.Kind is Kind.List).ToList();
        if (lists.Count == 0) return null;
        var list = Pick(lists);
        return new Fragment($"#{list.Name}", Level.Unary, scope => (long)((List<object?>)scope[list]!).Count);
    }

    /// <summary><c>x++</c> and its relatives as a value.</summary>
    private Fragment? Step()
    {
        var counters = _names.Visible.Where(variable => variable is { IsMutable: true, Kind: Kind.NumberKind }).ToList();
        if (counters.Count == 0) return null;

        var counter = Pick(counters);
        var isBefore = Chance(2);
        return new Fragment(isBefore ? $"++{counter.Name}" : $"{counter.Name}++", isBefore ? Level.Unary : Level.Postfix, scope =>
        {
            var before = (long)scope[counter]!;
            scope[counter] = Bounded(before + 1);
            return isBefore ? before + 1 : before;
        }, Acts: true);
    }

    private Fragment? LibraryNumber(int depth)
    {
        if (!Has("math")) return null;

        var (name, work) = Pick(new (string, Func<long, long, long>)[] { ("math.max", Math.Max), ("math.min", Math.Min) });
        var (left, right) = (Expression(Kind.Number, depth + 1), Expression(Kind.Number, depth + 1));
        return new Fragment($"{name}({Fragment.List([left, right])})", Level.Primary, scope => work((long)left.Value(scope)!, (long)right.Value(scope)!), Acts: true);
    }

    /// <summary>Text of different lengths repeated in loops would grow without end, so it is cut.</summary>
    private Fragment? Concatenation(int depth)
    {
        var left = Expression(Kind.Text, depth + 1);
        var kind = Pick([Kind.Text, Kind.Text, Kind.Number]);
        var right = Expression(kind, depth + 1);
        return Chance(4) && kind == Kind.Text
            ? Binary(left, "+", right, Level.Additive, Join)
            : Binary(left, "..", right, Level.Concat, Join, isRightAssociative: true);
    }

    private static object Join(object? left, object? right)
    {
        var text = $"{left}{right}";
        return text.Length > 300 ? throw new TooLongException() : text;
    }

    private Fragment? Interpolation(int depth)
    {
        var parts = Enumerable.Range(0, Between(1, 3)).Select(_ => (Text: Pick(["", "a ", "'", "-", "\\t"]), Value: Expression(Pick([Kind.Number, Kind.Text, Kind.Flag]), depth + 1))).ToList();
        if (parts.Any(part => part.Value.Text.Contains('`') || part.Value.Text.Contains('{') || part.Value.Text.Contains('}'))) return null;

        return new Fragment($"`{string.Concat(parts.Select(part => $"{part.Text}{{{part.Value.Text}}}"))}`", Level.Primary,
            scope => parts.Aggregate("", (text, part) => (string)Join(text + Unescape(part.Text), scope.Machine.Show(part.Value.Value(scope)))), parts.Any(part => part.Value.Acts));
    }

    private Fragment? LibraryText(int depth)
    {
        var text = Expression(Kind.Text, depth + 1);
        if (Has("tostring") && Chance(2))
        {
            var value = Expression(Pick([Kind.Number, Kind.Flag, Kind.Text]), depth + 1);
            return new Fragment($"tostring({Fragment.List([value])})", Level.Primary, scope => scope.Machine.Show(value.Value(scope)), Acts: true);
        }

        if (!Has("string")) return null;
        return Chance(2)
            ? new Fragment($"string.rep({text.Text}, 2)", Level.Primary, scope => text.Value(scope) is var part ? Join(part, part) : null, Acts: true)
            : new Fragment($"string.upper({Fragment.List([text])})", Level.Primary, scope => UpperAscii((string)text.Value(scope)!), Acts: true);
    }

    private static string UpperAscii(string text) => string.Concat(text.Select(character => char.IsAsciiLetterLower(character) ? char.ToUpperInvariant(character) : character));

    private Fragment? Joined()
    {
        var lists = _names.Visible.Where(variable => variable.Kind is Kind.List).ToList();
        if (lists.Count == 0 || !Has("table")) return null;

        var list = Pick(lists);
        return new Fragment($"table.concat({list.Name}, \",\")", Level.Primary, scope => Join(string.Join(",", ((List<object?>)scope[list]!).Select(scope.Machine.Show)), ""), Acts: true);
    }

    private Fragment? Comparison(int depth)
    {
        var kind = Pick([Kind.Number, Kind.Number, Kind.Text, .. _enums.Take(1).Select(shape => (Kind)new Kind.Choice(shape)), new Kind.Optional(Kind.Number)]);
        var (left, right) = (Expression(kind, depth + 1), Expression(kind, depth + 1));
        if (kind != Kind.Number || Chance(2))
        {
            return Chance(2)
                ? Binary(left, "==", right, Level.Compare, (a, b) => Machine.AreEqual(a, b))
                : Binary(left, Pick(["~=", "!="]), right, Level.Compare, (a, b) => !Machine.AreEqual(a, b));
        }

        return Between(0, 3) switch
        {
            0 => Binary(left, "<", right, Level.Compare, (a, b) => (long)a! < (long)b!),
            1 => Binary(left, "<=", right, Level.Compare, (a, b) => (long)a! <= (long)b!),
            2 => Binary(left, ">", right, Level.Compare, (a, b) => (long)a! > (long)b!),
            _ => Binary(left, ">=", right, Level.Compare, (a, b) => (long)a! >= (long)b!),
        };
    }

    private Fragment? Logic(int depth)
    {
        var left = Expression(Kind.Flag, depth + 1);
        if (Chance(3)) return new Fragment($"not {left.In(Level.Unary)}", Level.Unary, scope => !Machine.IsTrue(left.Value(scope)), left.Acts);

        var right = Expression(Kind.Flag, depth + 1);
        var isAnd = Chance(2);
        var level = isAnd ? Level.And : Level.Or;
        return new Fragment($"{left.In(level)} {(isAnd ? "and" : "or")} {right.In(level + 1)}", level, scope =>
        {
            var value = left.Value(scope);
            return Machine.IsTrue(value) == isAnd ? right.Value(scope) : value;
        }, left.Acts || right.Acts);
    }

    private Fragment? TypeCheck()
    {
        var candidates = _names.Visible.Where(variable => variable.Kind is Kind.Optional || variable.Kind is Kind.Thing thing && _classes.Any(shape => shape != thing.Class && shape.Is(thing.Class))).ToList();
        if (candidates.Count == 0) return null;

        var variable = Pick(candidates);
        if (variable.Kind is Kind.Optional optional)
            return new Fragment($"{variable.Name} is {optional.Inner.Written}", Level.Check, scope => scope[variable] != null);

        var target = Pick(_classes.Where(shape => shape != ((Kind.Thing)variable.Kind).Class && shape.Is(((Kind.Thing)variable.Kind).Class)).ToList());
        return new Fragment($"{variable.Name} {Pick(["is", "instanceof"])} {target.Name}", Level.Check, scope => ((Instance)scope[variable]!).Class.Is(target));
    }

    /// <summary><c>optional ?? fallback</c>, where a chain needs no parentheses.</summary>
    private Fragment? Coalesce(Kind kind, int depth)
    {
        if (kind is not (Kind.NumberKind or Kind.TextKind)) return null;

        var left = Expression(new Kind.Optional(kind), depth + 1);
        if (left.Text == "nil" || left.Level == Level.Coalesce) return null;
        var right = Expression(kind, depth + 1);
        return new Fragment($"{left.In(Level.And)} ?? {right.In(Level.Coalesce)}", Level.Coalesce, scope => left.Value(scope) ?? right.Value(scope), left.Acts || right.Acts);
    }

    /// <summary>An entry of a map or an element of a list, which may be missing.</summary>
    private Fragment? Entry(Kind kind, int depth)
    {
        var maps = _names.Visible.Where(variable => variable.Kind is Kind.Map map && kind is Kind.Optional optional && optional.Inner == map.Item).ToList();
        if (maps.Count == 0) return null;

        var map = Pick(maps);
        var key = Chance(2) ? Constant("\"two\"", "two") : Expression(Kind.Text, depth + 1);
        return new Fragment($"{map.Name}[{key.Text}]", Level.Primary, scope => ((Dictionary<string, object?>)scope[map]!).GetValueOrDefault((string)key.Value(scope)!), key.Acts);
    }

    /// <summary><c>list[index % #list]</c>, which always finds something since no list is empty.</summary>
    private Fragment? Element(Kind kind, int depth)
    {
        var lists = _names.Visible.Where(variable => variable.Kind is Kind.List list && Fits(list.Item, kind)).ToList();
        if (lists.Count == 0) return null;

        var list = Pick(lists);
        var index = Expression(Kind.Number, depth + 1);
        if (Chance(3)) return new Fragment($"{list.Name}[0]", Level.Primary, scope => ((List<object?>)scope[list]!)[0]);
        return new Fragment($"{list.Name}[{index.In(Level.Multiplicative)} % #{list.Name}]", Level.Primary, scope =>
        {
            var items = (List<object?>)scope[list]!;
            return items[(int)Machine.Modulo((long)index.Value(scope)!, items.Count)];
        }, index.Acts);
    }

    private Fragment? CallbackCall(Kind kind, int depth)
    {
        var callbacks = _names.Visible.Where(variable => variable.Kind is Kind.Callback callback && Fits(callback.Result, kind)).ToList();
        if (callbacks.Count == 0) return null;

        var callback = Pick(callbacks);
        var argument = Expression(((Kind.Callback)callback.Kind).Parameter, depth + 1);
        return new Fragment($"{callback.Name}({Fragment.List([argument])})", Level.Primary, scope => ((Body)scope[callback]!)([argument.Value(scope)])[0], Acts: true);
    }

    private Fragment? Call(Kind kind, int depth)
    {
        var functions = _names.Functions.Where(function => Fits(function.Results[0], kind) && (_around.CanRaise || !function.Raises)).ToList();
        if (functions.Count == 0) return null;

        var function = Pick(functions);
        return First(CallOf(function, depth)) with { HasMore = function.Results.Count > 1 };
    }

    private static Fragment First(Fragment call) => call with { Value = scope => ((object?[])call.Value(scope)!)[0] };

    /// <summary>A call, whose value is all of its results.</summary>
    private Fragment CallOf(FunctionShape function, int depth)
    {
        if (function.Raises) _around.Raised();
        var arguments = Arguments(function, depth);
        return new Fragment($"{function.Name}({arguments.Text})", Level.Primary, scope =>
        {
            var body = (Body)scope[function.Variable]!;
            return body((object?[])arguments.Value(scope)!);
        }, Acts: true);
    }

    /// <summary>Arguments for <paramref name="function"/>, whose value is an array of them all with constants for those left out.</summary>
    private Fragment Arguments(FunctionShape function, int depth)
    {
        var given = new List<Fragment>();
        foreach (var parameter in function.Parameters)
        {
            if (parameter.DefaultText != null && Chance(2)) break;
            given.Add(Expression(parameter.Variable.Kind, depth + 1));
        }

        if (function.Rest != null && given.Count == function.Parameters.Count)
            for (var index = Between(1, 3); index > 0; index--) given.Add(Expression(function.Rest, depth + 1));

        return new Fragment(Fragment.List(given), Level.Primary, scope =>
        {
            var values = given.Select(argument => argument.Value(scope)).ToList();
            for (var index = values.Count; index < function.Parameters.Count; index++) values.Add(null);
            for (var index = 0; index < function.Parameters.Count; index++) values[index] ??= function.Parameters[index].DefaultValue;
            return function.Rest == null
                ? values.ToArray()
                : [.. values.Take(function.Parameters.Count), values.Skip(function.Parameters.Count).ToList()];
        }, given.Any(argument => argument.Acts));
    }

    private Fragment? MethodCall(Kind kind, int depth)
    {
        var calls = _names.Visible.Where(variable => variable.Kind is Kind.Thing)
            .SelectMany(variable => ((Kind.Thing)variable.Kind).Class.Methods.Select(method => (Variable: variable, Method: method)))
            .Where(call => call.Method.Order < _around.Order && Fits(call.Method.Results[0], kind) && !call.Method.Name.StartsWith("__", StringComparison.Ordinal)).ToList();
        if (calls.Count == 0) return null;

        var (variable, method) = Pick(calls);
        var arguments = Arguments(method, depth);
        return new Fragment($"{variable.Name}:{method.Name}({arguments.Text})", Level.Primary,
            scope =>
            {
                var instance = (Instance)scope[variable]!;
                return instance.Call(method.Name, (object?[])arguments.Value(scope)!)[0];
            }, Acts: true);
    }

    private Fragment? Creation(Kind kind, int depth)
    {
        var shapes = _classes.Where(shape => shape.Is(((Kind.Thing)kind).Class)).ToList();
        var shape = Pick(shapes);
        var arguments = shape.ConstructorParameters.Select(parameter => Expression(parameter, depth + 1)).ToList();
        return new Fragment($"new {shape.Name}({Fragment.List(arguments)})", Level.Primary, scope =>
        {
            scope.Machine.Step();
            var values = arguments.Select(argument => argument.Value(scope)).ToArray();
            var instance = new Instance(shape);
            shape.Construct(instance, values);
            return instance;
        }, Acts: true);
    }

    /// <summary>Two instances added with the operator their class declares.</summary>
    private Fragment? Addition(Kind kind, int depth)
    {
        var shape = ((Kind.Thing)kind).Class;
        if (!shape.HasAddition || _around.Order != int.MaxValue) return null;

        return Binary(Expression(kind, depth + 1), "+", Expression(kind, depth + 1), Level.Additive, (left, right) => ((Instance)left!).Call("__add", right)[0]) is { } sum
            ? sum with { Acts = true }
            : null;
    }

    private Fragment? Match(Kind kind, int depth)
    {
        if (kind is Kind.Callback or Kind.List or Kind.Map or Kind.Thing) return null;

        var (subject, arms) = Arms(depth, () => Expression(kind, depth + 1));
        var written = arms.Select(arm => $"case {arm.Pattern}{(arm.Guard == null ? "" : $" when {arm.Guard.Text}")} then {arm.Result.Text}");
        return new Fragment($"match {subject.Text} {string.Join(" ", written)} end", Level.Primary, scope =>
        {
            var (arm, inner) = Chosen(subject, arms, scope);
            return arm!.Result.Value(inner);
        }, subject.Acts || arms.Any(arm => arm.Result.Acts || arm.Guard?.Acts == true));
    }

    /// <summary><c>flag and value or other</c>, where the value is never false.</summary>
    private Fragment? Conditional(Kind kind, int depth)
    {
        if (kind is not (Kind.NumberKind or Kind.TextKind)) return null;

        var (flag, left, right) = (Expression(Kind.Flag, depth + 1), Expression(kind, depth + 1), Expression(kind, depth + 1));
        return new Fragment($"{flag.In(Level.And)} and {left.In(Level.Compare)} or {right.In(Level.Coalesce)}", Level.Or,
            scope => Machine.IsTrue(flag.Value(scope)) ? left.Value(scope) : right.Value(scope), flag.Acts || left.Acts || right.Acts);
    }

    /// <summary>The numbers of a list or map added up by a closure called at once.</summary>
    private Fragment? Sum(int depth)
    {
        var lists = _names.Visible.Where(variable => variable.Kind == new Kind.List(Kind.Number)).ToList();
        if (lists.Count == 0 || !Has("ipairs")) return null;

        var list = Pick(lists);
        return new Fragment($"(function(): number local mut s = 0 for _, n in ipairs({list.Name}) do s = s + n end return s end)()", Level.Primary,
            scope => Bounded(((List<object?>)scope[list]!).Sum(item => (long)item!)), Acts: true);
    }

    /// <summary>A list made of what expressions give.</summary>
    private Fragment? Mapped(Kind kind, int depth) =>
        Table(Enumerable.Range(0, Between(1, 4)).Select(_ => Expression(((Kind.List)kind).Item, depth + 1)).ToList());
}
