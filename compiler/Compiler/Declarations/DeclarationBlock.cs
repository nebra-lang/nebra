using System.Text;
using Nebra.Compiler.Annotations;
using Nebra.Compiler.Codegen;
using Nebra.Compiler.Passes;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Declarations;

/// <summary>
/// One <c>declare module</c> while it is written, or, without a <paramref name="name"/>, the
/// global declarations of a file. Knows which names it holds, so a type of another module is
/// imported once and under a name that is still free.
/// </summary>
internal sealed class DeclarationBlock(PassContext context, DeclarationGenerator generator, string? name)
{
    private const string Indent = "    ";

    private readonly ConstantFolder _folder = new(LuaFeatureSet.For(context.Config.Target), LuaGenerator.ConcatOperator(context.Config));
    private readonly HashSet<string> _taken = new(StringComparer.Ordinal);
    private readonly Dictionary<NameRef, string> _typeNames = new(ReferenceEqualityComparer.Instance);
    private readonly SortedDictionary<string, SortedSet<string>> _imports = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, string> _hidden = new(StringComparer.Ordinal);
    private readonly List<string> _reExports = [];
    private readonly StringBuilder _text = new();
    private readonly StringBuilder _doc = new();
    private readonly string _indent = name == null ? "" : Indent;
    private readonly Dictionary<Decl, string> _origins = new(ReferenceEqualityComparer.Instance);
    private string? _returned;

    public string? Name { get; } = name;

    public bool IsEmpty => _text.Length == 0 && _hidden.Count == 0 && _reExports.Count == 0;

    /// <summary>The finished block.</summary>
    public string Text()
    {
        var text = new StringBuilder();
        if (Name != null) text.Append(_doc);
        if (_returned != null) text.Append($"@{BuiltinAnnotations.Compiled}({BuiltinAnnotations.Returned} = {LuaString.Quote(_returned)})\n");
        if (Name != null) text.Append("declare module ").Append(LuaString.Quote(Name)).Append('\n');
        foreach (var reExport in _reExports) text.Append(_indent).Append(reExport).Append('\n');
        foreach (var (module, names) in _imports)
            text.Append(_indent).Append($"import type {{ {string.Join(", ", names)} }} from {LuaString.Quote(module)}\n");
        text.Append(_text);
        foreach (var declaration in _hidden.Values) text.Append(declaration);
        if (Name != null) text.Append("end\n");
        return text.ToString();
    }

    #region Names

    /// <summary>Keeps the names <paramref name="statements"/> declare or pass on free from other uses.</summary>
    public void Reserve(IEnumerable<Stmt> statements)
    {
        foreach (var statement in statements)
        {
            if (statement is ImportStmt { IsReExport: true } reExport)
            {
                _taken.UnionWith(reExport.Specifiers.Select(specifier => (specifier.Alias ?? specifier.Name).Name));
                continue;
            }

            if (((statement as ExportStmt)?.Declaration ?? statement as Decl) is not { } declaration) continue;

            _taken.UnionWith(ResolveImportsPass.DeclaredNames(declaration).Select(declared => declared.Name));
            if (DeclarationGenerator.NameOf(declaration) is { } type) _typeNames[type] = type.Name;
        }
    }

    /// <summary>The name the type declared at <paramref name="declaredAt"/> has in its own block.</summary>
    public string NameOf(NameRef declaredAt) => _typeNames.TryGetValue(declaredAt, out var known) ? known : _typeNames[declaredAt] = FreeName(declaredAt.Name);

    /// <summary>Takes note of a type the block has to declare without exporting it; false when it has it already.</summary>
    public bool AddHidden(NameRef declaredAt)
    {
        if (_typeNames.ContainsKey(declaredAt)) return false;

        NameOf(declaredAt);
        return true;
    }

    /// <summary>The name a type of another module has here, importing it on first use.</summary>
    public string Import(string module, string type, NameRef declaredAt)
    {
        if (_typeNames.TryGetValue(declaredAt, out var known)) return known;

        var local = _typeNames[declaredAt] = FreeName(type);
        if (!_imports.TryGetValue(module, out var names)) _imports[module] = names = new SortedSet<string>(StringComparer.Ordinal);
        names.Add(local == type ? type : $"{type} as {local}");
        return local;
    }

    private string FreeName(string wanted)
    {
        var free = wanted;
        for (var number = 2; !_taken.Add(free); number++) free = wanted + number;
        return free;
    }

    private string NameOf(Type type, string typeName) => generator.NameIn(this, DeclarationGenerator.DeclarationOf(type), typeName);

    #endregion

    #region Members

    /// <summary>Writes what the statements of a file export.</summary>
    public void WriteExports(PackageContext package, PreparsedFile file)
    {
        var exports = ExportsOf(file);
        DocCommentWriter.Write(_doc, "", file.Hir.Doc);
        WriteReExports(package, exports.OfType<ImportStmt>());
        foreach (var statement in exports.Where(statement => statement is not ImportStmt))
        {
            if (((statement as ExportStmt)?.Declaration ?? statement as Decl) is { } declaration) Write(_text, package, declaration, "");
        }

        if (!file.IsDeclarationFile && file.Hir.Return is { Values: [var value, ..] }) WriteReturned(package, file, value);
    }

    /// <summary>
    /// Writes the value a module returns instead of exporting names, under the name it has there. The
    /// module is marked with it, so importers get the value and cannot import the name.
    /// </summary>
    private void WriteReturned(PackageContext package, PreparsedFile file, Expr value)
    {
        if (value.Type == context.Types.PrimNil.ID) return;

        if (value is NameExpr { Name: var name })
        {
            var declarations = ReturnedValue.DeclarationsOf(file);
            foreach (var declaration in declarations) Write(_text, package, declaration, DeclarationGenerator.NameOf(declaration) != null ? "local " : "");
            if (declarations.Count > 0)
            {
                _returned = name.Name;
                return;
            }

            if (file.Hir.Imports.FirstOrDefault(import => import.Kind == ImportKind.Named && import.Specifiers.Exists(specifier => (specifier.Alias ?? specifier.Name).Sym == name.Sym)) is { } import)
            {
                WriteReExport(package, import, import.Specifiers.Where(specifier => (specifier.Alias ?? specifier.Name).Sym == name.Sym).ToList());
                _returned = name.Name;
                return;
            }
        }

        _returned = FreeName("value");
        _text.Append(_indent);
        WriteVariable(_text, _returned, context.Types.GetByID(value.Type, out var type) ? type : null);
    }

    /// <summary>The statements of a file its importers see: all of them in a declaration file that marks none with <c>export</c>.</summary>
    public static List<Stmt> ExportsOf(PreparsedFile file)
    {
        var body = file.Hir.Body;
        return file.IsDeclarationFile && !body.OfType<ExportStmt>().Any()
            ? body.Where(statement => statement is Decl or ImportStmt { IsReExport: true }).ToList()
            : body.Where(statement => statement is ExportStmt or ImportStmt { IsReExport: true } or ExtendDecl { IsExported: true }).ToList();
    }

    /// <summary>Writes one block of a module that is declared by hand.</summary>
    public void WriteModule(PackageContext package, PreparsedFile file, DeclareModuleDecl module)
    {
        DocCommentWriter.Write(_doc, "", module.Doc);
        WriteReExports(package, module.Imports.Where(import => import.IsReExport));
        foreach (var member in module.Members) Write(_text, package, member, module.Hidden.Contains(member) ? "local " : "");
    }

    /// <summary>Writes a type that is mentioned without being exported.</summary>
    /// <param name="home">The declaration of the type.</param>
    /// <param name="origin">The module of another package the type belongs to, or <c>null</c> for one of this package.</param>
    public void WriteHidden(TypeHome home, string? origin = null)
    {
        if (origin != null) _origins[home.Declaration] = BuiltinAnnotations.ExtractCompiled(AnnotationsOf(home.Declaration), BuiltinAnnotations.Origin) ?? origin;
        var text = new StringBuilder();
        Write(text, home.Package, home.Declaration, Name == null ? "declare " : "local ");
        _hidden[NameOf(DeclarationGenerator.NameOf(home.Declaration)!)] = text.ToString();
    }

    private void WriteReExports(PackageContext package, IEnumerable<ImportStmt> reExports)
    {
        foreach (var reExport in reExports.Where(reExport => reExport.Specifiers.Count > 0)) WriteReExport(package, reExport, reExport.Specifiers);
    }

    private void WriteReExport(PackageContext package, ImportStmt import, List<ImportSpecifier> specifiers)
    {
        foreach (var bound in specifiers.Select(specifier => specifier.Alias ?? specifier.Name))
        {
            if (package.Syms.GetByID(bound.Sym, out var symbol) && symbol.ImportedKind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Enum
                && context.Types.GetByID(symbol.Type, out var type) && DeclarationGenerator.DeclarationOf(type) is { } declaredAt)
                _typeNames.TryAdd(declaredAt, bound.Name);
        }

        var names = specifiers.Select(specifier => specifier.Name.Name + (specifier.Alias != null ? " as " + specifier.Alias.Name : ""));
        _reExports.Add($"export {{ {string.Join(", ", names)} }} from {LuaString.Quote(generator.ModuleOf(import))}");
    }

    private void Write(StringBuilder text, PackageContext package, Decl declaration, string prefix)
    {
        switch (declaration)
        {
            case FunctionDecl { NamePath: [var function], MethodName: null } declared:
                WriteFunction(text, package, declared, prefix, function, declared.TypeParams, declared.Parameters, declared.Annotations);
                break;
            case FunctionDecl { NamePath: [var table, ..] } declared:
                WriteVariable(text, package, declared, prefix, table, []);
                break;
            case LocalFunctionDecl declared:
                WriteFunction(text, package, declared, prefix, declared.Name, declared.TypeParams, declared.Parameters, declared.Annotations);
                break;
            case DeclareFunctionDecl { NamePath: [var function], MethodName: null } declared:
                WriteFunction(text, package, declared, prefix, function, declared.TypeParams, declared.Parameters, declared.Annotations);
                break;
            case LocalDecl declared:
                foreach (var variable in declared.Variables) WriteVariable(text, package, declared, prefix, variable.Name, declared.Annotations);
                break;
            case DeclareVariableDecl declared:
                WriteVariable(text, package, declared, prefix, declared.Name, declared.Annotations);
                break;
            case EnumDecl declared:
                WriteEnum(text, package, declared, prefix);
                break;
            case ClassDecl declared:
                WriteClass(text, package, declared, prefix);
                break;
            case InterfaceDecl declared:
                WriteInterface(text, package, declared, prefix);
                break;
            case ExtendDecl declared:
                WriteExtension(text, package, declared);
                break;
        }
    }

    private void WriteFunction(StringBuilder text, PackageContext package, Decl declaration, string prefix, NameRef function,
        List<TypeParamDef> typeParameters, List<Parameter> parameters, List<Annotation> annotations)
    {
        if (TypeOf(package, function) is not FunctionType type) return;

        WriteHeader(text, _indent, declaration.Doc, annotations);
        text.Append(_indent).Append(prefix).Append(type.IsAsync ? "async function " : "function ").Append(function.Name)
            .Append(TypeParameters(typeParameters)).Append(Signature(package, parameters)).Append(Returning(type)).Append('\n');
    }

    /// <summary>
    /// Writes a variable. One that holds a function is written as that function, which can say
    /// more than a function type: defaults, a type predicate and <c>async</c>.
    /// </summary>
    private void WriteVariable(StringBuilder text, PackageContext package, Decl declaration, string prefix, NameRef variable, List<Annotation> annotations)
    {
        WriteHeader(text, _indent, declaration.Doc, annotations, ConstantMark(package, declaration, variable));
        text.Append(_indent).Append(prefix);
        WriteVariable(text, variable.Name, TypeOf(package, variable));
    }

    private void WriteVariable(StringBuilder text, string variable, Type? type)
    {
        switch (type)
        {
            case FunctionType { Overloads: { Count: > 0 } overloads }:
                text.Append(string.Join(_indent, overloads.Select(overload => FunctionNamed(variable, overload))));
                break;
            case FunctionType function:
                text.Append(FunctionNamed(variable, function));
                break;
            default:
                text.Append(variable).Append(": ").Append(type != null ? Format(type) : "any").Append('\n');
                break;
        }
    }

    private string FunctionNamed(string name, FunctionType function) =>
        $"{(function.IsAsync ? "async function " : "function ")}{name}{OpenTypeParameters(function)}{Signature(function)}{Returning(function)}\n";

    private void WriteEnum(StringBuilder text, PackageContext package, EnumDecl declaration, string prefix)
    {
        var values = (TypeOf(package, declaration.Name) as EnumType)?.Members.DistinctBy(member => member.Name).ToDictionary(member => member.Name, member => member.Value) ?? [];

        WriteHeader(text, _indent, declaration.Doc, declaration.Annotations, CompiledMark(declaration, declaration.IsDeclare, TypeOf(package, declaration.Name)));
        text.Append(_indent).Append(prefix).Append("enum ").Append(NameOf(declaration.Name)).Append('\n');
        foreach (var member in declaration.Members)
        {
            DocCommentWriter.Write(text, _indent + Indent, member.Doc);
            text.Append(_indent).Append(Indent).Append(member.Name.Name);
            if (values.GetValueOrDefault(member.Name.Name) is { } value) text.Append(" = ").Append(_folder.Write(value));
            text.Append('\n');
        }

        text.Append(_indent).Append("end\n");
    }

    private void WriteClass(StringBuilder text, PackageContext package, ClassDecl declaration, string prefix)
    {
        if (TypeOf(package, declaration.Name) is not ClassType type) return;

        WriteHeader(text, _indent, declaration.Doc, declaration.Annotations, CompiledMark(declaration, declaration.IsDeclare, type));
        text.Append(_indent).Append(prefix);
        if (declaration.IsAbstract) text.Append("abstract ");
        if (declaration.IsSealed) text.Append("sealed ");
        text.Append("class ").Append(NameOf(declaration.Name)).Append(TypeParameters(declaration.TypeParams));
        if (type.BaseClass != null) text.Append(" extends ").Append(Format(type.BaseClass));
        if (type.Interfaces.Count > 0) text.Append(" implements ").Append(string.Join(", ", type.Interfaces.Select(Format)));
        text.Append('\n');

        var indent = _indent + Indent;
        foreach (var field in declaration.Fields)
        {
            WriteHeader(text, indent, field.Doc, field.Annotations);
            var fieldType = field.IsLocal || !type.InstanceFields.TryGetValue(field.Name.Name, out var known) ? "any" : Format(known.Type);
            text.Append(indent).Append(Visibility(field.IsLocal, field.IsProtected)).Append(field.IsStatic ? "static " : "")
                .Append(field.Name.Name).Append(": ").Append(fieldType).Append('\n');
        }

        foreach (var (index, constructor) in declaration.Constructors.Index())
        {
            WriteHeader(text, indent, constructor.Doc, constructor.Annotations,
                OverloadMark(OverloadNames.Constructor, type.ConstructorNames.ElementAtOrDefault(index), type.ConstructorOverloads.ElementAtOrDefault(index), hasSelf: false));
            text.Append(indent).Append(constructor.IsLocal ? "local " : "").Append("constructor").Append(Signature(package, constructor.Parameters)).Append('\n');
        }

        var written = new Dictionary<(string, bool), int>();
        foreach (var method in declaration.Methods)
        {
            var overload = written.GetValueOrDefault((method.Name.Name, method.IsStatic));
            written[(method.Name.Name, method.IsStatic)] = overload + 1;
            WriteMethod(text, indent, package, method, MethodType(type, method, overload), OverloadNames.Of(type, method.Name.Name, overload, method.IsStatic));
        }

        foreach (var accessor in declaration.Accessors)
        {
            var isGetter = accessor.Kind == AccessorKind.Getter;
            var signature = (isGetter ? type.Getters : type.Setters).GetValueOrDefault(accessor.Name.Name);
            WriteHeader(text, indent, accessor.Doc, accessor.Annotations);
            text.Append(indent).Append(accessor.IsOverride ? "override " : "").Append(isGetter ? "get " : "set ").Append(accessor.Name.Name)
                .Append(Signature(package, accessor.Parameters)).Append(isGetter && signature != null ? Returning(signature) : "").Append('\n');
        }

        text.Append(_indent).Append("end\n");
    }

    private static FunctionType? MethodType(ClassType type, ClassMethodNode method, int overload)
    {
        var overloads = (method.IsStatic ? type.StaticMethodOverloads : type.MethodOverloads).GetValueOrDefault(method.Name.Name);
        return overloads != null && overload < overloads.Count
            ? overloads[overload]
            : (method.IsStatic ? type.StaticMethods : type.Methods).GetValueOrDefault(method.Name.Name);
    }

    /// <summary>
    /// Writes a method. One only its class may call is declared without its types, enough to tell
    /// a use of it elsewhere from a member that does not exist.
    /// </summary>
    private void WriteMethod(StringBuilder text, string indent, PackageContext package, ClassMethodNode method, FunctionType? type, string? luaName)
    {
        WriteHeader(text, indent, method.Doc, method.Annotations, OverloadMark(method.Name.Name, luaName, method.IsLocal ? null : type, !method.IsStatic));
        text.Append(indent);
        if (method.IsOperator)
        {
            text.Append("operator ").Append(InferTypesPass.OperatorSymbol(method.Name.Name));
        }
        else
        {
            text.Append(Visibility(method.IsLocal, method.IsProtected)).Append(method.IsStatic ? "static " : "").Append(method.IsOverride ? "override " : "")
                .Append(method.IsAbstract ? "abstract " : "").Append(method.IsAsync ? "async " : "").Append("function ").Append(method.Name.Name);
        }

        text.Append(method.IsLocal
            ? "(...: any): any"
            : TypeParameters(method.TypeParams) + Signature(package, method.Parameters) + (type != null ? Returning(type) : "")).Append('\n');
    }

    private void WriteInterface(StringBuilder text, PackageContext package, InterfaceDecl declaration, string prefix)
    {
        if (TypeOf(package, declaration.Name) is not InterfaceType type) return;

        WriteHeader(text, _indent, declaration.Doc, declaration.Annotations, CompiledMark(declaration, declaration.IsDeclare, TypeOf(package, declaration.Name)));
        text.Append(_indent).Append(prefix).Append(declaration.IsContract ? "contract " : "interface ").Append(NameOf(declaration.Name))
            .Append(TypeParameters(declaration.TypeParams));
        if (type.BaseInterfaces.Count > 0) text.Append(" extends ").Append(string.Join(", ", type.BaseInterfaces.Select(Format)));
        text.Append('\n');

        var indent = _indent + Indent;
        foreach (var field in declaration.Fields)
        {
            WriteHeader(text, indent, field.Doc, field.Annotations, hasRules: declaration.IsContract);
            text.Append(indent).Append(Type.FieldLabel(field.Name.Name)).Append(": ").Append(Format(field.TypeAnnotation)).Append('\n');
        }

        var written = new Dictionary<string, int>();
        foreach (var method in declaration.Methods)
        {
            var overload = written.GetValueOrDefault(method.Name.Name);
            written[method.Name.Name] = overload + 1;
            var signature = type.MethodOverloads.GetValueOrDefault(method.Name.Name)?.ElementAtOrDefault(overload) ?? type.Methods.GetValueOrDefault(method.Name.Name);
            WriteHeader(text, indent, method.Doc, method.Annotations, DefaultMark(package, method));
            text.Append(indent).Append(method.IsAsync ? "async " : "").Append(method.IsMethod ? "method " : "function ").Append(method.Name.Name)
                .Append(TypeParameters(method.TypeParams)).Append(Signature(package, method.Parameters)).Append(signature != null ? Returning(signature) : "").Append('\n');
        }

        text.Append(_indent).Append("end\n");
    }

    private void WriteExtension(StringBuilder text, PackageContext package, ExtendDecl declaration)
    {
        if (!context.Types.GetByID(declaration.TargetType.ResolvedType, out var target)) return;

        WriteHeader(text, _indent, declaration.Doc, declaration.Annotations);
        text.Append(_indent).Append("extend ").Append(Format(target)).Append('\n');
        var indent = _indent + Indent;
        foreach (var member in declaration.Methods)
        {
            WriteHeader(text, indent, member.Doc, member.Annotations);
            text.Append(indent).Append(member.IsAsync ? "async " : "").Append(member.Kind switch
            {
                ExtensionMemberKind.Getter => "get " + member.Name.Name,
                ExtensionMemberKind.Operator => "operator " + InferTypesPass.OperatorSymbol(member.Name.Name),
                _ => "function " + member.Name.Name + TypeParameters(member.TypeParams),
            });
            text.Append(Signature(package, member.Parameters)).Append(member.Signature != null ? Returning(member.Signature) : Returning(member.ReturnType)).Append('\n');
        }

        text.Append(_indent).Append("end\n");
    }

    private static string Visibility(bool isLocal, bool isProtected) => isLocal ? "local " : isProtected ? "protected " : "";

    #endregion

    #region Headers

    /// <summary>
    /// Writes what stands above a declaration: its documentation and the annotations the compiler
    /// knows itself. Those a project defines have done their work on the sources already, and a marker
    /// one of them left behind has a name that only means something there.
    /// </summary>
    /// <param name="hasRules">Whether it is a field of a contract, where every annotation is a rule.</param>
    private void WriteHeader(StringBuilder text, string indent, Doc.DocComment? doc, List<Annotation> annotations, string? mark = null, bool hasRules = false)
    {
        DocCommentWriter.Write(text, indent, doc);
        if (mark != null) text.Append(indent).Append(mark).Append('\n');
        foreach (var annotation in annotations.Where(annotation => annotation.Name.Name != BuiltinAnnotations.Compiled && (hasRules || BuiltinAnnotations.IsBuiltin(annotation.Name.Name))))
        {
            var arguments = annotation.Args.Select(argument => (argument.Name == null ? "" : argument.Name + " = ") + ArgumentText(argument.Value)).ToList();
            text.Append(indent).Append('@').Append(annotation.Name.Name);
            if (arguments.Count > 0) text.Append('(').Append(string.Join(", ", arguments)).Append(')');
            text.Append('\n');
        }
    }

    private string ArgumentText(Expr argument) => argument switch
    {
        NameExpr named => named.Name.Name,
        DotAccessExpr access => ArgumentText(access.Object) + "." + access.FieldName.Name,
        _ => DefaultText(argument),
    };

    /// <summary>
    /// The mark of a type whose Lua is written by Nebra, with the name reflection knows its module
    /// by, or the one it was declared with.
    /// </summary>
    private string? CompiledMark(Decl declaration, bool isDeclared, Type? type)
    {
        var module = isDeclared
            ? BuiltinAnnotations.ExtractCompiled(AnnotationsOf(declaration))
            : ReflectionRegistry.Namespace(context, declaration.Span.File);
        var arguments = new List<string>();
        if (module != null)
        {
            arguments.Add(LuaString.Quote(module));
            if (type is ClassType { HasInitializer: true }) arguments.Add(LuaString.Quote(BuiltinAnnotations.Initializer));
            if (type is { SharesName: true }) arguments.Add(LuaString.Quote(BuiltinAnnotations.Qualified));
            if (type is ClassType classType) arguments.AddRange(InheritedOverloadMarks(classType));
        }

        if (_origins.TryGetValue(declaration, out var origin)) arguments.Add($"{BuiltinAnnotations.Origin} = {LuaString.Quote(origin)}");
        return arguments.Count == 0 ? null : $"@{BuiltinAnnotations.Compiled}({string.Join(", ", arguments)})";
    }

    /// <summary>The mark of a variable that nobody can assign to, so importers are told that as they are beside its source.</summary>
    private string? ConstantMark(PackageContext package, Decl declaration, NameRef variable)
    {
        if (!package.Syms.GetByID(variable.Sym, out var symbol) || !symbol.Flags.HasFlag(SymbolFlags.Const)) return null;

        var module = BuiltinAnnotations.ExtractCompiled(AnnotationsOf(declaration)) ?? ReflectionRegistry.Namespace(context, declaration.Span.File);
        return $"@{BuiltinAnnotations.Compiled}({LuaString.Quote(module)}, {LuaString.Quote(BuiltinAnnotations.Constant)})";
    }

    /// <summary>
    /// The mark of a method classes need not implement, with the name its module exports the
    /// default implementation by.
    /// </summary>
    private static string? DefaultMark(PackageContext package, InterfaceMethodNode method)
    {
        var export = method.IsDefault
            ? DefaultExportNames.Of(package.Files.First(file => file.Filename == method.Name.Span.File), method)
            : BuiltinAnnotations.ExtractCompiled(method.Annotations);
        return export == null ? null : $"@{BuiltinAnnotations.Compiled}({LuaString.Quote(export)})";
    }

    /// <summary>
    /// The mark of an overload held by the Lua function <paramref name="luaName"/>, where that is not
    /// the name the parameter types of <paramref name="written"/> give in this block. Nothing is
    /// known of one declared without its types.
    /// </summary>
    private string? OverloadMark(string name, string? luaName, FunctionType? written, bool hasSelf)
    {
        if (luaName == null) return null;
        if (written != null && written.ParamTypes.All(KeepsItsName) && OverloadSignature.VariantName(name, written, hasSelf) == luaName) return null;

        return $"@{BuiltinAnnotations.Compiled}({LuaString.Quote(luaName)})";
    }

    /// <summary>
    /// The names <paramref name="type"/> has for overloads it inherits where the types do not give them, and those of the
    /// functions picking among its overloads.
    /// </summary>
    private IEnumerable<string> InheritedOverloadMarks(ClassType type)
    {
        var inherited = type.InheritedOverloadNames.Where(known => !IsGiven(known.Key.Name, known.Key.IsStatic, known.Value)).Select(known => (known.Key.Name, known.Value)).ToList();
        if (inherited.Count > 0) yield return $"{BuiltinAnnotations.Inherited} = {LuaString.Quote(BuiltinAnnotations.WriteNames(inherited))}";

        var pickers = type.OverloadPickers.Where(known => known.Value != null).Select(known => (known.Key.Name, known.Value!)).ToList();
        if (pickers.Count > 0) yield return $"{BuiltinAnnotations.Pickers} = {LuaString.Quote(BuiltinAnnotations.WriteNames(pickers))}";

        bool IsGiven(string name, bool isStatic, string luaName) => OverloadSignature.VisibleOverloads(type, name, isStatic)
            .Exists(overload => overload.LuaName == luaName && overload.Function.ParamTypes.All(KeepsItsName) && OverloadSignature.VariantName(name, overload.Function, !isStatic) == luaName);
    }

    private bool KeepsItsName(Type type) => type switch
    {
        ClassType declared => NameOf(declared, declared.Name) == declared.Name,
        InterfaceType declared => NameOf(declared, declared.Name) == declared.Name,
        EnumType declared => NameOf(declared, declared.Name) == declared.Name,
        TableArrayType array => KeepsItsName(array.ElementType),
        UnionType union => union.Types.All(KeepsItsName),
        _ => true,
    };

    private static List<Annotation> AnnotationsOf(Decl declaration) => declaration switch
    {
        ClassDecl declared => declared.Annotations,
        InterfaceDecl declared => declared.Annotations,
        EnumDecl declared => declared.Annotations,
        DeclareVariableDecl declared => declared.Annotations,
        DeclareFunctionDecl declared => declared.Annotations,
        _ => [],
    };

    #endregion

    #region Signatures

    private Type? TypeOf(PackageContext package, NameRef declared) =>
        package.Syms.GetByID(declared.Sym, out var symbol) && context.Types.GetByID(symbol.Type, out var type) ? type : null;

    private string Signature(PackageContext package, List<Parameter> parameters)
    {
        return "(" + string.Join(", ", parameters.Select(parameter =>
        {
            var type = parameter.TypeAnnotation is { } written && context.Types.GetByID(written.ResolvedType, out var annotated)
                ? annotated
                : parameter.IsVararg ? null : TypeOf(package, parameter.Name);
            var text = type != null ? Format(type) : "any";
            if (parameter.IsVararg) return (parameter.Name.Name == "..." ? "..." : "..." + parameter.Name.Name) + ": " + text;

            return parameter.Name.Name + ": " + text + DefaultOf(parameter);
        })) + ")";
    }

    /// <summary>What says that a parameter may be left out: its default, or that it has one where it has no type and takes <c>nil</c> as well.</summary>
    private string DefaultOf(Parameter parameter)
    {
        if (parameter.DefaultValue != null) return " = " + DefaultText(parameter.DefaultValue);
        return parameter.TypeAnnotation == null && context.Config.Rules.AllowAny ? " = ..." : "";
    }

    private string Signature(FunctionType function)
    {
        var optional = new FunctionType(function.ParamTypes, function.ReturnType).DefaultParams;
        var parameters = function.ParamTypes
            .Select((type, index) => $"{ParameterName(function, index)}: {Format(type)}{(function.DefaultParams.Contains(index) && !optional.Contains(index) ? " = ..." : "")}")
            .ToList();
        if (function.IsVararg) parameters.Add("...: " + (function.VarargType != null ? Format(function.VarargType) : "any"));
        return "(" + string.Join(", ", parameters) + ")";
    }

    private static string ParameterName(FunctionType function, int index) => function.ParamNames[index] is { Length: > 0 } written ? written : "arg" + index;

    /// <summary>
    /// A default as far as it stands for itself: a constant or a table of constants, which a class
    /// implementing an interface takes over. Anything else only says that there is one.
    /// </summary>
    private string DefaultText(Expr value)
    {
        if (_folder.Fold(value) is { } constant) return constant.ToString();
        if (value is not TableConstructorExpr table || !InferTypesPass.IsSelfContainedDefault(value)) return "...";

        var fields = table.Fields.Select(field => field.Kind switch
        {
            TableFieldKind.Named => $"{field.Name!.Name} = {DefaultText(field.Value)}",
            TableFieldKind.Bracket => $"[{DefaultText(field.Key!)}] = {DefaultText(field.Value)}",
            _ => DefaultText(field.Value),
        }).ToList();
        return fields.Count == 0 ? "{}" : $"{{ {string.Join(", ", fields)} }}";
    }

    private string Returning(FunctionType function) => function.Predicate != null
        ? $": {function.Predicate.ParamName} is {Format(function.Predicate.TargetType)}"
        : ": " + Format(function.ReturnType);

    private string Returning(TypeRef? written) => written switch
    {
        null => "",
        TypePredicateRef predicate => $": {predicate.ParamName.Name} is {Format(predicate.TargetType)}",
        _ => ": " + Format(written),
    };

    /// <summary>
    /// The type parameters of a generic declaration as they are written, bounds included, such as
    /// <c>&lt;T extends Shape implements Named, U&gt;</c>; empty for a declaration without any.
    /// </summary>
    private string TypeParameters(List<TypeParamDef> parameters)
    {
        if (parameters.Count == 0) return "";

        return "<" + string.Join(", ", parameters.Select(parameter =>
        {
            var extends = parameter.ExtendsBound != null ? " extends " + Format(parameter.ExtendsBound) : "";
            var implements = parameter.ImplementsBounds.Count > 0 ? " implements " + string.Join(", ", parameter.ImplementsBounds.Select(Format)) : "";
            return parameter.Name.Name + extends + implements;
        })) + ">";
    }

    /// <summary>The type parameters a function held by a variable leaves open.</summary>
    private string OpenTypeParameters(FunctionType function)
    {
        var parameters = TypeParametersIn(function).DistinctBy(parameter => parameter.Name).ToList();
        if (parameters.Count == 0) return "";

        return "<" + string.Join(", ", parameters.Select(parameter =>
        {
            var extends = parameter.ExtendsBound is { } bound && context.Types.GetByID(bound, out var extended) ? " extends " + Format(extended) : "";
            var bounds = parameter.ImplementsBounds.Select(id => context.Types.GetByID(id, out var type) ? Format(type) : null).OfType<string>().ToList();
            return parameter.Name + extends + (bounds.Count > 0 ? " implements " + string.Join(", ", bounds) : "");
        })) + ">";
    }

    private static IEnumerable<TypeParameterType> TypeParametersIn(Type type) => type switch
    {
        { ContainsTypeParameter: false } => [],
        TypeParameterType parameter => [parameter],
        FunctionType function => function.ParamTypes.Append(function.VarargType).Append(function.ReturnType).OfType<Type>().SelectMany(TypeParametersIn),
        TableArrayType array => TypeParametersIn(array.ElementType),
        TableMapType map => TypeParametersIn(map.KeyType).Concat(TypeParametersIn(map.ValueType)),
        UnionType union => union.Types.SelectMany(TypeParametersIn),
        TupleType tuple => tuple.Fields.SelectMany(field => TypeParametersIn(field.Type)),
        StructType { ElementType: null } table => table.Fields.SelectMany(field => TypeParametersIn(field.Type)),
        VariadicType variadic => TypeParametersIn(variadic.ElementType),
        SupertypeOf wildcard => TypeParametersIn(wildcard.Bound),
        KeyOfType keyOf => TypeParametersIn(keyOf.Target),
        IndexedAccessType indexed => TypeParametersIn(indexed.Target).Concat(TypeParametersIn(indexed.Index)),
        UtilityType utility => new[] { utility.Target, utility.Keys }.OfType<Type>().SelectMany(TypeParametersIn),
        ClassType { GenericDefinition: not null } declared => declared.ShownArguments.SelectMany(TypeParametersIn),
        InterfaceType { GenericDefinition: not null } declared => declared.ShownArguments.SelectMany(TypeParametersIn),
        _ => [],
    };

    #endregion

    #region Types

    private string Format(TypeRef written) => context.Types.GetByID(written.ResolvedType, out var type) ? Format(type) : "any";

    /// <summary>
    /// How many types a table type is written with at most. Larger ones only come from tables that hold others
    /// many times over, which would fill the file with the same fields again and again.
    /// </summary>
    private const int MaxWrittenParts = 20_000;

    /// <summary>A type as it is written in this block.</summary>
    private string Format(Type type)
    {
        return type switch
        {
            FunctionType { Overloads.Count: > 0 } => "function",
            FunctionType function => FormatFunction(function),
            TableArrayType array => Type.Grouped(array.ElementType, Format(array.ElementType)) + "[]",
            TableMapType { IsTable: true } or ClassTableType => "table",
            TableMapType map => $"{{ [{Format(map.KeyType)}]: {Format(map.ValueType)} }}",
            UnionType union => string.Join(" | ", union.Types.Select(member => Type.Grouped(member, Format(member))).Distinct()),
            StructType { ElementType: not null } or StructType { WrittenParts: > MaxWrittenParts } => "table",
            StructType { Fields.Count: 0 } => "{}",
            StructType table => $"{{ {string.Join(", ", table.Fields.Select(field => $"{(field.IsMeta ? "meta " : "")}{Type.FieldLabel(field.Name.Name)}: {Format(field.Type)}"))} }}",
            TupleType tuple => $"({string.Join(", ", tuple.Fields.Select(field => Format(field.Type)))})",
            VariadicType variadic => "..." + Type.Grouped(variadic.ElementType, Format(variadic.ElementType)),
            TypeParameterType parameter => parameter.Name,
            LiteralType or KeyOfType or IndexedAccessType or UtilityType => Type.FormatComputed(type, Format)!,
            ClassType declared => Type.WithTypeArguments(NameOf(declared, declared.Name), declared.ShownArguments, FormatArgument),
            InterfaceType declared => Type.WithTypeArguments(NameOf(declared, declared.Name), declared.ShownArguments, FormatArgument),
            EnumType declared => NameOf(declared, declared.Name),
            _ => type.Kind switch
            {
                TypeKind.PrimitiveNil => "nil",
                TypeKind.PrimitiveNumber => "number",
                TypeKind.PrimitiveBool => "boolean",
                TypeKind.PrimitiveString => "string",
                TypeKind.PrimitiveFunction => "function",
                TypeKind.PrimitiveThread => "thread",
                TypeKind.PrimitiveUserdata => "userdata",
                TypeKind.PrimitiveNever => "never",
                _ => "any",
            },
        };
    }

    /// <summary>A type argument, the only place <c>? super T</c> can be written in. A value read through it is <c>any</c> elsewhere.</summary>
    private string FormatArgument(Type argument) => argument is SupertypeOf ? Type.FormatComputed(argument, Format)! : Format(argument);

    /// <summary>
    /// A function type. It has no place for defaults, so a parameter with one becomes one that may
    /// be <c>nil</c>, which callers can leave out as well. It has none for <c>async</c> either: the
    /// type names the callback such a function takes in the generated code, which <c>await</c> passes.
    /// </summary>
    private string FormatFunction(FunctionType function)
    {
        var parameters = function.ParamTypes.Select((type, index) =>
        {
            var isOptional = function.DefaultParams.Contains(index) && !(type is UnionType union && union.Types.Any(member => member.Kind == TypeKind.PrimitiveNil));
            var text = isOptional ? $"{Type.Grouped(type, Format(type))} | nil" : Format(type);
            return function.ParamNames[index] is { Length: > 0 } written && written != "arg" + index ? $"{written}: {text}" : text;
        }).ToList();
        if (function.IsVararg) parameters.Add("..." + (function.VarargType != null ? Type.Grouped(function.VarargType, Format(function.VarargType)) : "any"));
        if (!function.IsAsync || function.IsVararg) return $"({string.Join(", ", parameters)}) -> {Format(function.ReturnType)}";

        parameters.Add($"done: (({string.Join(", ", ResultsOf(function).Select(Format))}) -> void) | nil");
        return $"({string.Join(", ", parameters)}) -> void";
    }

    private static IEnumerable<Type> ResultsOf(FunctionType function) => function.ReturnType switch
    {
        TupleType several => several.Fields.Select(field => field.Type),
        { Kind: TypeKind.PrimitiveNil } => [],
        var single => [single],
    };

    #endregion
}
