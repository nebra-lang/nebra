namespace Nebra.LPS.Tests.Programs.Random;

internal sealed partial class RandomProgram
{
    private Statement Any(int depth)
    {
        var choices = new List<Func<Statement?>>
        {
            () => Local(depth), () => Local(depth), () => Print(depth), () => Print(depth), Assign, Assign, Assign, StepStatement, AssignMember, Insert, Swap, CallStatement, Results,
        };
        if (depth < Deepest)
        {
            choices.AddRange([() => If(depth), () => If(depth), () => While(depth), () => Repeat(depth), () => For(depth), () => For(depth), () => ForEach(depth), () => MatchStatement(depth), () => Try(depth), () => Do(depth), () => Narrowing(depth)]);
            if (_around.Results != null) choices.Add(() => Guard(depth));
            if (_around.CanDefer) choices.Add(() => Defer(depth));
            choices.Add(LocalFunction);
        }

        for (var attempt = 0; attempt < 10; attempt++)
            if (Pick(choices)() is { } statement) return statement;
        return Print(depth);
    }

    private Statement Body(int depth, int least = 1)
    {
        var statements = new List<Statement>();
        for (var count = Between(least, 4 - Math.Min(depth, 2)); count > 0; count--) statements.Add(Any(depth + 1));
        if (_around.InLoop && Chance(4))
        {
            var isBreak = Chance(2);
            var condition = Expression(Kind.Flag, 1);
            statements.Add(new Statement($"if {condition.Text} then\n    {(isBreak ? "break" : "continue")}\nend",
                scope => Machine.IsTrue(condition.Value(scope)) ? isBreak ? Flow.Break : Flow.Continue : Flow.Next));
            if (Chance(2)) statements.Add(Any(depth + 1));
        }

        if (_around.CanRaise && Chance(5) && Has("error"))
        {
            var condition = Expression(Kind.Flag, 1);
            var message = Expression(Kind.Text, 2);
            _around.Raised();
            statements.Add(new Statement($"if {condition.Text} then\n    error({message.Text}, 0)\nend", scope =>
                Machine.IsTrue(condition.Value(scope)) ? throw new RaisedError(message.Value(scope)) : Flow.Next));
        }

        if (_around.Results is { } results && depth > 0 && Chance(6)) statements.Add(Return(results));
        return Statement.Block(statements);
    }

    private Statement Block(int depth, int least = 1) => InBlock(() => Body(depth, least));

    private static Flow RunIn(Statement block, Scope scope) => block.Run(scope.Inner());

    private Statement Return(List<Kind> results)
    {
        var values = results.Select(result => Expression(result, 1)).ToList();
        return new Statement($"return {Fragment.List(values)}", scope =>
        {
            scope.Call.Results = values.Select(value => value.Value(scope)).ToArray();
            return Flow.Return;
        });
    }

    private Statement Local(int depth)
    {
        var kind = AnyKind();
        var value = kind is Kind.Map map ? MapOf(map, depth + 1) : kind is Kind.Callback callback ? Lambda(callback, depth + 1) : Expression(kind, depth);
        var variable = NewVariable(kind, isMutable: Chance(2));
        _names.Add(variable);
        var isTyped = kind is Kind.Optional or Kind.Map or Kind.Callback or Kind.Choice or Kind.Thing || variable.IsMutable || Chance(2);
        return new Statement($"local {(variable.IsMutable ? "mut " : "")}{variable.Name}{(isTyped ? $": {kind.Written}" : "")} = {value.Text}", scope =>
        {
            scope.Declare(variable, value.Value(scope));
            return Flow.Next;
        });
    }

    private Statement Print(int depth) => Print(Enumerable.Range(0, Between(1, 3)).Select(_ => Expression(Pick([Kind.Number, Kind.Text, Kind.Flag, new Kind.Optional(Kind.Number)]), depth)).ToList());

    private static Statement Print(IReadOnlyList<Fragment> values) => new($"print({Fragment.List(values)})", scope =>
    {
        scope.Machine.Print(values.Select(value => value.Value(scope)).ToList());
        return Flow.Next;
    });

    private static Statement Do(string text, Action<Scope> work) => new(text, scope =>
    {
        work(scope);
        return Flow.Next;
    });

    private List<Variable> Changeable(Func<Kind, bool> accepts) => _names.Visible.Where(variable => variable.IsMutable && accepts(variable.Kind)).ToList();

    private Statement? Assign()
    {
        var variables = Changeable(_ => true);
        if (variables.Count == 0) return null;

        var variable = Pick(variables);
        var value = Expression(variable.Kind, 1);
        return Do($"{variable.Name} = {value.Text}", scope => scope[variable] = value.Value(scope));
    }

    private Statement? StepStatement()
    {
        var variables = Changeable(kind => kind == Kind.Number);
        if (variables.Count == 0) return null;

        var variable = Pick(variables);
        return Chance(3)
            ? Do($"{variable.Name}~~", scope => scope[variable] = Bounded((long)scope[variable]! - 1))
            : Do($"{variable.Name}++", scope => scope[variable] = Bounded((long)scope[variable]! + 1));
    }

    /// <summary>Two variables exchanged, with both read before either is written.</summary>
    private Statement? Swap()
    {
        var groups = _names.Visible.Where(variable => variable.IsMutable).GroupBy(variable => variable.Kind).Where(group => group.Count() > 1).ToList();
        if (groups.Count == 0) return null;

        var pair = Pick(groups).Take(2).ToList();
        var value = Expression(pair[0].Kind, 2);
        if (Chance(3))
        {
            return Do($"{pair[0].Name}, {pair[1].Name} = {pair[1].Name}, {value.Text}", scope =>
            {
                var values = (scope[pair[1]], value.Value(scope));
                (scope[pair[0]], scope[pair[1]]) = values;
            });
        }

        return Do($"{pair[0].Name}, {pair[1].Name} = {pair[1].Name}, {pair[0].Name}", scope => (scope[pair[0]], scope[pair[1]]) = (scope[pair[1]], scope[pair[0]]));
    }

    /// <summary>An assignment to a field, an element, an entry or the counter of a class.</summary>
    private Statement? AssignMember()
    {
        var choices = new List<Func<Statement?>>();
        foreach (var variable in _names.Visible)
        {
            switch (variable.Kind)
            {
                case Kind.Thing thing:
                    foreach (var field in thing.Class.Fields)
                    {
                        choices.Add(() =>
                        {
                            var value = Expression(field.Kind, 1);
                            return variable.IsMutable && value.Acts ? null : Do($"{variable.Name}.{field.Name} = {value.Text}", scope => ((Instance)scope[variable]!).Fields[field] = value.Value(scope));
                        });
                        if (field.Kind == Kind.Number) choices.Add(() => Do($"{variable.Name}.{field.Name}++", scope => ((Instance)scope[variable]!).Fields[field] = Bounded((long)((Instance)scope[variable]!).Fields[field]! + 1)));
                    }

                    break;
                case Kind.List list when !variable.IsMutable:
                    choices.Add(() =>
                    {
                        var (index, value) = (Expression(Kind.Number, 2), Expression(list.Item, 2));
                        return index.Acts || value.Acts ? null : Do($"{variable.Name}[{index.In(Level.Multiplicative)} % #{variable.Name}] = {value.Text}", scope =>
                        {
                            var items = (List<object?>)scope[variable]!;
                            items[(int)Machine.Modulo((long)index.Value(scope)!, items.Count)] = value.Value(scope);
                        });
                    });
                    break;
                case Kind.Map map when !variable.IsMutable:
                    choices.Add(() =>
                    {
                        var (key, value) = (Pick(["one", "two", "four"]), Expression(map.Item, 1));
                        return Do(Chance(2) ? $"{variable.Name}.{key} = {value.Text}" : $"{variable.Name}[\"{key}\"] = {value.Text}", scope => ((Dictionary<string, object?>)scope[variable]!)[key] = value.Value(scope));
                    });
                    break;
            }
        }

        foreach (var shape in _classes.Where(shape => shape.Counter != null))
        {
            choices.Add(() =>
            {
                var value = Expression(Kind.Number, 1);
                return Do($"{shape.Name}.{shape.Counter!.Name} = {value.Text}", scope => scope.Machine.Statics[shape.Counter] = value.Value(scope));
            });
        }

        return choices.Count == 0 ? null : Pick(choices)();
    }

    private Statement? Insert()
    {
        var lists = _names.Visible.Where(variable => variable.Kind is Kind.List).ToList();
        if (lists.Count == 0 || !Has("table")) return null;

        var list = Pick(lists);
        var value = Expression(((Kind.List)list.Kind).Item, 1);
        return Do($"table.insert({list.Name}, {Fragment.List([value])})", scope =>
        {
            var items = (List<object?>)scope[list]!;
            items.Add(value.Value(scope));
            if (items.Count > 50) throw new TooLongException();
        });
    }

    private Statement? CallStatement()
    {
        var functions = _names.Functions.Where(function => _around.CanRaise || !function.Raises).ToList();
        if (functions.Count == 0) return null;

        var call = CallOf(Pick(functions), 1);
        return Do(call.Text, scope => call.Value(scope));
    }

    /// <summary>Uses all results of a call: in a declaration, as the last arguments of another call or in a table.</summary>
    private Statement? Results()
    {
        var functions = _names.Functions.Where(function => function.Results.All(IsPrintable) && (_around.CanRaise || !function.Raises)).ToList();
        if (functions.Count == 0) return null;

        var function = Pick(functions);
        var call = CallOf(function, 1);
        switch (Between(0, 2))
        {
            case 0:
                return Do($"print({call.Text})", scope => scope.Machine.Print((object?[])call.Value(scope)!));
            case 1:
                return Do($"print(({call.Text}), {call.Text})", scope => scope.Machine.Print([((object?[])call.Value(scope)!)[0], .. (object?[])call.Value(scope)!]));
            default:
                var variables = new List<Variable>();
                foreach (var result in function.Results)
                {
                    var name = NewVariable(result);
                    while (variables.Any(variable => variable.Name == name.Name)) name = new Variable(Unique("r"), result);
                    variables.Add(name);
                }

                foreach (var variable in variables) _names.Add(variable);
                return Do($"local {string.Join(", ", variables.Select(variable => variable.Name))} = {call.Text}", scope =>
                {
                    var values = (object?[])call.Value(scope)!;
                    for (var index = 0; index < variables.Count; index++) scope.Declare(variables[index], values[index]);
                });
        }
    }

    private Statement If(int depth)
    {
        var branches = Enumerable.Range(0, Between(1, 3)).Select(_ => (Condition: Expression(Kind.Flag, 1), Body: Block(depth))).ToList();
        var otherwise = Chance(2) ? Block(depth) : null;
        var text = string.Join("\n", branches.Select((branch, index) => $"{(index == 0 ? "if" : "elseif")} {branch.Condition.Text} then\n{branch.Body.Indented}"));
        return new Statement($"{text}{(otherwise == null ? "" : $"\nelse\n{otherwise.Indented}")}\nend", scope =>
        {
            foreach (var (condition, body) in branches)
                if (Machine.IsTrue(condition.Value(scope))) return RunIn(body, scope);
            return otherwise == null ? Flow.Next : RunIn(otherwise, scope);
        });
    }

    private Statement Do(int depth)
    {
        var body = Block(depth);
        return new Statement($"do\n{body.Indented}\nend", scope => RunIn(body, scope));
    }

    private Statement LoopBody(int depth, params Variable[] variables) => Within(_around with { InLoop = true, CanDefer = false }, () =>
    {
        foreach (var variable in variables) _names.Add(variable);
        return InBlock(() => Body(depth));
    });

    /// <summary>Runs <paramref name="body"/> once and says whether the loop goes on.</summary>
    private static bool Pass(Statement body, Scope scope, ref Flow end)
    {
        scope.Machine.Step();
        switch (RunIn(body, scope))
        {
            case Flow.Return:
                end = Flow.Return;
                return false;
            case Flow.Break:
                return false;
            default:
                return true;
        }
    }

    /// <summary>A loop with a counter of its own that nothing inside changes, so it ends.</summary>
    private Statement While(int depth)
    {
        var counter = new Variable(Unique("round"), Kind.Number);
        var limit = Between(1, 4);
        _names.Add(counter);
        var condition = Expression(Kind.Flag, 2);
        var body = LoopBody(depth);
        return new Statement($"local mut {counter.Name} = 0\nwhile {counter.Name} < {limit} and {condition.In(Level.Compare)} do\n    {counter.Name}++\n{body.Indented}\nend", scope =>
        {
            scope.Declare(counter, 0L);
            var end = Flow.Next;
            while ((long)scope[counter]! < limit && Machine.IsTrue(condition.Value(scope)))
            {
                scope[counter] = (long)scope[counter]! + 1;
                if (!Pass(body, scope, ref end)) break;
            }

            return end;
        });
    }

    /// <summary>A loop whose condition reads a variable of its body.</summary>
    private Statement Repeat(int depth)
    {
        var counter = new Variable(Unique("round"), Kind.Number);
        var last = new Variable(Unique("last"), Kind.Flag);
        var limit = Between(1, 4);
        _names.Add(counter);
        var (done, body) = Within(_around with { InLoop = true, CanDefer = false }, () =>
        {
            var condition = Expression(Kind.Flag, 2);
            _names.Add(last);
            return (condition, Body(depth));
        });
        return new Statement($"local mut {counter.Name} = 0\nrepeat\n    {counter.Name}++\n    local {last.Name} = {counter.Name} >= {limit} or {done.In(Level.And)}\n{body.Indented}\nuntil {last.Name}", scope =>
        {
            scope.Declare(counter, 0L);
            while (true)
            {
                scope.Machine.Step();
                var inner = scope.Inner();
                scope[counter] = (long)scope[counter]! + 1;
                inner.Declare(last, (long)scope[counter]! >= limit || Machine.IsTrue(done.Value(inner)));
                var flow = body.Run(inner);
                if (flow == Flow.Return) return Flow.Return;
                if (flow == Flow.Break || Machine.IsTrue(inner[last])) return Flow.Next;
            }
        });
    }

    private Statement For(int depth)
    {
        var variable = NewVariable(Kind.Number);
        var (first, last, step) = (Expression(Kind.Number, 2), Expression(Kind.Number, 2), Pick([1L, 1, 2, -1]));
        if (first.IsVariable && last.Acts) first = Constant("1", 1L);
        var isRange = Chance(3);
        if (isRange) step = 1;
        var (from, to) = (first.In(Level.Multiplicative), last.In(Level.Multiplicative));
        var body = LoopBody(depth, variable);
        var head = isRange ? $"for {variable.Name} in {from} % 5 .. {to} % 5 do" : $"for {variable.Name} = {from} % 5, {to} % 5{(step == 1 ? "" : $", {step}")} do";
        return new Statement($"{head}\n{body.Indented}\nend", scope =>
        {
            var end = Flow.Next;
            var (start, limit) = (Machine.Modulo((long)first.Value(scope)!, 5), Machine.Modulo((long)last.Value(scope)!, 5));
            for (var value = start; step > 0 ? value <= limit : value >= limit; value += step)
            {
                var inner = scope.Inner();
                inner.Declare(variable, value);
                if (!Pass(body, inner, ref end)) break;
            }

            return end;
        });
    }

    private Statement? ForEach(int depth)
    {
        var lists = _names.Visible.Where(variable => variable.Kind is Kind.List).ToList();
        if (lists.Count == 0 || !Has("ipairs")) return null;

        var list = Pick(lists);
        var index = NewVariable(Kind.Number);
        var item = NewVariable(((Kind.List)list.Kind).Item);
        if (item.Name == index.Name) item = new Variable(Unique("v"), item.Kind);
        var body = LoopBody(depth, index, item);
        return new Statement($"for {index.Name}, {item.Name} in ipairs({list.Name}) do\n{body.Indented}\nend", scope =>
        {
            var end = Flow.Next;
            var items = (List<object?>)scope[list]!;
            for (var position = 0; position < items.Count; position++)
            {
                var inner = scope.Inner();
                inner.Declare(index, (long)position);
                inner.Declare(item, items[position]);
                if (!Pass(body, inner, ref end)) break;
            }

            return end;
        });
    }

    private sealed record Arm<T>(string Pattern, Func<object?, bool> Accepts, Variable? Bound, Fragment? Guard, T Result);

    /// <summary>A value to match and its arms, the last of which takes everything.</summary>
    private (Fragment Subject, List<Arm<T>> Arms) Arms<T>(int depth, Func<T> write)
    {
        var kind = Pick([Kind.Number, Kind.Text, new Kind.Optional(Pick([Kind.Number, Kind.Text])), .. _enums.Select(shape => (Kind)new Kind.Choice(shape))]);
        var subject = Expression(kind, depth + 1);
        var arms = new List<Arm<T>>();
        var used = new HashSet<string>();
        for (var count = Between(1, 3); count > 0; count--)
        {
            if (kind is Kind.Optional optional && Chance(2))
            {
                arms.Add(InBlock(() =>
                {
                    var bound = NewVariable(optional.Inner);
                    _names.Add(bound);
                    return new Arm<T>($"{bound.Name}: {optional.Inner.Written}", value => value != null, bound, Expression(Kind.Flag, 2), write());
                }));
                continue;
            }

            var pattern = Literal(kind is Kind.Optional { Inner: var inner } ? inner : kind);
            if (!used.Add(pattern.Text)) continue;

            var expected = pattern.Value(null!);
            var guard = Chance(4) ? Expression(Kind.Flag, 2) : null;
            if (guard != null) used.Remove(pattern.Text);
            arms.Add(new Arm<T>(pattern.Text, value => Machine.AreEqual(value, expected), null, guard, InBlock(write)));
        }

        arms.Add(new Arm<T>("_", _ => true, null, null, InBlock(write)));
        return (subject, arms);
    }

    private static (Arm<T>? Arm, Scope Scope) Chosen<T>(Fragment subject, List<Arm<T>> arms, Scope scope)
    {
        var value = subject.Value(scope);
        foreach (var arm in arms)
        {
            if (!arm.Accepts(value)) continue;

            var inner = scope.Inner();
            if (arm.Bound != null) inner.Declare(arm.Bound, value);
            if (arm.Guard == null || Machine.IsTrue(arm.Guard.Value(inner))) return (arm, inner);
        }

        return (null, scope);
    }

    private Statement MatchStatement(int depth)
    {
        var (subject, arms) = Arms(1, () => Body(depth));
        var written = arms.Select(arm => $"    case {arm.Pattern}{(arm.Guard == null ? "" : $" when {arm.Guard.Text}")} then\n{new Statement(arm.Result.Indented, arm.Result.Run).Indented}");
        return new Statement($"match {subject.Text}\n{string.Join("\n", written)}\nend", scope =>
        {
            var (arm, inner) = Chosen(subject, arms, scope);
            return arm == null ? Flow.Next : arm.Result.Run(inner);
        });
    }

    private Statement Try(int depth)
    {
        var protectedPart = _around with { InLoop = false, CanDefer = false, CanRaise = true, Raised = () => { } };
        var body = Within(protectedPart, () => Body(depth));
        var problem = NewVariable(Kind.Unknown);
        var isPrinting = Has("print");
        var handler = Within(_around with { InLoop = false, CanDefer = false }, () =>
        {
            _names.Add(problem);
            return InBlock(() => Body(depth));
        });
        var last = Chance(2) ? Within(_around with { InLoop = false, CanDefer = false, CanRaise = false, Results = null }, () => Body(depth)) : null;
        var caught = isPrinting ? $"    print({problem.Name})\n" : "";
        return new Statement($"try\n{body.Indented}\ncatch ({problem.Name})\n{caught}{handler.Indented}{(last == null ? "" : $"\nfinally\n{last.Indented}")}\nend", scope =>
        {
            try
            {
                try
                {
                    return RunIn(body, scope);
                }
                catch (RaisedError error)
                {
                    if (isPrinting) scope.Machine.Print([error.Value]);
                    return RunIn(handler, scope);
                }
            }
            finally
            {
                if (last != null) RunIn(last, scope);
            }
        });
    }

    private Statement Guard(int depth)
    {
        var condition = Expression(Kind.Flag, 1);
        var results = _around.Results!;
        if (results.Count != 1) return If(depth);

        var value = Expression(results[0], 1);
        return new Statement($"guard {condition.Text} else {Fragment.List([value])}", scope =>
        {
            if (Machine.IsTrue(condition.Value(scope))) return Flow.Next;
            scope.Call.Results = [value.Value(scope)];
            return Flow.Return;
        });
    }

    private Statement? Defer(int depth)
    {
        var inside = _around with { InLoop = false, CanDefer = false, CanRaise = false, Results = null };
        if (Chance(2))
        {
            var body = Within(inside, () => Body(depth));
            return Do($"defer do\n{body.Indented}\nend", scope => scope.Call.Deferred.Push(() => RunIn(body, scope)));
        }

        var values = Within(inside, () => Enumerable.Range(0, Between(1, 2)).Select(_ => Expression(SimpleKind(), 2)).ToList());
        return Do($"defer print({Fragment.List(values)})", scope =>
        {
            var arguments = values.Select(value => value.Value(scope)).ToList();
            scope.Call.Deferred.Push(() => scope.Machine.Print(arguments));
        });
    }

    /// <summary>A variable that may be nil, used where a check has ruled that out.</summary>
    private Statement? Narrowing(int depth)
    {
        var candidates = _names.Visible.Where(variable => variable is { IsMutable: false, Kind: Kind.Optional }).ToList();
        if (candidates.Count == 0) return null;

        var variable = Pick(candidates);
        var inner = ((Kind.Optional)variable.Kind).Inner;
        var body = InBlock(() =>
        {
            var narrowed = new Variable(variable.Name, inner);
            _names.Add(narrowed);
            var statements = Body(depth);
            return statements with
            {
                Run = scope =>
                {
                    scope.Declare(narrowed, scope[variable]);
                    return statements.Run(scope);
                },
            };
        });
        var check = Pick([$"{variable.Name} ~= nil", $"{variable.Name} is {inner.Written}", variable.Name]);
        return new Statement($"if {check} then\n{body.Indented}\nend", scope => scope[variable] == null ? Flow.Next : RunIn(body, scope));
    }

    private Statement? LocalFunction() => _around.Order == int.MaxValue ? FunctionDeclaration("local function") : null;
}
