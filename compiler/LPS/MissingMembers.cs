using Nebra.Compiler;
using Nebra.Diagnostics;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Declares what a class still owes the interfaces it implements and the abstract classes it
/// extends. Types of other modules are imported along with it, and a method that has to return
/// something raises an error until it is written.
/// </summary>
public static class MissingMembers
{
    public static CodeAction? Offer(RefactoringContext context, Position position)
    {
        if (Find(context, context.Offset(position)) is not { IsDeclare: false } declaration) return null;
        if (!context.Result.Syms.GetByID(declaration.Name.Sym, out var symbol) || !context.Result.Types.GetByID(symbol.Type, out var type) || type is not ClassType classType) return null;

        var missing = Fields(declaration, classType).Concat(Methods(context, declaration, classType)).ToList();
        if (missing.Count == 0) return null;

        var edit = Edit(context, declaration, missing);
        if (!EditCheck.Compiles(context.Result, edit)) return null;

        return new CodeAction
        {
            Title = $"Implement missing members on '{classType.Name}'",
            Kind = CodeActionKind.QuickFix,
            Edit = edit.ToWorkspaceEdit(),
            IsPreferred = true
        };
    }

    /// <summary>A member to declare: its lines without indentation, one level deeper where they start with a tab, and the types they name.</summary>
    private sealed record Member(string Name, List<string> Lines, IEnumerable<Type> Types)
    {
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

    private static IEnumerable<Member> Fields(ClassDecl declaration, ClassType classType)
    {
        var own = OwnNames(declaration);
        return RequiredInterfaces(classType)
            .SelectMany(required => required.Fields)
            .Where(field => !own.Contains(field.Key) && !Chain(classType).Any(owner => owner.InstanceFields.ContainsKey(field.Key)))
            .DistinctBy(field => field.Key)
            .Select(field => new Member(field.Key, [$"{field.Key}: {Written(field.Value.Type)}"], [field.Value.Type]));
    }

    private static IEnumerable<Member> Methods(RefactoringContext context, ClassDecl declaration, ClassType classType)
    {
        var own = OwnNames(declaration);
        var required = RequiredInterfaces(classType).ToList();
        var defaults = required.SelectMany(member => member.DefaultMethods).ToHashSet(StringComparer.Ordinal);
        var ofInterfaces = required
            .SelectMany(member => member.MethodOverloads, (member, methods) => (Name: methods.Key, Types: methods.Value, IsStatic: member.IsFunctionMember(methods.Key)))
            .Where(method => !defaults.Contains(method.Name) && !Chain(classType).Any(owner => (method.IsStatic ? owner.StaticMethods : owner.Methods).ContainsKey(method.Name)))
            .SelectMany(method => method.Types, (method, type) => new RequiredMethod(method.Name, type, method.IsStatic ? "static " : ""));

        return (declaration.IsAbstract ? [] : AbstractMethods(classType)).Concat(ofInterfaces)
            .Where(method => !own.Contains(method.Name))
            .DistinctBy(method => (method.Name, OverloadSignature.Suffix(method.Type, method.Type.ParamNames is ["self", ..])))
            .Select(method => Stub(context, classType, method));
    }

    /// <summary>A method to write, with the keywords in front of <c>function</c>.</summary>
    private sealed record RequiredMethod(string Name, FunctionType Type, string Modifiers);

    /// <summary>The abstract methods of the classes above that no class in between implements.</summary>
    private static IEnumerable<RequiredMethod> AbstractMethods(ClassType classType)
    {
        var implemented = new HashSet<string>(StringComparer.Ordinal);
        foreach (var owner in Chain(classType).Skip(1))
        {
            foreach (var (name, method) in owner.Methods)
            {
                if (!owner.AbstractMethods.Contains(name)) implemented.Add(name);
                else if (!implemented.Contains(name)) yield return new RequiredMethod(name, method, "override ");
            }
        }
    }

    private static Member Stub(RefactoringContext context, ClassType owner, RequiredMethod required)
    {
        var (name, method, modifiers) = required;
        var parameters = method.ParamNames.Zip(method.ParamTypes)
            .Where((parameter, index) => index > 0 || parameter.First != "self")
            .Select(parameter => $"{parameter.First}: {Written(parameter.Second)}");
        if (method.IsVararg) parameters = parameters.Append(method.VarargType == null ? "..." : $"...: {Written(method.VarargType)}");

        var returnsNil = method.Predicate == null && method.ReturnType.Kind == TypeKind.PrimitiveNil;
        var result = method.Predicate is { } predicate ? $"{predicate.ParamName} is {Written(predicate.TargetType)}" : Written(method.ReturnType);
        var keywords = modifiers + (method.IsAsync ? "async " : "");

        return new Member(name,
        [
            $"{keywords}function {name}{TypeParameters(context, owner, method)}({string.Join(", ", parameters)}){(returnsNil ? "" : ": " + result)}",
            returnsNil ? "\t-- TODO: implement" : $"\terror(\"{name} is not implemented\")",
            "end"
        ], [method, .. method.VarargType == null ? [] : new[] { method.VarargType }, .. method.Predicate == null ? [] : new[] { method.Predicate.TargetType }]);
    }

    /// <summary>The type parameters the method has itself, with their bounds, as written after its name.</summary>
    private static string TypeParameters(RefactoringContext context, ClassType owner, FunctionType method)
    {
        var parameters = method.ParamTypes.Append(method.ReturnType).SelectMany(TypeSyntax.ParametersIn)
            .Where(parameter => !owner.TypeParams.Contains(parameter))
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
        ImportEdits.AddTypes(edit, context.Result, ForeignTypes(context, missing));

        if (context.StartsLine(end)) return edit.Insert(SourceText.LineStart(text, end), members);

        var before = end;
        while (before > 0 && text[before - 1] is ' ' or '\t') before--;
        return edit.Replace(before, end, lineBreak + members + indent);
    }

    /// <summary>The types of other files the members name, with the file declaring each.</summary>
    private static IEnumerable<(string Name, string Origin)> ForeignTypes(RefactoringContext context, List<Member> missing)
    {
        return missing.SelectMany(member => member.Types)
            .SelectMany(TypeSyntax.NamedIn)
            .Select(type => (Name: TypeSyntax.NameOf(type)!, Origin: OriginOf(type)!))
            .Where(type => type.Origin != null && !IsSameFile(type.Origin, context.Result.FilePath))
            .Distinct()
            .OrderBy(type => type.Name, StringComparer.Ordinal);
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

    private static string? OriginOf(Type type) => type switch
    {
        ClassType classType => classType.Origin,
        InterfaceType interfaceType => interfaceType.Origin,
        EnumType enumType => enumType.Origin,
        _ => null
    };

    private static bool IsSameFile(string first, string second) => string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), SourcePaths.Comparison);
}
