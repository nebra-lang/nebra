using Nebra.Compiler.Annotations;
using Nebra.Compiler.Codegen;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// Names the Lua functions of the overloads of all <paramref name="classes"/>, a base class
    /// before those extending it, around the members the classes extending one declare. A library
    /// was compiled without the classes of the project.
    /// </summary>
    private void NameOverloads(IReadOnlyList<(PassContext Context, ClassDecl Declaration, ClassType Type)> classes)
    {
        var installed = classes.Where(entry => IsInstalled(entry.Declaration)).Select(entry => entry.Type).ToHashSet();
        var below = new Dictionary<ClassType, List<string>>();
        foreach (var (_, _, type) in classes)
        {
            var names = OverloadNames.MembersOf(type).Where(name => name.Contains("__", StringComparison.Ordinal)).ToList();
            if (names.Count == 0) continue;

            foreach (var extended in Type.ClassChainOf(type).Skip(1).Select(current => current.Definition))
            {
                if (installed.Contains(extended) && !installed.Contains(type)) break;
                if (!below.TryGetValue(extended, out var known)) below[extended] = known = [];
                known.AddRange(names);
            }
        }

        foreach (var (context, declaration, type) in classes)
        {
            var (taken, written) = (below.GetValueOrDefault(type) ?? [], WrittenNamesOf(declaration));
            OverloadNames.Assign(type, taken, written);
            RouteOverloads(context, type, taken, declaration.IsDeclare ? written.Pickers : null);
        }

        static bool IsInstalled(ClassDecl declaration) => declaration.IsDeclare || declaration.Span.File is { } file && SourcePaths.IsInstalled(file);
    }

    /// <summary>The names the declaration of a library writes down for the overloads of a class.</summary>
    private static WrittenOverloadNames WrittenNamesOf(ClassDecl declaration)
    {
        if (!declaration.IsDeclare) return WrittenOverloadNames.None;

        return new WrittenOverloadNames(NamesOf(isStatic: false), NamesOf(isStatic: true),
            declaration.Constructors.Select(constructor => BuiltinAnnotations.ExtractCompiled(constructor.Annotations)).ToList())
        {
            Inherited = BuiltinAnnotations.ReadNames(declaration.Annotations, BuiltinAnnotations.Inherited),
            Pickers = BuiltinAnnotations.ReadNames(declaration.Annotations, BuiltinAnnotations.Pickers),
        };

        Dictionary<string, List<string?>> NamesOf(bool isStatic) => declaration.Methods.Where(method => method.IsStatic == isStatic)
            .GroupBy(method => method.Name.Name, StringComparer.Ordinal)
            .ToDictionary(methods => methods.Key, methods => methods.Select(method => BuiltinAnnotations.ExtractCompiled(method.Annotations)).ToList(), StringComparer.Ordinal);
    }

    /// <summary>
    /// The name of the Lua function holding an overload of the method <paramref name="name"/>, given
    /// by its position among those <see cref="CollectMethodOverloads"/> finds for
    /// <paramref name="receiver"/>, or <c>null</c> when it has the plain name.
    /// </summary>
    private static string? OverloadNameOf(ClassType receiver, string name, int position, bool isStatic) => OverloadAt(receiver, name, position, isStatic)?.LuaName;

    /// <summary>
    /// The overload <see cref="OverloadNameOf"/> names, or the one taking its place on <paramref name="receiver"/>;
    /// <c>null</c> when the class has only one or its overloads are not compiled by Nebra.
    /// </summary>
    private static VisibleOverload? OverloadAt(ClassType receiver, string name, int position, bool isStatic)
    {
        if (!Type.ClassChainOf(receiver).Any(current => OverloadNames.IsSplit(current, name, isStatic))) return null;

        foreach (var current in Type.ClassChainOf(receiver))
        {
            var functions = OverloadNames.Declared(current, isStatic).GetValueOrDefault(name) ?? [];
            if (position < functions.Count)
                return MethodRoutes.InPlaceOf(new VisibleOverload(current, functions[position], position, null), OverloadSignature.VisibleOverloads(receiver, name, isStatic), name, isStatic);
            position -= functions.Count;
        }

        return null;
    }

    /// <summary>Reports a method of a class that the dispatcher cannot tell from one declared before it.</summary>
    private void ReportMethodsAlike(PassContext pc, ClassDecl cd, ClassType classType)
    {
        if (cd.IsDeclare) return;

        foreach (var methods in cd.Methods.GroupBy(method => (method.Name.Name, method.IsStatic)).Where(methods => methods.Count() > 1))
        {
            var (name, isStatic) = methods.Key;
            var overloads = (isStatic ? classType.StaticMethodOverloads : classType.MethodOverloads)[name];
            var sides = (isStatic ? classType.StaticMethodOverloadSides : classType.MethodOverloadSides)[name];
            var declared = methods.ToList();
            for (var i = 1; i < declared.Count; i++)
            {
                if (EarlierAlike(overloads, sides, i, !isStatic) is not { } earlier || TakesSameTypes(overloads[earlier], overloads[i]) && sides[earlier] == sides[i]) continue;
                ReportAlike(pc, declared[i].Name.Span, declared[i].IsOperator ? "operator " + OperatorSymbol(name) : name, overloads[earlier], overloads[i], !isStatic);
            }
        }
    }

    /// <summary>
    /// Reports a constructor taking the same parameter types as one declared before it, or types that
    /// are the same at runtime.
    /// </summary>
    private void ReportConstructorsAlike(PassContext pc, ClassDecl cd, ClassType classType)
    {
        var overloads = classType.ConstructorOverloads;
        for (var i = 1; i < overloads.Count; i++)
        {
            if (EarlierAlike(overloads, classType.ConstructorSides, i, false) is not { } earlier) continue;

            if (TakesSameTypes(overloads[earlier], overloads[i])) pc.Diag.Report(cd.Constructors[i].Span, DiagnosticCode.ErrDuplicateConstructor, cd.Name.Name);
            else if (!cd.IsDeclare) ReportAlike(pc, cd.Constructors[i].Span, "constructor", overloads[earlier], overloads[i], false);
        }
    }

    /// <summary>
    /// Reports a function whose dispatcher could never reach it, because one declared before it in
    /// the same scope takes the same arguments at runtime and is reachable from the same side.
    /// </summary>
    private void ReportFunctionAlike(PassContext pc, NameRef name)
    {
        if (name.IsMissing || name.Overloads is not { Count: > 1 } symbols) return;

        var overloads = OverloadsOf(pc, symbols.TakeWhile(symbol => symbol != name.Sym).Append(name.Sym).ToList());
        if (overloads.Count < 2 || overloads[^1].Symbol != name.Sym) return;

        var functions = overloads.Select(overload => overload.Function).ToList();
        var sides = overloads.Select(overload => pc.Pkg!.Syms.GetByID(overload.Symbol, out var symbol) ? symbol.Side : Side.All).ToList();
        if (EarlierAlike(functions, sides, functions.Count - 1, false) is { } earlier) ReportAlike(pc, name.Span, name.Name, functions[earlier], functions[^1], false);
    }

    /// <summary>The first overload before the one at <paramref name="index"/> that takes the same arguments at runtime and exists on one of its sides.</summary>
    private static int? EarlierAlike(List<FunctionType> overloads, List<Side> sides, int index, bool hasSelf)
    {
        var key = OverloadSignature.Key(overloads[index], hasSelf);
        for (var i = 0; i < index; i++)
        {
            if ((sides[i] & sides[index]) != 0 && OverloadSignature.Key(overloads[i], hasSelf) == key) return i;
        }

        return null;
    }

    private static bool TakesSameTypes(FunctionType first, FunctionType second) =>
        first.IsVararg == second.IsVararg && KindsOf(first).SequenceEqual(KindsOf(second));

    /// <summary>The types of the parameters of <paramref name="function"/> and of its <c>...</c>, which is <c>any</c> when none is written.</summary>
    private static IEnumerable<TypID> KindsOf(FunctionType function) =>
        function.ParamTypes.Append(function.VarargType is { Kind: not TypeKind.PrimitiveAny } further ? further : null).Select(type => type?.ID ?? TypID.Invalid);

    private void ReportAlike(PassContext pc, TextSpan span, string name, FunctionType earlier, FunctionType overload, bool hasSelf)
    {
        if (TakesSameTypes(earlier, overload)) pc.Diag.Report(span, DiagnosticCode.ErrIndistinguishableOverload, name, ParameterList(pc, overload, hasSelf));
        else pc.Diag.Report(span, DiagnosticCode.ErrOverloadAlikeAtRuntime, name, ParameterList(pc, overload, hasSelf), ParameterList(pc, earlier, hasSelf));
    }

    /// <summary>
    /// Reports a member named like the Lua function of an overload it inherits. The compiler names
    /// those around the members of classes it knows, but those of a library are what they are.
    /// </summary>
    private static void ReportOverloadNamesTaken(PassContext pc, ClassDecl cd, ClassType classType)
    {
        if (cd.IsDeclare || classType.BaseClass == null) return;

        foreach (var name in cd.Fields.Select(field => field.Name).Concat(cd.Accessors.Select(accessor => accessor.Name)).Concat(cd.Methods.Select(method => method.Name)))
        {
            if (!name.Name.Contains("__", StringComparison.Ordinal)) continue;
            if (Type.ClassChainOf(classType.BaseClass).FirstOrDefault(current => OverloadNames.GeneratedIn(current).Contains(name.Name)) is { } owner)
                pc.Diag.Report(name.Span, DiagnosticCode.ErrMemberNamedLikeOverload, name.Name, owner.Name);
        }
    }
}
