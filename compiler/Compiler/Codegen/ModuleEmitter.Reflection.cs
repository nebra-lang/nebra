using Nebra.Compiler.Annotations;
using Nebra.Configuration;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    private const string ReflectLibraryCode =
        """
        if not _G.reflect then
          local R = _G.__nebra_reflect or {}
          _G.__nebra_reflect = R
          local reflect = {}
          function reflect.get(id) return R[id] end
          function reflect.all() local t = {} for _, d in pairs(R) do t[#t + 1] = d end return t end
          local function byKind(k) local t = {} for _, d in pairs(R) do if d.kind == k then t[#t + 1] = d end end return t end
          function reflect.classes() return byKind("class") end
          function reflect.interfaces() return byKind("interface") end
          function reflect.enums() return byKind("enum") end
          function reflect.functions() return byKind("function") end
          function reflect.variables() return byKind("variable") end
          local function entryOf(class)
            local d = type(class) == "table" and R[rawget(class, "__nebra")]
            if not d or rawequal(d.ref, class) then return d end
            local own = {}
            for k, x in pairs(d) do own[k] = x end
            own.ref = class
            return own
          end
          function reflect.typeOf(v)
            local mt = getmetatable(v)
            local entry = entryOf(mt) or type(mt) == "table" and entryOf(rawget(mt, "__class")) or entryOf(v)
            if entry then return entry end
            if type(v) == "table" then
              for _, d in pairs(R) do if d.kind == "enum" and rawequal(d.ref, v) then return d end end
            end
            return { kind = "primitive", name = type(v) }
          end
          function reflect.dynamic(v) return reflect.typeOf(v) end
          function reflect.ref(id) local d = R[id] return d and d.ref end
          function reflect.create(info, ...) if info and info.ref then return info.ref.new(...) end return nil end
          function reflect.invoke(info, ...) if info and info.ref then return info.ref(...) end return nil end
          function reflect.implementorsOf(id)
            local t = {}
            for _, d in pairs(R) do
              if d.kind == "class" and d.interfaces then
                for _, i in ipairs(d.interfaces) do if i == id then t[#t + 1] = d break end end
              end
            end
            return t
          end
          function reflect.annotationsOf(d) return d and d.annotations or {} end
          function reflect.annotation(d, name)
            for _, a in ipairs(reflect.annotationsOf(d)) do if a.name == name then return a end end
            return nil
          end
          function reflect.hasAnnotation(d, name) return reflect.annotation(d, name) ~= nil end
          _G.reflect = reflect
        end
        """;

    private readonly string _reflectNamespace = ReflectionRegistry.Namespace(ctx, file.Filename, pkg.IsLibrary);

    private bool RecordsMetadata => ctx.Config.Reflection.Mode != ReflectionMode.None;

    /// <summary>
    /// Writes the <c>reflect</c> library into a file that uses it, also when reflection is off and
    /// its queries find nothing, and binds the registry in a file recording declarations. Both are
    /// shared by all modules of a Lua state.
    /// </summary>
    private void EmitReflectionPrelude()
    {
        var nodes = NodeTree.Index(file.Hir).Values;
        if (ReflectLibrary.IsUsedBy(nodes, pkg))
        {
            _gen.Write(ReflectLibraryCode);
            _gen.NewLine();
        }

        if (!RecordsMetadata || !file.Hir.Body.Any(IsRecorded) && !nodes.OfType<Stmt>().Any(IsRecordedInBlock)) return;

        _gen.WriteStatement($"local {Registry} = _G.__nebra_reflect or {{}}");
        _gen.WriteStatement($"_G.__nebra_reflect = {Registry}");
    }

    private string Registry => _gen.InternalName("__nebra");

    private static Decl? DeclarationOf(Stmt statement) => statement is ExportStmt export ? export.Declaration : statement as Decl;

    private bool IsRecorded(Stmt statement)
    {
        List<Annotation>? annotations = DeclarationOf(statement) switch
        {
            ClassDecl { IsDeclare: false } declaration => declaration.Annotations,
            InterfaceDecl { IsDeclare: false } declaration => declaration.Annotations,
            EnumDecl { IsDeclare: false } declaration => declaration.Annotations,
            FunctionDecl { NamePath.Count: 1, MethodName: null } declaration => declaration.Annotations,
            LocalFunctionDecl declaration => declaration.Annotations,
            LocalDecl declaration => declaration.Annotations,
            _ => null,
        };
        return annotations != null && !ShouldStrip(statement) && ReflectionRegistry.IsRecorded(ctx.Config, annotations);
    }

    /// <summary>Whether <paramref name="statement"/> declares a type in a block or function that is recorded each time the block runs.</summary>
    private bool IsRecordedInBlock(Stmt statement)
    {
        return RecordsMetadata && statement is ClassDecl or InterfaceDecl or EnumDecl && IsRecorded(statement)
            && (_reflection is { IsUsed: true } || ReflectionRegistry.IsMarked(((IAnnotated)statement).Annotations));
    }

    private readonly ReflectionRegistry? _reflection = ctx.Cache.GetValueOrDefault(ReflectionRegistry.CacheKey) as ReflectionRegistry;

    /// <summary>
    /// Writes the descriptor of a declaration right after it, so the code below finds it in the
    /// registry.
    /// </summary>
    private void EmitReflectionFor(Stmt statement)
    {
        if (!RecordsMetadata || !IsRecorded(statement)) return;

        switch (DeclarationOf(statement))
        {
            case ClassDecl declaration when TryResolveType<ClassType>(declaration.Name, out var type):
                Record(NamedId(type), ClassEntry(declaration, type));
                _gen.WriteStatement($"{ResolveName(declaration.Name)}.__nebra = {LuaString.Quote(NamedId(type))}");
                break;
            case InterfaceDecl declaration when TryResolveType<InterfaceType>(declaration.Name, out var type):
                Record(NamedId(type), InterfaceEntry(declaration, type));
                break;
            case EnumDecl declaration when TryResolveType<EnumType>(declaration.Name, out var type):
                Record(NamedId(type), EnumEntry(declaration, type));
                break;
            case FunctionDecl declaration:
                RecordFunction(declaration.NamePath[0], declaration);
                break;
            case LocalFunctionDecl declaration:
                RecordFunction(declaration.Name, declaration);
                break;
            case LocalDecl declaration:
                foreach (var variable in declaration.Variables) RecordVariable(variable.Name, declaration);
                break;
        }
    }

    private void Record(string id, List<string> entry) =>
        _gen.WriteStatement($"{Registry}[{LuaString.Quote(id)}] = {{ {string.Join(", ", entry)} }}");

    /// <summary>
    /// The Lua for <c>reflect.Of(x)</c>, which describes the static type of <c>x</c>: a class,
    /// interface or enum, or the name of one, is looked up by its id, any other type is described
    /// on the spot. The name of a class in a function stands for the one this run of it made. Only a value whose type is not known is looked at while running. Returns
    /// <c>null</c> when the call is no <c>reflect.Of</c>.
    /// </summary>
    private LuaCode? LowerReflectOf(FunctionCallExpr call)
    {
        if (call.Callee is not DotAccessExpr { Object: NameExpr { Name: { Name: "reflect" } library }, FieldName.Name: "Of" }) return null;
        if (call.Arguments is not [var argument] || (library.Sym != SymID.Invalid && !IsExternal(library))) return null;

        if (argument is NameExpr { Name: var name } && pkg.Syms.GetByID(name.Sym, out var symbol)
            && (symbol.ImportedKind ?? symbol.Kind) is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Enum
            && ctx.Types.GetByID(symbol.Type, out var named) && NamedTypeName(named) != null)
            return named is ClassType && _reflection?.FindInBlock(NamedId(named)) is { Recorded: true } ? Call("reflect.typeOf", Lower(argument)) : Call("reflect.get", LuaString.Quote(NamedId(named)));

        var described = TypeOf(argument);
        return (described is EnumTableType table ? table.Enum : Type.ClassOf(described) ?? described) switch
        {
            { } type when NamedTypeName(type) != null => Call("reflect.get", LuaString.Quote(NamedId(type))),
            { Kind: not TypeKind.PrimitiveAny } type => new LuaCode(TypeDescriptor(type), Precedence.Literal),
            _ => Call("reflect.dynamic", Lower(argument)),
        };
    }

    private static string? NamedTypeName(Type type) => type switch
    {
        ClassType classType => classType.Name,
        InterfaceType interfaceType => interfaceType.Name,
        EnumType enumeration => enumeration.Name,
        _ => null,
    };

    /// <summary>The id of a class, interface or enum, which names the module declaring it.</summary>
    private string NamedId(Type type) => type.ReflectionId ?? LocalId(NamedTypeName(type) ?? "?");

    private string LocalId(string name) => $"{_reflectNamespace}::{name}";

    #region Entries

    private List<string> ClassEntry(ClassDecl declaration, ClassType type)
    {
        var entry = new List<string> { $"name = {LuaString.Quote(type.Name)}", "kind = \"class\"" };
        if (type.IsAbstract) entry.Add("isAbstract = true");
        if (type.BaseClass != null) entry.Add($"base = {LuaString.Quote(NamedId(type.BaseClass))}");
        if (type.Interfaces.Count > 0) entry.Add("interfaces = " + LuaList(type.Interfaces.Select(implemented => LuaString.Quote(NamedId(implemented)))));
        entry.Add("fields = " + LuaList(FieldDescriptors(declaration.Fields, type)));
        entry.Add("methods = " + LuaList(MethodDescriptors(declaration.Methods, type)));
        AddAnnotations(entry, declaration);
        entry.Add($"ref = {ResolveName(declaration.Name)}");
        return entry;
    }

    private List<string> InterfaceEntry(InterfaceDecl declaration, InterfaceType type)
    {
        var entry = new List<string> { $"name = {LuaString.Quote(type.Name)}", "kind = \"interface\"" };
        if (type.BaseInterfaces.Count > 0) entry.Add("bases = " + LuaList(type.BaseInterfaces.Select(parent => LuaString.Quote(NamedId(parent)))));
        entry.Add("fields = " + LuaList(type.Fields.Select(field => InterfaceFieldDescriptor(field.Key, field.Value.Type, declaration))));
        entry.Add("methods = " + LuaList(type.Methods
            .Where(method => !method.Key.StartsWith("__", StringComparison.Ordinal))
            .Select(method => MethodDescriptor(method.Key, method.Value, hasSelf: false, [], declaration.Methods.FirstOrDefault(declared => declared.Name.Name == method.Key)))));
        AddAnnotations(entry, declaration);
        return entry;
    }

    private string InterfaceFieldDescriptor(string name, Type type, InterfaceDecl declaration)
    {
        var entry = new List<string> { $"name = {LuaString.Quote(name)}", $"type = {TypeDescriptor(type)}" };
        AddAnnotations(entry, declaration.Fields.FirstOrDefault(field => field.Name.Name == name));
        return $"{{ {string.Join(", ", entry)} }}";
    }

    private List<string> EnumEntry(EnumDecl declaration, EnumType type)
    {
        var entry = new List<string>
        {
            $"name = {LuaString.Quote(type.Name)}",
            "kind = \"enum\"",
            "members = " + LuaList(type.Members.Select(member => MemberDescriptor(member.Name, member.Value, declaration))),
        };
        AddAnnotations(entry, declaration);
        entry.Add($"ref = {ResolveName(declaration.Name)}");
        return entry;
    }

    private string MemberDescriptor(string name, object? value, EnumDecl declaration)
    {
        var entry = new List<string> { $"name = {LuaString.Quote(name)}", $"value = {ConstantText(value)}" };
        AddAnnotations(entry, declaration.Members.FirstOrDefault(member => member.Name.Name == name));
        return $"{{ {string.Join(", ", entry)} }}";
    }

    /// <summary>
    /// Records a function under its name. Overloads share one entry, which describes the first of
    /// them and refers to the function picking among all.
    /// </summary>
    private void RecordFunction(NameRef name, IAnnotated declaration)
    {
        if (FunctionTypeOf(name) is not { } type || !_recordedFunctions.Add(name.Name)) return;

        var entry = new List<string> { $"name = {LuaString.Quote(name.Name)}", "kind = \"function\"", Signature(type, hasSelf: false) };
        AddAnnotations(entry, declaration);
        entry.Add($"ref = {ResolveName(name)}");
        Record(LocalId(name.Name), entry);
    }

    private readonly HashSet<string> _recordedFunctions = new(StringComparer.Ordinal);

    private void RecordVariable(NameRef name, LocalDecl declaration)
    {
        if (!pkg.Syms.GetByID(name.Sym, out var symbol) || !ctx.Types.GetByID(symbol.Type, out var type)) return;

        var entry = new List<string> { $"name = {LuaString.Quote(name.Name)}", "kind = \"variable\"", $"type = {TypeDescriptor(type)}" };
        AddAnnotations(entry, declaration);
        entry.Add($"ref = function() return {ResolveName(name)} end");
        Record(LocalId(name.Name), entry);
    }

    private IEnumerable<string> FieldDescriptors(List<ClassFieldNode> fields, ClassType type)
    {
        foreach (var field in fields)
        {
            if (field.IsStatic || field.IsLocal || !type.InstanceFields.TryGetValue(field.Name.Name, out var declared)) continue;

            var entry = new List<string> { $"name = {LuaString.Quote(field.Name.Name)}", $"type = {TypeDescriptor(declared.Type)}" };
            if (field.DefaultValue != null) entry.Add("hasDefault = true");
            if (field.IsProtected) entry.Add("isProtected = true");
            AddAnnotations(entry, field);
            yield return $"{{ {string.Join(", ", entry)} }}";
        }
    }

    private IEnumerable<string> MethodDescriptors(List<ClassMethodNode> methods, ClassType type)
    {
        var seen = new Dictionary<(string, bool), int>();
        foreach (var method in methods)
        {
            var key = (method.Name.Name, method.IsStatic);
            var overload = seen.GetValueOrDefault(key);
            seen[key] = overload + 1;
            if (method.IsLocal) continue;

            var overloads = method.IsStatic ? type.StaticMethodOverloads : type.MethodOverloads;
            var function = overloads.TryGetValue(method.Name.Name, out var declared) && overload < declared.Count
                ? declared[overload]
                : (method.IsStatic ? type.StaticMethods : type.Methods).GetValueOrDefault(method.Name.Name);
            if (function == null) continue;

            var flags = new List<string>();
            if (method.IsStatic) flags.Add("isStatic = true");
            if (method.IsAbstract) flags.Add("isAbstract = true");
            if (method.IsOverride) flags.Add("isOverride = true");
            if (method.IsAsync) flags.Add("isAsync = true");
            yield return MethodDescriptor(method.Name.Name, function, hasSelf: !method.IsStatic, flags, method);
        }
    }

    private string MethodDescriptor(string name, FunctionType function, bool hasSelf, List<string> flags, IAnnotated? declaration)
    {
        var entry = new List<string> { $"name = {LuaString.Quote(name)}", Signature(function, hasSelf) };
        entry.AddRange(flags);
        AddAnnotations(entry, declaration);
        return $"{{ {string.Join(", ", entry)} }}";
    }

    private string Signature(FunctionType function, bool hasSelf)
    {
        var skipped = hasSelf && function.ParamNames is ["self", ..] ? 1 : 0;
        var parameters = function.ParamTypes.Skip(skipped)
            .Select((type, index) => $"{{ name = {LuaString.Quote(function.ParamNames[index + skipped])}, type = {TypeDescriptor(type)} }}")
            .ToList();
        if (function.IsVararg)
            parameters.Add($"{{ name = \"...\", type = {{ kind = \"variadic\", element = {TypeDescriptor(function.VarargType ?? ctx.Types.PrimAny)} }} }}");

        return $"params = {LuaList(parameters)}, returns = {TypeDescriptor(function.ReturnType)}";
    }

    /// <summary>
    /// How many types made of others one descriptor spells out. A type naming another one several
    /// times on every level doubles with each of them.
    /// </summary>
    private const int MaxDescribedTypes = 200;

    private int _describedTypes;

    /// <summary>
    /// A type as the table <c>TypeDesc</c> of the <c>reflect</c> library describes. What is left of
    /// a type too large to be spelled out is described by what <c>type</c> returns for it.
    /// </summary>
    private string TypeDescriptor(Type type)
    {
        _describedTypes = 0;
        return Describe(type);
    }

    private string Describe(Type type)
    {
        if (type is TableArrayType or TableMapType or UnionType or VariadicType or TupleType or FunctionType or StructType && ++_describedTypes > MaxDescribedTypes)
            return PrimitiveDescriptor(type);

        return type switch
        {
            TableArrayType array => $"{{ kind = \"array\", element = {Describe(array.ElementType)} }}",
            TableMapType map => $"{{ kind = \"map\", key = {Describe(map.KeyType)}, value = {Describe(map.ValueType)} }}",
            UnionType union => $"{{ kind = \"union\", types = {LuaList(union.Types.Select(Describe))} }}",
            VariadicType variadic => $"{{ kind = \"variadic\", element = {Describe(variadic.ElementType)} }}",
            TupleType tuple => $"{{ kind = \"tuple\", elements = {LuaList(tuple.Fields.Select(field => Describe(field.Type)))} }}",
            FunctionType function => $"{{ kind = \"function\", params = {LuaList(function.ParamTypes.Select(Describe))}, returns = {Describe(function.ReturnType)} }}",
            StructType shape => "{ kind = \"struct\", fields = " + LuaList(shape.Fields
                .Where(field => !field.IsMeta)
                .Select(field => $"{{ name = {LuaString.Quote(field.Name.Name)}, type = {Describe(field.Type)} }}")) + " }",
            LiteralType literal => $"{{ kind = \"literal\", literal = {literal.Value.Text} }}",
            _ when NamedTypeName(type) != null => $"{{ kind = \"named\", id = {LuaString.Quote(NamedId(type))} }}",
            _ => PrimitiveDescriptor(type),
        };
    }

    private static string PrimitiveDescriptor(Type type) => $"{{ kind = \"primitive\", name = \"{PrimitiveName(type)}\" }}";

    private static string PrimitiveName(Type type) => type.Kind switch
    {
        TypeKind.PrimitiveNil => "nil",
        TypeKind.PrimitiveNever => "never",
        _ => RuntimeValues.LuaTypeOf(type) ?? "any",
    };

    /// <summary>
    /// Adds the annotations of <paramref name="declaration"/> in the order they are written. One
    /// that left an annotation of its own name for reflection is only listed as that.
    /// </summary>
    private void AddAnnotations(List<string> entry, IAnnotated? declaration)
    {
        if (declaration == null) return;

        var remaining = declaration.Annotations;
        var annotations = AppliedAnnotations.In(ctx).On(declaration)
            .Where(applied => remaining.All(annotation => annotation.Name.Name != applied.Name))
            .Select(applied => (applied.Span, applied.Name, Arguments: AnnotationValue(applied.Arguments)))
            .Concat(remaining.Select(annotation => (annotation.Span, annotation.Name.Name, Arguments: LuaList(annotation.Args.Select(AnnotationArgument)))))
            .OrderBy(annotation => (annotation.Span.StartLn, annotation.Span.StartCol))
            .Select(annotation => $"{{ name = {LuaString.Quote(annotation.Name)}, args = {annotation.Arguments} }}")
            .ToList();
        if (annotations.Count > 0) entry.Add("annotations = " + LuaList(annotations));
    }

    private string AnnotationArgument(AnnotationArg argument) =>
        (argument.Name != null ? FieldKey(argument.Name) + " = " : "") + (AnnotationArguments.TryFold(argument.Value, out var value) ? AnnotationValue(value) : "nil");

    /// <summary>The Lua for an argument of an annotation as <see cref="AnnotationArguments.TryFold"/> reads it.</summary>
    private string AnnotationValue(object? value) => value switch
    {
        byte[] bytes => ConstantText(LuaString.FromLua(bytes)),
        List<object?> list => LuaList(list.Select(AnnotationValue)),
        IReadOnlyDictionary<string, object?> fields => LuaList(fields.Where(field => field.Value != null).Select(field => $"{FieldKey(field.Key)} = {AnnotationValue(field.Value)}")),
        _ => ConstantText(value),
    };

    private static string FieldKey(string name) => LuaCode.IsVariableName(name) && !LuaLimits.Keywords.Contains(name) ? name : $"[{LuaString.Quote(name)}]";

    private static string LuaList(IEnumerable<string> items)
    {
        var text = string.Join(", ", items);
        return text.Length == 0 ? "{}" : $"{{ {text} }}";
    }

    #endregion
}
