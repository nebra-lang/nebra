using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// An overload of a method that a dispatcher of its class tries: with the arguments its <paramref name="Signature"/>
/// takes, which is that of an interface for the calls that promises. <paramref name="IsFallback"/> marks the overload
/// that callers knowing no other mean, which gets the calls that fit none, and <paramref name="TakesMissing"/> tells that a
/// missing value belongs to it as well, whatever its parameters say.
/// </summary>
internal sealed record MethodRoute(FunctionType Signature, bool HasSelf, VisibleOverload Overload, bool IsFallback = false, bool TakesMissing = false)
{
    public DispatchedOverload Dispatched(TypeTable types) => new(Signature, HasSelf, types, TakesMissing);

    /// <summary>Whether both run the same overload, which a generic class shows with other types.</summary>
    public bool RunsAs(MethodRoute other) => Runs(other.Overload);

    /// <summary>Whether <paramref name="overload"/> is the one that runs.</summary>
    public bool Runs(VisibleOverload overload) => Overload.Owner.Definition == overload.Owner.Definition && Overload.Index == overload.Index;
}

/// <summary>
/// Where the calls of a method with several overloads go that do not say which one they mean. Code that knows the
/// object by a base class or an interface uses the plain name of the method and means the overload it knows. So that
/// name tries them in the order they became known: the one method of the first class that has it, those the interfaces
/// promise, and then the others, a base class before the ones extending it. A caller that knows the class but not the
/// types of its arguments wants the best one instead, in the order of <see cref="OverloadOrder"/>.
/// </summary>
internal static class MethodRoutes
{
    /// <summary>
    /// The methods whose calls <paramref name="classType"/> sorts out: those it declares overloads of, and those with several whose interface
    /// it implements.
    /// </summary>
    public static IEnumerable<(string Name, bool IsStatic)> RoutedIn(ClassType classType) =>
        classType.Definition.MethodOverloadNames.Keys.Select(name => (name, false))
            .Concat(classType.Definition.StaticMethodOverloadNames.Keys.Select(name => (name, true)))
            .Union(classType.Definition.PromisedOverloads.Select(promised => (promised.Name, promised.IsStatic)));

    /// <summary>What the function finding the best overload of <paramref name="name"/> for objects of <paramref name="classType"/> is called where nothing else has that name.</summary>
    public static string PickerName(ClassType classType, string name) => $"{name}__in_{classType.Name}";

    /// <summary>
    /// The overload that callers knowing an object of <paramref name="classType"/> by the first class with the method mean, which has no other;
    /// <c>null</c> where that class has several.
    /// </summary>
    public static VisibleOverload? OnlyKnown(ClassType classType, string name, bool isStatic)
    {
        var first = Type.ClassChainOf(classType).Last(current => OverloadNames.Declared(current, isStatic).ContainsKey(name));
        if (OverloadSignature.VisibleOverloads(first, name, isStatic) is not [var only]) return null;
        return InPlaceOf(only, OverloadSignature.VisibleOverloads(classType, name, isStatic), name, isStatic);
    }

    /// <summary>The overloads of <paramref name="name"/> in the order the function under that name tries them.</summary>
    public static List<MethodRoute> OfPlainName(ClassType classType, string name, bool isStatic, TypeTable types)
    {
        var visible = OverloadSignature.VisibleOverloads(classType, name, isStatic);
        var chain = Type.ClassChainOf(classType).Reverse().ToList();
        var routes = new List<MethodRoute>();
        if (OnlyKnown(classType, name, isStatic) is { } only) routes.Add(new MethodRoute(only.Function, !isStatic, only, IsFallback: true, TakesMissing: true));

        foreach (var current in chain)
        {
            var promised = Reached(PromisedBy(current, name, isStatic, visible, types), types);
            if (promised is [var single] && routes.Count == 0) promised = [single with { IsFallback = true, TakesMissing = true }];
            routes.AddRange(promised);
        }

        foreach (var known in visible.GroupBy(overload => chain.IndexOf(FirstClassWith(overload, name, isStatic))).OrderBy(known => known.Key))
            routes.AddRange(Sorted(known.Select(overload => new MethodRoute(overload.Function, !isStatic, overload)).ToList()));

        return Reached(routes, types);
    }

    /// <summary>
    /// The overloads of <paramref name="name"/> that <paramref name="known"/>, <paramref name="classType"/> or a class it extends, has, the best
    /// one first. They run as <paramref name="classType"/> has them, which may override some.
    /// </summary>
    public static List<MethodRoute> Best(ClassType classType, ClassType known, string name, bool isStatic, TypeTable types)
    {
        var visible = OverloadSignature.VisibleOverloads(classType, name, isStatic);
        var fallback = OfPlainName(known, name, isStatic, types).Find(route => route.IsFallback);
        var overloads = OverloadSignature.VisibleOverloads(known, name, isStatic)
            .ConvertAll(overload => new MethodRoute(overload.Function, !isStatic, InPlaceOf(overload, visible, name, isStatic), IsFallback: fallback?.Runs(overload) ?? false));
        return Reached(Sorted(overloads), types);
    }

    /// <summary>
    /// Whether <paramref name="best"/> picks another overload than <paramref name="plain"/> for some arguments, which are two orders
    /// of the same overloads.
    /// </summary>
    public static bool Differ(List<MethodRoute> plain, List<MethodRoute> best, TypeTable types)
    {
        if (best.Exists(route => !plain.Exists(other => other.RunsAs(route)))) return true;

        var branches = BranchesOf(plain, types).ToList();
        var positions = BranchesOf(best, types).ToList();
        for (var first = 0; first < branches.Count; first++)
        {
            for (var second = first + 1; second < branches.Count; second++)
            {
                var (one, other) = (branches[first], branches[second]);
                if (one.Route.RunsAs(other.Route) || !one.Overload.MayTakeCallsOf(other.Overload, one.Part, other.Part)) continue;
                if (one.Route.TakesMissing && one.Overload.TakesMissingValuesOf(other.Overload, one.Part, other.Part)) return true;

                var place = positions.FindIndex(branch => branch.Route.RunsAs(one.Route) && branch.Part == one.Part);
                var otherPlace = positions.FindIndex(branch => branch.Route.RunsAs(other.Route) && branch.Part == other.Part);
                if (place < 0 || otherPlace >= 0 && otherPlace < place) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the function <paramref name="classType"/> has under the plain name <paramref name="name"/> has to be written for it, as the
    /// one it inherits does something else.
    /// </summary>
    public static bool IsNew(ClassType classType, string name, bool isStatic, List<MethodRoute> plain, TypeTable types)
    {
        if (classType.BaseClass is not { } baseClass || OverloadSignature.VisibleOverloads(baseClass, name, isStatic).Count == 0) return true;

        var inherited = OfPlainName(baseClass, name, isStatic, types);
        return inherited.Count != plain.Count || plain.Zip(inherited).Any(pair => !pair.First.RunsAs(pair.Second)
            || pair.First.TakesMissing != pair.Second.TakesMissing
            || OverloadSignature.Key(pair.First.Signature, pair.First.HasSelf) != OverloadSignature.Key(pair.Second.Signature, pair.Second.HasSelf));
    }

    /// <summary>The first class of the chain in which <paramref name="overload"/>, or one it takes the place of, is known.</summary>
    private static ClassType FirstClassWith(VisibleOverload overload, string name, bool isStatic)
    {
        while (overload.Owner.BaseClass is { } baseClass)
        {
            var inherited = OverloadSignature.VisibleOverloads(baseClass, name, isStatic);
            var isOverride = overload.Owner.OverridingMethods.Contains((name, isStatic, overload.Index));
            if (OverloadSignature.Replaced(overload.Function, isOverride, inherited.ConvertAll(candidate => candidate.Function), !isStatic) is not { } position) break;
            overload = inherited[position];
        }

        return overload.Owner;
    }

    /// <summary>The one of <paramref name="visible"/> that is <paramref name="overload"/> or takes its place.</summary>
    public static VisibleOverload InPlaceOf(VisibleOverload overload, List<VisibleOverload> visible, string name, bool isStatic)
    {
        foreach (var candidate in visible)
        {
            var current = candidate;
            while (true)
            {
                if (current.Owner.Definition == overload.Owner.Definition && current.Index == overload.Index) return candidate;
                if (current.Owner.BaseClass is not { } baseClass) break;

                var inherited = OverloadSignature.VisibleOverloads(baseClass, name, isStatic);
                var isOverride = current.Owner.OverridingMethods.Contains((name, isStatic, current.Index));
                if (OverloadSignature.Replaced(current.Function, isOverride, inherited.ConvertAll(function => function.Function), !isStatic) is not { } position) break;
                current = inherited[position];
            }
        }

        return overload;
    }

    /// <summary>The routes for what the interfaces <paramref name="classType"/> names itself promise about <paramref name="name"/>.</summary>
    private static List<MethodRoute> PromisedBy(ClassType classType, string name, bool isStatic, List<VisibleOverload> visible, TypeTable types)
    {
        var arguments = classType.Definition.TypeParams.Zip(classType.TypeArguments).ToDictionary(pair => pair.First.ID, pair => pair.Second);
        return Sorted(classType.Definition.PromisedOverloads.Where(promised => promised.Name == name && promised.IsStatic == isStatic).Select(promised =>
        {
            var signature = arguments.Count == 0 ? promised.Signature : (FunctionType)types.Substitute(promised.Signature, arguments);
            var overload = new VisibleOverload(promised.Owner, promised.Signature, promised.Index, null);
            return new MethodRoute(signature, false, InPlaceOf(overload, visible, name, isStatic));
        }).ToList());
    }

    private static List<MethodRoute> Sorted(List<MethodRoute> routes) => OverloadOrder.Sort(routes, route => route.Signature, route => route.HasSelf);

    /// <summary>Those of <paramref name="routes"/> that some call reaches, as the ones before them do not take all of theirs.</summary>
    private static List<MethodRoute> Reached(List<MethodRoute> routes, TypeTable types)
    {
        var reached = new List<MethodRoute>();
        foreach (var route in routes)
        {
            if (!reached.Exists(earlier => earlier.Dispatched(types).TakesEveryCallOf(route.Dispatched(types)))) reached.Add(route);
        }

        return reached;
    }

    /// <summary>The order in which a dispatcher tests <paramref name="routes"/>, with every overload in the parts it may be tested in.</summary>
    private static IEnumerable<(MethodRoute Route, DispatchedOverload Overload, DispatchPart Part)> BranchesOf(List<MethodRoute> routes, TypeTable types)
    {
        var overloads = routes.ConvertAll(route => route.Dispatched(types));
        foreach (var branch in DispatchOrder.Of(overloads))
        {
            DispatchPart[] parts = branch.Part != DispatchPart.All ? [branch.Part] : overloads[branch.Overload].IsVararg ? [DispatchPart.Fitting] : [DispatchPart.Fitting, DispatchPart.Exceeding];
            foreach (var part in parts) yield return (routes[branch.Overload], overloads[branch.Overload], part);
        }
    }
}
