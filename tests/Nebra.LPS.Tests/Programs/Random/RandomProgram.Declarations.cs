namespace Nebra.LPS.Tests.Programs.Random;

internal sealed partial class RandomProgram
{
    private Statement EnumDeclaration()
    {
        var isText = Chance(2);
        var members = new List<(string Name, object Value)>();
        var written = new List<string>();
        var next = 0L;
        foreach (var name in new[] { "First", "Second", "Third", "end_", "Last" }.Take(Between(2, 5)))
        {
            if (isText)
            {
                members.Add((name, $"{name.ToLowerInvariant()} value"));
                written.Add($"    {name} = \"{name.ToLowerInvariant()} value\"");
                continue;
            }

            var hasValue = Chance(3);
            if (hasValue) next += Between(1, 20);
            members.Add((name, next));
            written.Add(hasValue ? $"    {name} = {next}" : $"    {name}");
            next++;
        }

        var shape = new EnumShape(Unique("Choice"), members);
        _enums.Add(shape);
        return new Statement($"export enum {shape.Name}\n{string.Join("\n", written)}\nend", _ => Flow.Next);
    }

    private Statement FunctionDeclaration(string head)
    {
        var hasRest = Chance(5);
        var parameters = NewParameters(Between(0, 3), !hasRest);
        var results = Enumerable.Range(0, Chance(3) ? 2 : 1).Select(_ => Pick([SimpleKind(), SimpleKind(), new Kind.Optional(Kind.Number)])).ToList();
        var rest = hasRest ? new Variable(Unique("rest"), new Kind.List(Kind.Number)) : null;
        var function = new FunctionShape(Unique("f"), 0, parameters, results) { Rest = rest == null ? null : Kind.Number };
        var around = new Surroundings { Results = results, CanDefer = Chance(3), CanRaise = Chance(3), Raised = () => function.Raises = true };
        var body = Within(around, () => FunctionBody(function, rest));

        var written = parameters.Select(Written).Concat(rest == null ? [] : [$"...{rest.Name}: number"]);
        var types = results.Count == 1 ? results[0].Written : $"({string.Join(", ", results.Select(result => result.Written))})";
        _names.Add(function);
        return Do($"{head} {function.Name}({string.Join(", ", written)}): {types}\n{body.Indented}\nend",
            scope => scope.Declare(function.Variable, Closure(scope, [.. parameters.Select(parameter => parameter.Variable), .. rest == null ? [] : new[] { rest }], body)));
    }

    private static string Written(Parameter parameter) =>
        $"{parameter.Variable.Name}: {parameter.Variable.Kind.Written}{(parameter.DefaultText == null ? "" : $" = {parameter.DefaultText}")}";

    private List<Parameter> NewParameters(int count, bool mayHaveDefaults = true)
    {
        return InBlock(() =>
        {
            var parameters = new List<Parameter>();
            var hasDefaults = false;
            for (var index = 0; index < count; index++)
            {
                var kind = hasDefaults ? SimpleKind() : Pick([SimpleKind(), SimpleKind(), new Kind.List(Kind.Number), new Kind.Optional(Kind.Number)]);
                hasDefaults |= mayHaveDefaults && kind is Kind.NumberKind or Kind.TextKind && Chance(4);
                var variable = NewVariable(kind, isMutable: kind is not Kind.List && Chance(3));
                _names.Add(variable);
                var constant = hasDefaults ? Literal(kind) : null;
                parameters.Add(new Parameter(variable, constant?.Text, constant?.Value(null!)));
            }

            return parameters;
        });
    }

    /// <summary>Statements that end with a return, with the parameters in the same block as in Lua.</summary>
    private Statement FunctionBody(FunctionShape function, Variable? rest = null)
    {
        foreach (var parameter in function.Parameters) _names.Add(parameter.Variable);
        if (rest != null) _names.Add(rest);
        var statements = new List<Statement>();
        for (var count = Between(0, 4); count > 0; count--) statements.Add(Any(1));
        statements.Add(Return(function.Results));
        return Statement.Block(statements);
    }

    /// <summary>What calls run: the body in a scope of its own, then what it has deferred, the last first.</summary>
    private static Body Closure(Scope scope, List<Variable> parameters, Statement body) => arguments =>
    {
        scope.Machine.Step();
        var inner = scope.Function();
        for (var index = 0; index < parameters.Count; index++) inner.Declare(parameters[index], arguments[index]);
        try
        {
            body.Run(inner);
        }
        finally
        {
            while (inner.Call.Deferred.TryPop(out var deferred)) deferred();
        }

        return inner.Call.Results;
    };

    private Statement ClassDeclaration()
    {
        var parent = _classes.Count > 0 && Chance(2) ? Pick(_classes) : null;
        var shape = new ClassShape(Unique("Thing"), parent);
        var lines = new List<string>();
        var starts = new List<Action<Scope>>();
        var self = new Variable("self", new Kind.Thing(shape));

        var defaults = new List<(Variable Field, object? Value)>();
        for (var count = Between(1, 3); count > 0; count--)
        {
            var field = new Variable(Unique("field"), Pick([Kind.Number, Kind.Text, Kind.Flag, new Kind.Optional(Kind.Number)]));
            var value = Literal(field.Kind);
            shape.OwnFields.Add(field);
            defaults.Add((field, value.Value(null!)));
            lines.Add($"{field.Name}: {field.Kind.Written} = {value.Text}");
        }

        if (Chance(3))
        {
            var counter = new Variable(Unique("counter"), Kind.Number);
            shape.Counter = counter;
            starts.Add(scope => scope.Machine.Statics[counter] = 0L);
            lines.Add($"static {counter.Name}: number = 0");
        }

        lines.Add("");
        lines.Add(Constructor(shape, self, defaults, starts));
        for (var count = Between(1, 3); count > 0; count--)
        {
            var inherited = parent?.Methods.Where(method => !method.Name.StartsWith("__", StringComparison.Ordinal) && shape.OwnMethods.All(own => own.Name != method.Name)).ToList() ?? [];
            lines.Add(inherited.Count > 0 && Chance(2) ? Method(shape, self, starts, Pick(inherited)) : Method(shape, self, starts, null));
        }

        if (Chance(3)) lines.Add(Getter(shape, self, starts));
        if (Chance(2)) lines.Add(TextOf(shape, self, starts));
        if (Chance(3) && shape.Line.All(ancestor => !ancestor.HasAddition)) lines.Add(AdditionOf(shape, self, starts));

        _classes.Add(shape);
        var members = string.Join("\n", lines.Select(line => new Statement(line, _ => Flow.Next).Indented));
        return Do($"export class {shape.Name}{(parent == null ? "" : $" extends {parent.Name}")}\n{members}\nend", scope => starts.ForEach(start => start(scope)));
    }

    private string Constructor(ClassShape shape, Variable self, List<(Variable Field, object? Value)> defaults, List<Action<Scope>> starts)
    {
        var parent = shape.Parent;
        if (Chance(3))
        {
            shape.ConstructorParameters.AddRange(parent?.ConstructorParameters ?? []);
            shape.Construct = (instance, arguments) =>
            {
                parent?.Construct(instance, arguments);
                foreach (var (field, value) in defaults) instance.Fields[field] = value;
            };
            return "";
        }

        return Within(new Surroundings { Self = self, Order = 0 }, () =>
        {
            var parameters = InBlock(() =>
            {
                var variables = new List<Variable>();
                for (var count = Between(0, 2); count > 0; count--)
                {
                    variables.Add(NewVariable(SimpleKind()));
                    _names.Add(variables[^1]);
                }

                return variables;
            });
            foreach (var parameter in parameters) _names.Add(parameter);
            shape.ConstructorParameters.AddRange(parameters.Select(parameter => parameter.Kind));
            var super = parent?.ConstructorParameters.Select(kind => Expression(kind, 2)).ToList();
            var assigned = shape.OwnFields.Where(_ => Chance(2)).Select(field => (Field: field, Value: Expression(field.Kind, 1))).ToList();

            starts.Add(scope => shape.Construct = (instance, arguments) =>
            {
                var inner = scope.Function();
                for (var index = 0; index < parameters.Count; index++) inner.Declare(parameters[index], arguments[index]);
                parent?.Construct(instance, super!.Select(argument => argument.Value(inner)).ToArray());
                foreach (var (field, value) in defaults) instance.Fields[field] = value;
                foreach (var (field, value) in assigned) instance.Fields[field] = value.Value(inner);
            });
            var lines = assigned.Select(entry => $"    self.{entry.Field.Name} = {entry.Value.Text}").ToList();
            if (super != null) lines.Insert(0, $"    super({Fragment.List(super)})");
            return $"constructor({string.Join(", ", parameters.Select(parameter => $"{parameter.Name}: {parameter.Kind.Written}"))})\n{string.Join("\n", lines)}\nend\n";
        });
    }

    /// <summary>A new method, or one that replaces <paramref name="overridden"/> and may call it.</summary>
    private string Method(ClassShape shape, Variable self, List<Action<Scope>> starts, FunctionShape? overridden)
    {
        var method = overridden == null
            ? new FunctionShape(Unique("method"), _declared, NewParameters(Between(0, 2)), [SimpleKind()])
            : new FunctionShape(overridden.Name, overridden.Order, [.. overridden.Parameters.Select(parameter => parameter with { Variable = new Variable(parameter.Variable.Name, parameter.Variable.Kind) })], overridden.Results);
        var body = Within(new Surroundings { Results = method.Results, CanDefer = Chance(4), Self = self, Order = method.Order }, () =>
        {
            _names.Add(self);
            if (overridden == null || Chance(3)) return FunctionBody(method);

            var before = NewVariable(overridden.Results[0]);
            while (method.Parameters.Any(parameter => parameter.Variable.Name == before.Name)) before = new Variable(Unique("v"), before.Kind);
            var arguments = string.Join(", ", method.Parameters.Select(parameter => parameter.Variable.Name));
            _names.Add(before);
            var rest = FunctionBody(method);
            return new Statement($"local {before.Name} = super:{method.Name}({arguments})\n{rest.Text}", scope =>
            {
                scope.Declare(before, overridden.Run([scope[self], .. method.Parameters.Select(parameter => scope[parameter.Variable])])[0]);
                return rest.Run(scope);
            });
        });

        shape.OwnMethods.Add(method);
        starts.Add(scope => method.Run = Closure(scope, [self, .. method.Parameters.Select(parameter => parameter.Variable)], body));
        return $"{(overridden == null ? "" : "override ")}function {method.Name}({string.Join(", ", method.Parameters.Select(Written))}): {method.Results[0].Written}\n{body.Indented}\nend\n";
    }

    private string Getter(ClassShape shape, Variable self, List<Action<Scope>> starts)
    {
        var getter = new FunctionShape(Unique("getter"), _declared, [], [SimpleKind()]);
        var body = Within(new Surroundings { Results = getter.Results, Self = self, Order = getter.Order }, () =>
        {
            _names.Add(self);
            return FunctionBody(getter);
        });
        shape.OwnGetters.Add(getter);
        starts.Add(scope => getter.Run = Closure(scope, [self], body));
        return $"get {getter.Name}(): {getter.Results[0].Written}\n{body.Indented}\nend\n";
    }

    private string TextOf(ClassShape shape, Variable self, List<Action<Scope>> starts)
    {
        var method = new FunctionShape("__tostring", 0, [], [Kind.Text]);
        var body = Within(new Surroundings { Results = method.Results, Self = self, Order = 0 }, () =>
        {
            _names.Add(self);
            return Return(method.Results);
        });
        shape.HasText = true;
        shape.OwnMethods.Add(method);
        starts.Add(scope => method.Run = Closure(scope, [self], body));
        return $"{(shape.Parent?.Line.Any(ancestor => ancestor.HasText) == true ? "override " : "")}function __tostring(): string\n{body.Indented}\nend\n";
    }

    /// <summary>An operator that gives its left operand after adding a number of the right one to it.</summary>
    private static string AdditionOf(ClassShape shape, Variable self, List<Action<Scope>> starts)
    {
        var numbers = shape.Fields.Where(field => field.Kind == Kind.Number).ToList();
        shape.HasAddition = true;
        var method = new FunctionShape("__add", 0, [new Parameter(new Variable("other", self.Kind))], [self.Kind]);
        shape.OwnMethods.Add(method);
        starts.Add(_ => method.Run = arguments =>
        {
            var (left, right) = ((Instance)arguments[0]!, (Instance)arguments[1]!);
            foreach (var field in numbers) left.Fields[field] = Bounded((long)left.Fields[field]! + (long)right.Fields[field]!);
            return [left];
        });
        var lines = numbers.Select(field => $"    self.{field.Name} = self.{field.Name} + other.{field.Name}\n");
        return $"operator +(other: {shape.Name}): {shape.Name}\n{string.Concat(lines)}    return self\nend\n";
    }
}
