using Nebra.Compiler;
using Nebra.Compiler.Passes;
using Nebra.Diagnostics;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using DiagnosticCode = Nebra.Diagnostics.DiagnosticCode;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Declares what a class still owes the interfaces it implements and the abstract classes it
/// extends. Types of other modules are imported along with it. What a field starts with and what a
/// method returns is left to write: the compiler asks for the value of a field that must not be
/// nil, and the method raises an error until it is written. The same goes for a default value that
/// uses something the class cannot name.
/// </summary>
public static class MissingMembers
{
    public static CodeAction? Offer(RefactoringContext context, Position position)
    {
        if (Find(context, context.Offset(position)) is not { IsDeclare: false } declaration) return null;
        if (!context.Result.Syms.GetByID(declaration.Name.Sym, out var symbol) || !context.Result.Types.GetByID(symbol.Type, out var type) || type is not ClassType classType) return null;

        if ((Checked(onlyLiterals: false) ?? Checked(onlyLiterals: true)) is not { } edit) return null;

        return new CodeAction
        {
            Title = $"Implement missing members on '{classType.Name}'",
            Kind = CodeActionKind.QuickFix,
            Edit = edit.ToWorkspaceEdit(),
            IsPreferred = true
        };

        SourceEdit? Checked(bool onlyLiterals)
        {
            var missing = Fields(declaration, classType).Concat(Methods(context, declaration, classType, onlyLiterals)).ToList();
            if (missing.Count == 0) return null;

            var written = Edit(context, declaration, missing);
            return EditCheck.NewErrors(context.Result, written)?.All(error => IsLeftToWrite(error.Code, onlyLiterals)) == true ? written : null;
        }
    }

    private static bool IsLeftToWrite(DiagnosticCode code, bool onlyLiterals)
    {
        return code == DiagnosticCode.ErrUninitializedField || onlyLiterals && code == DiagnosticCode.ErrPossiblyNil;
    }

    /// <summary>
    /// A member to declare: its lines without indentation, one level deeper where they start with a
    /// tab, the types they name, and the values of other files they name.
    /// </summary>
    private sealed record Member(List<string> Lines, IEnumerable<Type> Types)
    {
        public IEnumerable<(string Name, string File)> Values { get; init; } = [];
        public bool IsField => Lines.Count == 1;
    }

    /// <summary>The innermost class declared around <paramref name="offset"/>.</summary>
    private static ClassDecl? Find(RefactoringContext context, int offset)
    {
        return context.Nodes
            .Where(node => node is ClassDecl or ExportStmt { Declaration: ClassDecl })
            .Where(node => context.Start(node) <= offset && offset <= context.End(node))
            .Select(node => node as ClassDecl ?? (ClassDecl)((ExportStmt)node).Declaration)
            .MaxBy(context.Start);
    }

    /// <summary>The fields of the interfaces, or the accessor that is missing where the class has only one of the two.</summary>
    private static IEnumerable<Member> Fields(ClassDecl declaration, ClassType classType)
    {
        var chain = Chain(classType).ToList();
        var own = OwnNames(declaration);
        foreach (var (name, field) in RequiredInterfaces(classType).SelectMany(required => required.Fields).DistinctBy(field => field.Key))
        {
            if (chain.Exists(owner => owner.InstanceFields.ContainsKey(name))) continue;

            var type = Written(field.Type);
            var isRead = chain.Exists(owner => owner.Getters.ContainsKey(name));
            var isWritten = chain.Exists(owner => owner.Setters.ContainsKey(name));
            if (!isRead && !isWritten && !own.Contains(name)) yield return new Member([$"{name}: {type}"], [field.Type]);
            if (isWritten && !isRead) yield return new Member([$"get {name}(): {type}", NotImplemented(name), "end"], [field.Type]);
            if (isRead && !isWritten) yield return new Member([$"set {name}(value: {type})", ToDo, "end"], [field.Type]);
        }
    }

    private static IEnumerable<Member> Methods(RefactoringContext context, ClassDecl declaration, ClassType classType, bool onlyLiterals)
    {
        var defaults = new MemberDefaults(context.Result, declaration);
        return (declaration.IsAbstract ? [] : AbstractMethods(context, classType)).Concat(InterfaceMethods(context, declaration, classType))
            .DistinctBy(method => (method.Name, KeyOf(method.Type)))
            .Select(method => Stub(context, classType, method, defaults, onlyLiterals));
    }

    /// <summary>
    /// A method to write, with the keywords in front of <c>function</c> and the parameters it is
    /// declared with. A method of an interface takes over the default values that need no name.
    /// </summary>
    private sealed record RequiredMethod(string Name, FunctionType Type, string Modifiers, List<Parameter>? Parameters, bool TakesOverDefaults);

    /// <summary>
    /// The methods of the interfaces without a body that the class neither declares nor inherits. One
    /// it has with other parameters counts as declared, unless the interface has several of the name.
    /// </summary>
    private static IEnumerable<RequiredMethod> InterfaceMethods(RefactoringContext context, ClassDecl declaration, ClassType classType)
    {
        var chain = Chain(classType).ToList();
        var others = declaration.Fields.Select(field => field.Name.Name).Concat(declaration.Accessors.Select(accessor => accessor.Name.Name)).ToHashSet(StringComparer.Ordinal);
        foreach (var contract in RequiredInterfaces(classType))
        {
            var nodes = ((InterfaceType)NameResolver.Definition(contract)).MethodOverloadNodes;
            foreach (var (name, methods) in contract.MethodOverloads)
            {
                if (others.Contains(name)) continue;

                var isStatic = contract.IsFunctionMember(name);
                var written = chain.SelectMany(owner => (isStatic ? owner.StaticMethodOverloads : owner.MethodOverloads).GetValueOrDefault(name) ?? []).ToList();
                foreach (var (index, method) in methods.Index())
                {
                    var node = nodes.GetValueOrDefault(name)?.ElementAtOrDefault(index);
                    var isWritten = methods.Count == 1 ? written.Count > 0 : written.Exists(own => KeyOf(own) == KeyOf(method));
                    if (isWritten || (node?.IsDefault ?? contract.DefaultMethods.Contains(name))) continue;

                    yield return new RequiredMethod(name, method, isStatic ? "static " : "", node?.Parameters, TakesOverDefaults: !isStatic);
                }
            }
        }
    }

    /// <summary>
    /// The abstract methods of the classes above that neither the class nor one in between
    /// implements. A method the class overrides with other parameters is one to correct.
    /// </summary>
    private static IEnumerable<RequiredMethod> AbstractMethods(RefactoringContext context, ClassType classType)
    {
        var implemented = new List<(string Name, FunctionType Function)>();
        foreach (var owner in Chain(classType))
        {
            foreach (var (name, methods) in owner.AbstractOverloads.Where(methods => owner != classType))
            {
                var isOnly = OverloadSignature.VisibleOverloads(owner, name, false).Count == 1;
                foreach (var method in methods)
                {
                    if (implemented.Exists(own => own.Name == name && (isOnly || KeyOf(own.Function) == KeyOf(method)))) continue;

                    implemented.Add((name, method));
                    var declared = CallSignatures.DeclaredIn(context.Result.Snapshot.Names, owner, name).FirstOrDefault(signature => ReferenceEquals(signature.Function, method));
                    yield return new RequiredMethod(name, method, owner.ProtectedMembers.Contains(name) ? "protected override " : "override ", declared?.DeclaredParameters, TakesOverDefaults: false);
                }
            }

            implemented.AddRange(owner.MethodOverloads.SelectMany(methods => methods.Value
                .Where(method => owner.AbstractOverloads.GetValueOrDefault(methods.Key)?.Contains(method) != true)
                .Select(method => (methods.Key, method))));
        }
    }

    private static string KeyOf(FunctionType method) => OverloadSignature.Key(method, method.ParamNames is ["self", ..]);

    private const string ToDo = "\t-- TODO: implement";

    private static string NotImplemented(string name) => $"\terror(\"{name} is not implemented\")";

    private static Member Stub(RefactoringContext context, ClassType owner, RequiredMethod required, MemberDefaults defaults, bool onlyLiterals)
    {
        var method = required.Type;
        var values = new List<(string Name, string File)>();
        var receivers = method.ParamNames is ["self", ..] && required.Parameters is not [{ Name.Name: "self" }, ..] ? 1 : 0;
        var parameters = method.ParamNames.Zip(method.ParamTypes)
            .Select((parameter, index) => (parameter.First, parameter.Second, Declared: required.Parameters?.ElementAtOrDefault(index - receivers)))
            .Where((parameter, index) => index > 0 || parameter.First != "self")
            .Select(parameter => $"{parameter.First}: {Written(parameter.Second)}{DefaultOf(parameter.Declared)}")
            .ToList();
        if (method.IsVararg)
        {
            var name = required.Parameters?.Find(parameter => parameter.IsVararg)?.Name.Name is { } declared && declared != "..." ? "..." + declared : "...";
            parameters.Add(method.VarargType == null ? name : $"{name}: {Written(method.VarargType)}");
        }

        var returnsNil = method.Predicate == null && method.ReturnType.Kind == TypeKind.PrimitiveNil;
        var result = method.Predicate is { } predicate ? $"{predicate.ParamName} is {Written(predicate.TargetType)}" : Written(method.ReturnType);
        var keywords = required.Modifiers + (method.IsAsync ? "async " : "");

        return new Member(
        [
            $"{keywords}function {required.Name}{TypeParameters(context, owner, method)}({string.Join(", ", parameters)}){(returnsNil ? "" : ": " + result)}",
            returnsNil ? ToDo : NotImplemented(required.Name),
            "end"
        ], [method, .. method.VarargType == null ? [] : new[] { method.VarargType }, .. method.Predicate == null ? [] : new[] { method.Predicate.TargetType }]) { Values = values };

        string DefaultOf(Parameter? declared)
        {
            if (declared?.DefaultValue is not { } value || required.TakesOverDefaults && InferTypesPass.IsSelfContainedDefault(value)) return "";

            var written = defaults.Of(declared, required.Parameters!, onlyLiterals);
            values.AddRange(written.Names);
            return " = " + written.Source;
        }
    }

    /// <summary>The type parameters the method has itself, with their bounds, as written after its name.</summary>
    private static string TypeParameters(RefactoringContext context, ClassType owner, FunctionType method)
    {
        var used = method.ParamTypes.Append(method.ReturnType).SelectMany(TypeSyntax.ParametersIn).Where(parameter => !owner.TypeParams.Contains(parameter));
        var parameters = method.TypeParams.Concat(used)
            .DistinctBy(parameter => parameter.Name)
            .OrderBy(parameter => parameter.Index)
            .Select(parameter => parameter.Name + Bound(context, parameter))
            .ToList();
        return parameters.Count == 0 ? "" : $"<{string.Join(", ", parameters)}>";
    }

    private static string Bound(RefactoringContext context, TypeParameterType parameter)
    {
        var extended = parameter.ExtendsBound is { } bound && context.Result.Types.GetByID(bound, out var type) ? " extends " + Written(type) : "";
        var implemented = parameter.ImplementsBounds.Select(id => context.Result.Types.GetByID(id, out var type) ? Written(type) : "any").ToList();
        return extended + (implemented.Count == 0 ? "" : " implements " + string.Join(", ", implemented));
    }

    private static string Written(Type type) => TypeSyntax.Of(type) ?? "any";

    private static HashSet<string> OwnNames(ClassDecl declaration)
    {
        return declaration.Fields.Select(field => field.Name.Name)
            .Concat(declaration.Methods.Select(method => method.Name.Name))
            .Concat(declaration.Accessors.Select(accessor => accessor.Name.Name))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The interfaces the class names itself and those they extend; what a base class names is up to that class.</summary>
    private static IEnumerable<InterfaceType> RequiredInterfaces(ClassType classType)
    {
        return classType.Interfaces.SelectMany(member => Type.BaseInterfacesOf(member).Prepend(member)).Distinct();
    }

    private static IEnumerable<ClassType> Chain(ClassType classType)
    {
        var visited = new HashSet<ClassType>();
        for (var owner = classType; owner != null && visited.Add(owner); owner = owner.BaseClass) yield return owner;
    }

    /// <summary>Writes the members in front of the <c>end</c> of the class, indented like the ones it has.</summary>
    private static SourceEdit Edit(RefactoringContext context, ClassDecl declaration, List<Member> missing)
    {
        var text = context.Text;
        var lineBreak = SourceText.LineBreak(text);
        var end = context.End(declaration) - "end".Length;
        var indent = SourceText.Indentation(text, context.Start(declaration));
        var inner = MemberIndent(context, declaration) ?? indent + SourceText.IndentUnit(text);

        var separator = lineBreak + lineBreak;
        var fields = missing.Where(member => member.IsField).Select(member => inner + member.Lines[0]);
        var methods = missing.Where(member => !member.IsField).Select(member => string.Join(lineBreak, member.Lines
            .Select(line => inner + (line.StartsWith('\t') ? SourceText.IndentUnit(text) + line[1..] : line))));
        var members = string.Join(separator, new[] { string.Join(lineBreak, fields) }.Where(block => block.Length > 0).Concat(methods)) + lineBreak;
        if (MemberSpans(declaration).Any()) members = lineBreak + members;

        var edit = new SourceEdit(context.Result);
        var values = missing.SelectMany(member => member.Values).Distinct().ToList();
        ImportEdits.AddTypes(edit, context.Result, missing.SelectMany(member => member.Types), values);

        if (context.StartsLine(end)) return edit.Insert(SourceText.LineStart(text, end), members);

        var before = end;
        while (before > 0 && text[before - 1] is ' ' or '\t') before--;
        return edit.Replace(before, end, lineBreak + members + indent);
    }

    /// <summary>The indentation of the first member that starts a line of its own.</summary>
    private static string? MemberIndent(RefactoringContext context, ClassDecl declaration)
    {
        return MemberSpans(declaration)
            .Select(span => context.Start(span))
            .Where(context.StartsLine)
            .Order()
            .Select(start => SourceText.Indentation(context.Text, start))
            .FirstOrDefault();
    }

    private static IEnumerable<TextSpan> MemberSpans(ClassDecl declaration)
    {
        return declaration.Fields.Select(field => field.Span)
            .Concat(declaration.Methods.Select(method => method.Span))
            .Concat(declaration.Accessors.Select(accessor => accessor.Span))
            .Concat(declaration.Constructors.Select(constructor => constructor.Span));
    }
}
