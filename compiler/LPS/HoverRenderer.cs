using System.Globalization;
using System.Text;
using Nebra.Compiler.Annotations;
using Nebra.Configuration;
using Nebra.Doc;
using Nebra.IR;

using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>
/// Writes what a hover shows: the declaration the way it is written in Nebra, where it runs, the
/// types it mentions as links, and its documentation. Classes, interfaces and enums list their
/// public members; an enum member shows the value it stands for.
/// </summary>
public sealed class HoverRenderer(AnalysisResult result, NebraWorkspace workspace)
{
    private const int MaxListedMembers = 40;

    private readonly DeclaredSides _sides = new(result);

    /// <summary>The parts of a hover; everything but the code is optional.</summary>
    private sealed record HoverText(string Code, Side Side = Side.All, DocComment? Doc = null, Type? Mentions = null);

    /// <summary>
    /// The hover for the name <paramref name="written"/>, whether it declares or uses a symbol or a
    /// member. Null when nothing is known about it.
    /// </summary>
    public string? ForName(WrittenName written)
    {
        var names = result.Snapshot.Names;
        var targets = names.TargetsOf(result, written);

        var single = CallSignatures.At(result, written);
        if (written.Owner is not NewExpr && FunctionsAt(written, single) is { Count: > 0 } functions) return ForFunctions(written.Name.Name, functions);

        if (single is { Declaration.Name: "constructor" } && CreatedBy(written) is { } created) return ForConstructor(created, single);

        if (targets.OfType<ExtensionTarget>().FirstOrDefault() is { } extension) return ForExtension(extension.Member);
        if (targets.OfType<AnnotationParameterTarget>().FirstOrDefault() is { } argument) return ForAnnotationParameter(argument);
        if (targets.OfType<LabelTarget>().Any()) return Render(new HoverText($"(label) {written.Name.Name}"));

        var bound = targets.OfType<SymbolTarget>().FirstOrDefault()?.Symbol ?? (targets.Count == 0 ? written.Name.Sym : SymID.Invalid);
        if (result.Snapshot.TryGetSymbol(bound, out var symbol))
        {
            var isTyped = written.Owner is NameExpr used && used.Type != TypID.Invalid;
            return ForSymbol(symbol, isTyped ? ((NameExpr)written.Owner).Type : symbol.Type);
        }

        if (single is { Owner: null, Symbol: null }) return Render(new HoverText(Signature("function", single.Name, single.Function, single.DeclaredParameters, skipSelf: false), Doc: single.Doc, Mentions: single.Function.ReturnType));

        var receiver = names.ReceiverOf(result, written) ?? targets.OfType<MemberTarget>().FirstOrDefault()?.Owner;
        return receiver == null ? null : ForMember(receiver, written.Name.Name, single);
    }

    /// <summary>The class an object is created of by <c>new Name()</c> or <c>module.Name.new()</c>, or null for any other name.</summary>
    private ClassType? CreatedBy(WrittenName written)
    {
        var names = result.Snapshot.Names;
        return written.Owner is NewExpr creation
            ? Type.ClassOf(names.TypeOf(result.Snapshot.Origin(creation.ClassName.Sym)))
            : Type.ClassOf(names.ReceiverOf(result, written));
    }

    /// <summary>
    /// The functions <paramref name="written"/> names: the one it declares or the call of it runs,
    /// <paramref name="single"/>, or every overload; none when it does not name a function.
    /// </summary>
    private List<CallSignature> FunctionsAt(WrittenName written, CallSignature? single)
    {
        if (result.Snapshot.Names.FunctionBehind(result, written) is not { } function) return [];
        if (single != null) return [single];

        var overloads = CallSignatures.Functions(result, function).ToList();
        var declared = overloads.Find(overload => ReferenceEquals(overload.Declaration, written.Name));
        return declared == null ? overloads : [declared];
    }

    /// <summary>
    /// The hover for functions called <paramref name="name"/>, with the signature of each and the first
    /// documentation there is. An overload without one shows that of the others.
    /// </summary>
    private string ForFunctions(string name, List<CallSignature> functions)
    {
        var code = functions.Select(function =>
        {
            var node = function.Symbol == null ? null : DeclarationOf(function.Symbol);
            return Signature(FunctionKeyword(node), name, function.Function, function.DeclaredParameters, skipSelf: false);
        });
        var side = functions.Aggregate(Side.None, (sides, function) => sides | _sides.Of(function));
        var doc = FirstDoc(functions) ?? (functions[0].Symbol is { } symbol ? FirstDoc(CallSignatures.Functions(result, symbol.ID)) : null);
        return Render(new HoverText(string.Join('\n', code), side, doc, functions[0].Function.ReturnType));
    }

    /// <summary>The hover for the class of a <c>new</c>: the constructor that runs, followed by the class.</summary>
    private string ForConstructor(ClassType created, CallSignature constructor)
    {
        var declaration = DeclarationOf(created) as ClassDecl;
        var parameters = string.Join(", ", constructor.DeclaredParameters is { } declared
            ? DeclaredParameters(constructor.Function, declared)
            : TypedParameters(constructor.Function, skipSelf: false));
        var typeParameters = NebraProject.FormatTypeParameters(result.Types, constructor.TypeParameters);
        return Render(new HoverText($"constructor {created.Name}{typeParameters}({parameters})\n\n{Body(created)}", _sides.Of(constructor), constructor.Doc ?? declaration?.Doc, created));
    }

    private static DocComment? FirstDoc(IEnumerable<CallSignature> functions) => functions.Select(function => function.Doc).FirstOrDefault(doc => doc != null);

    /// <summary>The hover for a name bound to <paramref name="symbol"/>, typed <paramref name="effectiveType"/> where it is used.</summary>
    public string ForSymbol(Symbol symbol, TypID effectiveType)
    {
        var origin = result.Snapshot.TryGetSymbol(result.Snapshot.Origin(symbol.ID), out var declared) ? declared : symbol;
        var node = DeclarationOf(origin);
        var doc = (node as Decl)?.Doc;

        if (result.Types.GetByID(origin.Type, out var ownType) && origin.Kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Enum)
        {
            return Render(new HoverText(Body(ownType), _sides.Of(origin), doc, ownType));
        }

        if (origin.Kind == SymbolKind.TypeParam)
        {
            var bound = ownType is TypeParameterType parameter ? parameter.ImplementsBounds.Prepend(parameter.ExtendsBound ?? TypID.Invalid).FirstOrDefault(id => id != TypID.Invalid) : null;
            return Render(new HoverText($"(type parameter) {TypeParameter(origin, ownType)}", Mentions: bound != null && result.Types.GetByID(bound, out var boundType) ? boundType : null));
        }

        if (node is DeclareModuleDecl module)
        {
            return Render(new HoverText(ModuleSummary(module), _sides.Of(origin), doc));
        }

        result.Types.GetByID(effectiveType, out var shownType);
        var variable = $"{VariableKeyword(node)} {symbol.Name}: {Format(shownType)}";
        if (effectiveType != origin.Type && ownType != null)
        {
            variable += $"\n-- narrowed from {Format(ownType)}";
        }

        return Render(new HoverText(variable, _sides.Of(origin), doc, shownType));
    }

    /// <summary>A type parameter as it is declared, with what it extends and implements.</summary>
    private string TypeParameter(Symbol symbol, Type? type)
    {
        return type is TypeParameterType parameter ? NebraProject.FormatTypeParameters(result.Types, [parameter])[1..^1] : symbol.Name;
    }

    /// <summary>
    /// The hover for the member <paramref name="name"/> of <paramref name="receiverType"/>, where
    /// it is used or where it is declared, with the signature of <paramref name="single"/> alone
    /// where only one of its overloads is meant. Null when the type has no such member.
    /// </summary>
    private string? ForMember(Type receiverType, string name, CallSignature? single)
    {
        var receiver = WithoutNil(receiverType);

        var enumeration = receiver is EnumTableType table ? table.Enum : receiver as EnumType;
        if (enumeration != null && ForEnumMember(enumeration, name) is { } member)
        {
            return member;
        }

        if (receiver is StructType structType && structType.Fields.Find(field => field.Name.Name == name) is { } entry)
        {
            var source = result.Snapshot.Names.SourceOf(structType, name);
            return Render(new HoverText($"(field) {name}: {Format(entry.Type)}", Doc: source == null ? null : MemberDoc(source.Owner, name), Mentions: entry.Type));
        }

        var owner = single?.Owner is ClassType or InterfaceType ? single.Owner : MemberResolver.FindOwner(receiver, name);
        if (owner == null || owner == Type.MethodLibraryOf(receiver) && TypeExtensions.Find(receiver, name, result.Types) != null)
        {
            return (TypeExtensions.Find(receiver, name, result.Types) ?? TypeExtensions.Find(receiver, name, result.Types, ExtensionMemberKind.Getter)) is { } extension ? ForExtension(extension) : null;
        }

        var side = _sides.OfMember(owner, name);
        var ownerName = NameOf(owner);
        List<CallSignature> methods = single != null ? [single] : CallSignatures.OfMember(result, owner, name).ToList();
        if (methods.Count > 0 && !IsField(owner, name)) return ForMethods(owner, name, methods);

        var doc = MemberDoc(owner, name);
        return owner switch
        {
            ClassType classType => ForClassMember(classType, ownerName, name, side, doc),
            InterfaceType interfaceType when interfaceType.Fields.TryGetValue(name, out var field) =>
                Render(new HoverText($"(field) {ownerName}.{name}: {Format(field.Type)}", side, doc, field.Type)),
            _ => null
        };
    }

    private string? ForAnnotationParameter(AnnotationParameterTarget target)
    {
        var parameter = AnnotationCatalog.Find(result, target.Annotation)?.Parameters.FirstOrDefault(declared => declared.Name == target.Name);
        return parameter == null ? null : Render(new HoverText($"(parameter) {AnnotationCatalog.Parameter(parameter)}"));
    }

    /// <summary>
    /// The hover for an annotation: how it is written, what it may be put on, where it is
    /// defined, what its file says about it and, when it was applied here, what it expanded to.
    /// </summary>
    public static string ForAnnotation(AnnotationEntry entry, AnnotationExpansion? expansion)
    {
        var markdown = new StringBuilder();
        markdown.Append("```nebra\n").Append(AnnotationCatalog.Signature(entry)).Append("\n```");
        markdown.Append("\n\nApplies to ").Append(AnnotationCatalog.TargetsText(entry));

        if (entry.SourcePath == null)
        {
            markdown.Append(" · built into the compiler");
        }
        else
        {
            var link = OmniSharp.Extensions.LanguageServer.Protocol.DocumentUri.FromFileSystemPath(entry.SourcePath);
            markdown.Append(" · defined in [").Append(Path.GetFileName(entry.SourcePath)).Append("](").Append(link).Append(')');
        }

        if (!string.IsNullOrEmpty(entry.Documentation))
        {
            markdown.Append("\n\n---\n\n").Append(entry.Documentation);
        }

        if (expansion != null)
        {
            markdown.Append("\n\n---\n\n**Expands to:**\n\n```nebra\n").Append(IrPrinter.Print(expansion.Result)).Append("\n```");
        }

        return markdown.ToString();
    }

    public string ForExpression(TypID type)
    {
        result.Types.GetByID(type, out var shown);
        return Render(new HoverText(Format(shown), Mentions: shown));
    }

    private string? ForClassMember(ClassType classType, string ownerName, string name, Side side, DocComment? doc)
    {
        if (classType.InstanceFields.TryGetValue(name, out var field))
        {
            var access = classType.PrivateMembers.Contains(name) ? "private " : classType.ProtectedMembers.Contains(name) ? "protected " : "";
            var kind = classType.StaticFields.Contains(name) ? "static field" : "field";
            return Render(new HoverText($"({access}{kind}) {ownerName}.{name}: {Format(field.Type)}", side, doc, field.Type));
        }

        var getter = classType.Getters.GetValueOrDefault(name);
        var accessors = new List<string>();
        if (getter != null) accessors.Add($"get {ownerName}.{name}: {Format(getter.ReturnType)}");
        if (classType.Setters.TryGetValue(name, out var setter)) accessors.Add($"set {ownerName}.{name}({string.Join(", ", TypedParameters(setter, skipSelf: true))})");
        return accessors.Count == 0 ? null : Render(new HoverText(string.Join('\n', accessors), side, doc, getter?.ReturnType));
    }

    /// <summary>The hover for the methods <paramref name="name"/> of <paramref name="owner"/>, each with its signature in a line of its own.</summary>
    private string ForMethods(Type owner, string name, List<CallSignature> methods)
    {
        var side = methods.Aggregate(Side.None, (sides, method) => sides | _sides.Of(method));
        var code = methods.Select(method => SignatureOf(method, method.Owner ?? owner, name));
        return Render(new HoverText(string.Join('\n', code), side, FirstDoc(methods) ?? FirstDoc(CallSignatures.OfMember(result, owner, name)), methods[0].Function.ReturnType));
    }

    private string SignatureOf(CallSignature method, Type owner, string name)
    {
        var ownerName = NameOf(owner);
        return owner switch
        {
            ClassType when IsOperator(owner, name) => Signature("operator", OperatorSymbol(name), method.Function, method.DeclaredParameters, skipSelf: true),
            ClassType classType when classType.StaticMethodOverloads.GetValueOrDefault(name)?.Contains(method.Function) == true =>
                Signature($"{Access(classType, name)}static function", $"{ownerName}.{name}", method.Function, method.DeclaredParameters, skipSelf: false),
            ClassType classType => Signature(
                $"{Access(classType, name)}function", $"{ownerName}:{name}", method.Function, method.DeclaredParameters, skipSelf: true),
            InterfaceType interfaceType when !interfaceType.IsFunctionMember(name) => Signature("method", $"{ownerName}:{name}", method.Function, method.DeclaredParameters, skipSelf: false),
            _ => Signature("function", $"{ownerName}.{name}", method.Function, method.DeclaredParameters, skipSelf: false),
        };
    }

    /// <summary>The keyword that keeps <paramref name="member"/> inside of the class, with a blank after it; an empty text for a public member.</summary>
    private static string Access(ClassType classType, string member)
    {
        return classType.PrivateMembers.Contains(member) ? "local " : classType.ProtectedMembers.Contains(member) ? "protected " : "";
    }

    private static bool IsField(Type owner, string name) => owner switch
    {
        ClassType classType => classType.InstanceFields.ContainsKey(name) || classType.Getters.ContainsKey(name),
        InterfaceType interfaceType => interfaceType.Fields.ContainsKey(name),
        _ => false,
    };

    private string? ForEnumMember(EnumType enumType, string name)
    {
        var member = enumType.Members.FirstOrDefault(candidate => candidate.Name == name);
        if (member == null) return null;

        var declaration = DeclarationOf(enumType) as EnumDecl;
        var doc = declaration?.Members.FirstOrDefault(candidate => candidate.Name.Name == name)?.Doc;
        var code = $"(enum member) {enumType.Name}.{EnumMember(member)}";
        return Render(new HoverText(code, _sides.Of(enumType), doc, enumType));
    }

    /// <summary>The hover for <paramref name="member"/>, which an <c>extend</c> block adds to a type.</summary>
    private string? ForExtension(ExtensionMethodNode member)
    {
        if (member is not { Target: { } target, Signature: { } signature }) return null;

        var name = member.Name.Name;
        var code = member.Kind switch
        {
            ExtensionMemberKind.Getter => $"get {NameOf(target)}.{name}: {Format(signature.ReturnType)}",
            ExtensionMemberKind.Operator => Signature("operator", OperatorSymbol(name), signature, member.Parameters, skipSelf: true),
            _ => Signature("function", $"{NameOf(target)}:{name}", signature, member.Parameters, skipSelf: true),
        };
        return Render(new HoverText($"{code}\n-- extension", _sides.Of(member), member.Doc, signature.ReturnType));
    }

    /// <summary>The hover for the operator declared at the one-based position, by a class or an <c>extend</c> block; null where none is.</summary>
    public (string Content, Diagnostics.TextSpan Span)? ForOperatorAt(int line, int col)
    {
        foreach (var node in result.NodeRegistry.Values)
        {
            if (node is ExtendDecl extend
                && extend.Methods.Find(member => member.Kind == ExtensionMemberKind.Operator && SourceRegions.Contains(member.Name.Span, line, col)) is { } added
                && ForExtension(added) is { } extension)
            {
                return (extension, added.Name.Span);
            }

            if (node is not ClassDecl declaration || declaration.Methods.Find(method => method.IsOperator && SourceRegions.Contains(method.Name.Span, line, col)) is not { } declared) continue;
            if (result.Snapshot.Names.TypeOf(declaration.Name.Sym) is not { } owner) continue;

            var signature = CallSignatures.DeclaredIn(result.Snapshot.Names, owner, declared.Name.Name).FirstOrDefault(method => ReferenceEquals(method.Declaration, declared.Name));
            return signature == null ? null : (ForMethods(owner, declared.Name.Name, [signature]), declared.Name.Span);
        }

        return null;
    }

    private static string OperatorSymbol(string metamethod) => Compiler.Passes.InferTypesPass.OperatorSymbol(metamethod);

    private string Render(HoverText text)
    {
        var markdown = new StringBuilder();
        markdown.Append("```nebra\n").Append(text.Code).Append("\n```");

        var side = workspace.Settings.SideInHover ? SideMarkers.NameOf(text.Side) : null;
        if (side != null)
        {
            markdown.Append("\n\n").Append(SideIcon(side)).Append(" runs on the **").Append(side).Append("**");
        }

        var mentions = text.Mentions == null ? null : workspace.FormatTypeReferencesLine(result, text.Mentions);
        if (!string.IsNullOrEmpty(mentions))
        {
            markdown.Append("\n\n").Append(mentions);
        }

        var doc = text.Doc == null ? null : DocMarkdown.Render(text.Doc);
        if (!string.IsNullOrEmpty(doc))
        {
            markdown.Append("\n\n---\n\n").Append(doc);
        }

        return markdown.ToString();
    }

    private static string SideIcon(string side)
    {
        return side switch
        {
            SideMarkers.Client => "🟧",
            SideMarkers.Server => "🟦",
            _ => "🟩"
        };
    }

    /// <summary>A class, interface or enum as declared, listing its public members.</summary>
    private string Body(Type type)
    {
        return type switch
        {
            ClassType classType => ClassBody(classType),
            InterfaceType interfaceType => InterfaceBody(interfaceType),
            EnumType enumType => EnumBody(enumType),
            _ => Format(type)
        };
    }

    private string ClassBody(ClassType classType)
    {
        var header = new StringBuilder(classType.IsAbstract ? "abstract class " : "class ").Append(classType.Name)
            .Append(NebraProject.FormatTypeParameters(result.Types, classType.TypeParams));
        if (classType.BaseClass != null) header.Append(" extends ").Append(Format(classType.BaseClass));
        if (classType.Interfaces.Count > 0) header.Append(" implements ").Append(string.Join(", ", classType.Interfaces.Select(Format)));

        var members = new List<string>();
        members.AddRange(classType.InstanceFields.Where(entry => IsPublic(classType, entry.Key))
            .Select(entry => $"{(classType.StaticFields.Contains(entry.Key) ? "static " : "")}{entry.Key}: {Format(entry.Value.Type)}"));
        if (classType.ConstructorOverloads.Count > 0) members.AddRange(classType.ConstructorOverloads.Select(Constructor));
        else if (classType.ConstructorType != null) members.Add(Constructor(classType.ConstructorType));
        members.AddRange(classType.Getters.Keys.Union(classType.Setters.Keys).Where(name => IsPublic(classType, name)).SelectMany(name => Accessors(classType, name)));
        members.AddRange(Overloads(classType.MethodOverloads, "function", skipSelf: true));
        members.AddRange(Overloads(classType.StaticMethodOverloads, "static function", skipSelf: false));

        return Block(header.ToString(), members);

        IEnumerable<string> Overloads(Dictionary<string, List<FunctionType>> methods, string keyword, bool skipSelf) => methods
            .Where(entry => IsPublic(classType, entry.Key))
            .SelectMany(entry => entry.Value.Select(overload => IsOperator(classType, entry.Key)
                ? Signature("operator", OperatorSymbol(entry.Key), overload, null, skipSelf)
                : Signature(keyword, entry.Key, overload, null, skipSelf)));
    }

    /// <summary>
    /// Whether the method <paramref name="name"/> of <paramref name="owner"/> is an operator, which is
    /// kept under the name of its metamethod. A class of the standard library may have a function of
    /// such a name instead.
    /// </summary>
    private bool IsOperator(Type owner, string name)
    {
        return OperatorSymbol(name) != name && (DeclarationOf(owner) is not ClassDecl declaration || declaration.Methods.Find(method => method.Name.Name == name) is null or { IsOperator: true });
    }

    /// <summary>The getter and the setter <paramref name="name"/> of the class, as far as it has them.</summary>
    private IEnumerable<string> Accessors(ClassType classType, string name)
    {
        if (classType.Getters.TryGetValue(name, out var getter)) yield return $"get {name}(): {Format(getter.ReturnType)}";
        if (classType.Setters.TryGetValue(name, out var setter)) yield return $"set {name}({string.Join(", ", TypedParameters(setter, skipSelf: true))})";
    }

    private string Constructor(FunctionType constructor)
    {
        return $"constructor({string.Join(", ", TypedParameters(constructor, skipSelf: false))})";
    }

    private static bool IsPublic(ClassType classType, string member)
    {
        return !classType.ProtectedMembers.Contains(member) && !classType.PrivateMembers.Contains(member);
    }

    private string InterfaceBody(InterfaceType interfaceType)
    {
        if (interfaceType.IsIntrinsic)
            return $"type {interfaceType.Name}<{string.Join(", ", interfaceType.TypeParams.Select(parameter => parameter.Name))}>";

        var header = (interfaceType.IsContract ? "contract " : "interface ") + interfaceType.Name + NebraProject.FormatTypeParameters(result.Types, interfaceType.TypeParams);
        if (interfaceType.BaseInterfaces.Count > 0) header += " extends " + string.Join(", ", interfaceType.BaseInterfaces.Select(Format));

        var members = new List<string>();
        members.AddRange(interfaceType.Fields.Select(entry => $"{entry.Key}: {Format(entry.Value.Type)}"));
        foreach (var name in interfaceType.Methods.Keys)
        {
            var keyword = interfaceType.IsFunctionMember(name) ? "function" : "method";
            members.AddRange(CallSignatures.DeclaredIn(result.Snapshot.Names, interfaceType, name)
                .Select(method => Signature(keyword, name, method.Function, method.DeclaredParameters, skipSelf: false)));
        }

        return Block(header, members);
    }

    private string EnumBody(EnumType enumType)
    {
        return Block("enum " + enumType.Name, enumType.Members.Select(EnumMember).ToList());
    }

    private static string Block(string header, List<string> members)
    {
        var block = new StringBuilder(header).Append('\n');
        foreach (var member in members.Take(MaxListedMembers))
        {
            block.Append("    ").Append(member).Append('\n');
        }

        if (members.Count > MaxListedMembers)
        {
            block.Append("    -- ").Append(members.Count - MaxListedMembers).Append(" more\n");
        }

        return block.Append("end").ToString();
    }

    private static string EnumMember(EnumType.Member member) => member.Value switch
    {
        null => member.Name,
        string text => $"{member.Name} = {LuaString.Quote(text)}",
        var number => $"{member.Name} = {Convert.ToString(number, CultureInfo.InvariantCulture)}",
    };

    /// <summary>
    /// A function as it is declared: <paramref name="keyword"/>, the name, the type parameters,
    /// every parameter with its type and default, and the return type. Parameter names and defaults come from the
    /// declaration when there is one; a method's implicit <c>self</c> is left out.
    /// </summary>
    private string Signature(string keyword, string name, FunctionType function, List<Parameter>? declared, bool skipSelf)
    {
        var parameters = declared != null ? DeclaredParameters(function, declared) : TypedParameters(function, skipSelf);
        var async = function.IsAsync ? "async " : "";
        var head = name.Length == 0 ? keyword : $"{keyword} {name}";
        var typeParameters = NebraProject.FormatTypeParameters(result.Types, function.TypeParams);
        return $"{async}{head}{typeParameters}({string.Join(", ", parameters)}): {NebraProject.FormatResult(result.Types, function)}";
    }

    private IEnumerable<string> DeclaredParameters(FunctionType function, List<Parameter> declared)
    {
        var hasImplicitSelf = function.ParamNames is ["self", ..] && declared is not [{ Name.Name: "self" }, ..];
        var typeIndex = hasImplicitSelf ? 1 : 0;
        foreach (var parameter in declared)
        {
            if (parameter.IsVararg)
            {
                var name = parameter.Name.Name == "..." ? "" : parameter.Name.Name;
                yield return $"...{name}: {Format(function.VarargType)}";
                continue;
            }

            var type = typeIndex < function.ParamTypes.Count ? Format(function.ParamTypes[typeIndex]) : "any";
            typeIndex++;
            yield return parameter.DefaultValue == null
                ? $"{parameter.Name.Name}: {type}"
                : $"{parameter.Name.Name}: {type} = {DefaultText(parameter.DefaultValue)}";
        }
    }

    private IEnumerable<string> TypedParameters(FunctionType function, bool skipSelf)
    {
        var first = skipSelf && function.ParamNames.Count > 0 && function.ParamNames[0] == "self" ? 1 : 0;
        for (var index = first; index < function.ParamTypes.Count; index++)
        {
            var optional = function.DefaultParams.Contains(index) ? " = ..." : "";
            yield return function.WrittenParamName(index) is { } name ? $"{name}: {Format(function.ParamTypes[index])}{optional}" : Format(function.ParamTypes[index]);
        }

        if (function.IsVararg)
        {
            yield return $"...: {Format(function.VarargType)}";
        }
    }

    private static string DefaultText(Expr value)
    {
        return value switch
        {
            NumberLiteralExpr number => number.Raw,
            StringLiteralExpr text => $"\"{text.Value}\"",
            BoolLiteralExpr flag => flag.Value ? "true" : "false",
            NilLiteralExpr => "nil",
            _ => "..."
        };
    }

    /// <summary>A declared module as it is written, with the names of what it declares.</summary>
    private static string ModuleSummary(DeclareModuleDecl module)
    {
        var members = module.Members.Select(member => member switch
        {
            DeclareFunctionDecl function => $"function {string.Join(".", function.NamePath.Select(name => name.Name))}",
            DeclareVariableDecl variable => variable.Name.Name,
            ClassDecl classDecl => $"class {classDecl.Name.Name}",
            InterfaceDecl interfaceDecl => $"{(interfaceDecl.IsContract ? "contract" : "interface")} {interfaceDecl.Name.Name}",
            EnumDecl enumDecl => $"enum {enumDecl.Name.Name}",
            _ => null,
        }).OfType<string>().Select(line => "    " + line);
        return string.Join("\n", [$"declare module \"{module.ModuleName.Name}\"", .. members, "end"]);
    }

    private static string FunctionKeyword(Node? declaration)
    {
        return declaration switch
        {
            LocalFunctionDecl => "local function",
            DeclareFunctionDecl => "declare function",
            _ => "function"
        };
    }

    private static string VariableKeyword(Node? declaration)
    {
        return declaration switch
        {
            LocalDecl { IsMutable: true } => "local mut",
            DeclareVariableDecl => "declare",
            Parameter or ClassDecl => "(parameter)",
            _ => "local"
        };
    }

    private Node? DeclarationOf(Symbol symbol)
    {
        if (symbol.DeclaringNode == NodeID.Invalid) return null;
        if (result.NodeRegistry.TryGetValue(symbol.DeclaringNode, out var local)) return local;
        return result.Snapshot.TryGetDeclaration(symbol.DeclaringNode, out var node) ? node : null;
    }

    private Node? DeclarationOf(Type type) => result.Snapshot.Names.DeclarationOf(type);

    /// <summary>The documentation written on the declaration of <paramref name="member"/> in <paramref name="owner"/>.</summary>
    private DocComment? MemberDoc(Type owner, string member)
    {
        return DeclarationOf(owner) switch
        {
            ClassDecl classDecl => classDecl.Methods.FirstOrDefault(method => method.Name.Name == member)?.Doc
                ?? classDecl.Fields.FirstOrDefault(field => field.Name.Name == member)?.Doc
                ?? classDecl.Accessors.FirstOrDefault(accessor => accessor.Name.Name == member)?.Doc,
            InterfaceDecl interfaceDecl => interfaceDecl.Methods.FirstOrDefault(method => method.Name.Name == member)?.Doc
                ?? interfaceDecl.Fields.FirstOrDefault(field => field.Name.Name == member)?.Doc,
            _ => null
        };
    }

    private string NameOf(Type type)
    {
        return type switch
        {
            ClassType classType => classType.Name,
            InterfaceType interfaceType => interfaceType.Name,
            EnumType enumType => enumType.Name,
            _ => Format(type)
        };
    }

    private string Format(Type? type)
    {
        return type == null ? "any" : NebraProject.FormatType(result.Types, type);
    }

    private static Type WithoutNil(Type type)
    {
        if (type is not UnionType union) return type;

        var present = union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).ToList();
        return present.Count == 1 ? WithoutNil(present[0]) : type;
    }
}
