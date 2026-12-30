using Nebra.Compiler.Passes;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    /// <summary>
    /// One overload a dispatcher can pick: its signature and the Lua function holding it, which is
    /// given <paramref name="Receiver"/>, <c>self</c> or nothing, before the arguments. The one that
    /// <paramref name="IsFallback"/> gets the calls that fit no overload, and one that <paramref name="TakesMissing"/> values those without a value it asks for.
    /// </summary>
    private sealed record OverloadBranch(FunctionType Function, bool HasSelf, string Callee, string Receiver, bool IsFallback = false, bool TakesMissing = false);

    /// <summary>What the tests of a dispatcher look at, so it only names what they use.</summary>
    private sealed class DispatcherArguments(LuaGenerator gen)
    {
        private readonly string _count = gen.InternalName("__n");

        /// <summary>The number of arguments, without the callback of an <c>await</c> where <see cref="Callback"/> has it.</summary>
        public string Count
        {
            get
            {
                IsCounted = true;
                return _count;
            }
        }

        public string Callback { get; } = gen.InternalName("__done");

        public bool IsCounted { get; private set; }

        /// <summary>The names of the arguments from the first to the last one used.</summary>
        public List<string> Names { get; } = [];

        public string At(int position)
        {
            while (Names.Count <= position) Names.Add(gen.InternalName($"__a{Names.Count + 1}"));
            return Names[position];
        }
    }

    /// <summary>
    /// Writes a function starting with <paramref name="header"/> that calls the first of
    /// <paramref name="branches"/> whose parameters fit the arguments it receives, in the order
    /// <see cref="DispatchOrder"/> gives. Arguments beyond the parameters of an overload do not
    /// keep it from being called, as Lua drops them.
    /// </summary>
    private void EmitOverloadDispatcher(string header, string name, List<OverloadBranch> branches) =>
        EmitOrderedDispatcher(header, name, OverloadOrder.Sort(branches, branch => branch.Function, branch => branch.HasSelf));

    /// <summary>Writes a dispatcher like <see cref="EmitOverloadDispatcher"/> that tries <paramref name="ordered"/> in the order they are given.</summary>
    private void EmitOrderedDispatcher(string header, string name, List<OverloadBranch> ordered)
    {
        var overloads = ordered.ConvertAll(branch => new DispatchedOverload(branch.Function, branch.HasSelf, ctx.Types, branch.TakesMissing));
        var placesCallback = CallbacksDiffer(overloads);
        var arguments = new DispatcherArguments(_gen);

        var fallback = ordered.FindIndex(branch => branch.IsFallback);
        var order = WithoutFallback(DispatchOrder.Of(overloads), ordered, overloads, fallback);
        var tested = new List<(string? Condition, string Call)>();
        foreach (var (position, branch) in order.Index())
        {
            var later = order.Skip(position + 1).Select(other => other.Overload).Append(fallback).Where(other => other >= 0 && ordered[other].Callee != ordered[branch.Overload].Callee)
                .Distinct().Select(other => overloads[other]).ToList();
            tested.Add((BranchCondition(overloads, branch, later, arguments), CallOf(ordered[branch.Overload], overloads[branch.Overload], placesCallback, arguments)));
            if (tested[^1].Condition == null) break;
        }

        if (fallback >= 0 && tested[^1].Condition != null) tested.Add((null, CallOf(ordered[fallback], overloads[fallback], placesCallback, arguments)));

        _gen.Write(header);
        WriteFunction("...", () =>
        {
            if (placesCallback)
                _gen.WriteStatement($"local {string.Join(", ", arguments.Names.Prepend(arguments.Callback).Prepend(arguments.Count))} = {_gen.GetCallbackArgumentHelper()}(...)");
            else
            {
                if (arguments.IsCounted) _gen.WriteStatement($"local {arguments.Count} = {_gen.Global("select")}(\"#\", ...)");
                if (arguments.Names.Count > 0) _gen.WriteStatement($"local {string.Join(", ", arguments.Names)} = ...");
            }

            EmitBranches(tested);
            if (tested[^1].Condition != null)
                _gen.WriteStatement($"{_gen.Global("error")}({LuaString.Quote($"no overload of '{SourceNameOf(name)}' takes these arguments")}, 2)");
        });
        _gen.EndStatement();
    }

    /// <summary>
    /// The branches of <paramref name="order"/> without those that call the same function as the
    /// <paramref name="fallback"/>, which gets their arguments anyway, unless another one behind them would take some.
    /// </summary>
    private static List<DispatchOrder.Branch> WithoutFallback(List<DispatchOrder.Branch> order, List<OverloadBranch> ordered, List<DispatchedOverload> overloads, int fallback)
    {
        if (fallback < 0) return order;

        var kept = new List<DispatchOrder.Branch>();
        foreach (var branch in Enumerable.Reverse(order))
        {
            var isNeeded = ordered[branch.Overload].Callee != ordered[fallback].Callee
                || kept.Exists(later => ordered[later.Overload].Callee != ordered[fallback].Callee && overloads[branch.Overload].MayShareCallsWith(overloads[later.Overload], branch.Part, later.Part));
            if (isNeeded) kept.Insert(0, branch);
        }

        return kept;
    }

    /// <summary>Writes the calls behind their conditions. One without a condition is the last.</summary>
    private void EmitBranches(List<(string? Condition, string Call)> branches)
    {
        if (branches[0].Condition == null)
        {
            _gen.WriteStatement("return " + branches[0].Call);
            return;
        }

        for (var i = 0; i < branches.Count; i++)
        {
            _gen.BeginBlock(branches[i].Condition is { } condition ? $"{(i == 0 ? "if" : "elseif")} {condition} then" : "else");
            _gen.WriteStatement("return " + branches[i].Call);
            _gen.Dedent();
        }

        _gen.WriteStatement("end");
    }

    /// <summary>
    /// Whether the callback an <c>await</c> puts behind the arguments belongs to another place for
    /// some of the async <paramref name="overloads"/> than for others. The one awaiting may not know
    /// which of them it calls, so the dispatcher has to put it there.
    /// </summary>
    private static bool CallbacksDiffer(List<DispatchedOverload> overloads) =>
        overloads.Any(overload => overload.TakesCallback)
        && overloads.Where(overload => overload.IsAsync).Select(overload => overload.IsVararg ? -1 : overload.Parameters.Count).Distinct().Count() > 1;

    private static string CallOf(OverloadBranch branch, DispatchedOverload overload, bool placesCallback, DispatcherArguments arguments)
    {
        if (!placesCallback || !overload.TakesCallback) return $"{branch.Callee}({branch.Receiver}...)";

        var callback = $"{arguments.Callback} or {arguments.At(overload.Parameters.Count)}";
        return $"{branch.Callee}({branch.Receiver}{string.Join(", ", overload.Parameters.Select((_, position) => arguments.At(position)).Append(callback))})";
    }

    /// <summary>The name of a function as the source has it, which for an operator is not the name of its method.</summary>
    private static string SourceNameOf(string name) => InferTypesPass.OperatorSymbol(name) is var symbol && symbol != name ? "operator " + symbol : name;

    /// <summary>
    /// What has to be true of the arguments for a branch to be taken, or <c>null</c> when it takes any.
    /// Objects one of the overloads tested <paramref name="later"/> asks for are not taken for a plain table.
    /// </summary>
    private string? BranchCondition(List<DispatchedOverload> overloads, DispatchOrder.Branch branch, List<DispatchedOverload> later, DispatcherArguments arguments)
    {
        var overload = overloads[branch.Overload];
        var conditions = new List<string>();
        var isCounted = overload.Required == 0;
        for (var position = 0; position < overload.Parameters.Count; position++)
        {
            var type = overload.TakesMissing && !later.Exists(other => other.TakesNilAt(position)) ? overload.DeclaredAt(position) : overload.Parameters[position];
            if (RuntimeValues.TakesAnything(type)) continue;

            var others = overloads.Where(other => other != overload).Select(other => other.TypeInCallsOf(overload, position)).OfType<Type>().ToList();
            var left = later.Where(other => other != overload && other.MayTakeCallsOf(overload, DispatchPart.Fitting, DispatchPart.Fitting))
                .Select(other => other.TypeAt(position)).OfType<Type>().SelectMany(RuntimeValues.MembersOf).DistinctBy(other => other.ID).ToList();
            var argument = arguments.At(position);
            var check = ArgumentCheck(type, argument, others, left);
            var takesNil = RuntimeValues.MayBe(type, "nil");
            conditions.Add(overload.MayLeaveOut(position) && !takesNil ? $"({argument} == nil or {check})" : check);
            isCounted |= position == overload.Required - 1 && !takesNil;
        }

        if (VarargsCondition(overloads, overload, later) is { } varargs) conditions.Add(varargs);
        if (CountCondition(overload, branch.Part, isCounted, arguments) is { } count) conditions.Insert(0, count);
        return conditions.Count == 0 ? null : string.Join(" and ", conditions);
    }

    /// <summary>
    /// The test of the arguments behind the parameters of <paramref name="overload"/>, if any. It is
    /// only needed where another overload with varargs is tried <paramref name="later"/> and may be
    /// meant instead: the last one catches whatever the others do not.
    /// </summary>
    private string? VarargsCondition(List<DispatchedOverload> overloads, DispatchedOverload overload, List<DispatchedOverload> later)
    {
        if (overload.VarargType is not { } type || RuntimeValues.TakesAnything(type)) return null;
        if (!later.Any(other => other != overload && other.IsVararg && other.MayTakeCallsOf(overload, DispatchPart.Fitting, DispatchPart.Fitting))) return null;

        var value = _gen.InternalName("__a");
        var check = ArgumentCheck(type, value, TypesBehind(overloads), TypesBehind(later));
        if (overload.IsAsync) check += $" or {_gen.Global("type")}({value}) == \"function\"";
        return $"{_gen.GetVarargsCheckHelper()}({overload.Parameters.Count + 1}, function({value}) return {check} end, ...)";

        List<Type> TypesBehind(List<DispatchedOverload> others) => others
            .Where(other => other != overload)
            .SelectMany(other => other.Parameters.Skip(overload.Parameters.Count).Append(other.VarargType).OfType<Type>())
            .SelectMany(RuntimeValues.MembersOf).DistinctBy(other => other.ID).ToList();
    }

    /// <summary>
    /// The test of <paramref name="argument"/> for a <paramref name="type"/>, as precise as it takes
    /// to tell it from the types <paramref name="others"/> have there. An object is a table as well,
    /// so where a later branch asks for one, <paramref name="left"/> being the types those take, it
    /// must not end up here for a list, a map or a struct type whose fields it does not have. Where a later
    /// one takes <c>table</c>, every object is left to that.
    /// </summary>
    private string ArgumentCheck(Type type, string argument, List<Type> others, List<Type> left)
    {
        var precise = others.Any(other => RuntimeValues.MayBe(other, "table"));
        var testsLiterals = others.Any(other => RuntimeValues.NeedsValueTest(type, other));
        var objects = left.Where(other => other is ClassType or InterfaceType && RuntimeValues.LuaTypeOf(other) != null).ToList();
        var isBesideTable = left.Any(other => other is TableMapType { IsTable: true });
        var checks = RuntimeValues.MembersOf(type).Select(CheckOf).Distinct().ToList();
        return checks is [var only] ? only : $"({string.Join(" or ", checks)})";

        string CheckOf(Type member)
        {
            if (RuntimeValues.IsPlainTable(member) && (objects.Count > 0 || isBesideTable || left.Any(RuntimeValues.TakesAnything)) || member is StructType && isBesideTable)
                return $"{_gen.GetTypeOfHelper()}({argument}) == \"table\"";

            var check = RuntimeCheck(member, argument, precise, testsLiterals)!;
            var mistaken = member is StructType shape ? objects.Where(other => RuntimeValues.LacksFieldsOf(other, shape)) : [];
            return string.Join(" and not ", mistaken.Select(other => RuntimeCheck(other, argument, precise: true)).Prepend(check));
        }
    }

    /// <summary>
    /// The test of the number of arguments a branch needs, if any. <paramref name="isCounted"/>
    /// tells that there cannot be too few of them, as the last one required is tested for its type.
    /// </summary>
    private string? CountCondition(DispatchedOverload overload, DispatchPart part, bool isCounted, DispatcherArguments arguments)
    {
        var most = overload.Parameters.Count;
        if (part == DispatchPart.Exceeding) return $"{arguments.Count} > {most}";
        if (part == DispatchPart.All) return isCounted ? null : $"{arguments.Count} >= {overload.Required}";

        var fitting = overload.Required == most ? $"{arguments.Count} == {most}"
            : isCounted ? $"{arguments.Count} <= {most}"
            : $"{arguments.Count} >= {overload.Required} and {arguments.Count} <= {most}";
        return overload.TakesCallback
            ? $"({fitting} or {arguments.Count} == {most + 1} and {_gen.Global("type")}({arguments.At(most)}) == \"function\")"
            : fitting;
    }
}
