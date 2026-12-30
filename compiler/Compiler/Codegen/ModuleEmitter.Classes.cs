using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    /// <summary>
    /// A class being written: its declaration, its type if the type checker saw the file, and the
    /// variables holding it and the class it extends.
    /// </summary>
    private sealed record EmittedClass(ClassDecl Declaration, ClassType? Type, string Name, string? BaseName)
    {
        /// <summary>Whether the host creates the class through <c>@overrideInherit</c> instead of Nebra laying it out.</summary>
        public bool IsCreatedByHost => BaseName != null && Type?.EffectiveInheritTemplate != null;

        /// <summary>Whether instances need a metatable of their own, since the class or one it extends has getters or setters.</summary>
        public bool HasAccessors => Declaration.Accessors.Count > 0
            || (Type?.BaseClass != null && IR.Type.ClassChainOf(Type.BaseClass).Any(parent => parent.Getters.Count > 0 || parent.Setters.Count > 0));

        /// <summary>What the instances of the class have as their metatable.</summary>
        public string Metatable => HasAccessors ? $"{Name}.{ProxyField}" : Name;

        /// <summary>Whether the class has an <see cref="Initializer"/> that classes extending it call.</summary>
        public bool HasInitializer => Type is { HasInitializer: true };

        public bool InheritsInitializer => BaseName != null && Type?.BaseClass?.Definition is { HasInitializer: true };

        public bool Declares(string metamethod) => Type != null && HasClassOperator(Type, metamethod);

        /// <summary>
        /// Whether a constructor the class does not declare has arguments to hand on to the base
        /// class: the nearest constructor up the chain takes any, or the chain reaches a class
        /// declared for code compiled elsewhere, whose constructor is unknown.
        /// </summary>
        public bool InheritsConstructorArguments
        {
            get
            {
                if (Type?.BaseClass == null) return BaseName != null;
                foreach (var parent in IR.Type.ClassChainOf(Type.BaseClass))
                {
                    if (!parent.IsCompiledFromSource) return true;
                    if (parent.ConstructorOverloads.Count > 0) return parent.ConstructorOverloads.Any(TakesArguments);
                    if (parent.ConstructorType != null) return TakesArguments(parent.ConstructorType);
                }

                return false;
            }
        }

        private static bool TakesArguments(FunctionType constructor) => constructor.ParamTypes.Count > 0 || constructor.IsVararg;
    }

    private const string ProxyField = "__nebra_proxy";
    private const string FieldSet = "__nebra_fields";

    /// <summary>
    /// The function of a class that constructs an instance it is given. See
    /// <see cref="ClassType.HasInitializer"/>.
    /// </summary>
    private const string Initializer = "__nebra_init";

    private EmittedClass? _class;
    private string? _superClassName;

    /// <summary>
    /// The variables the field defaults of a class read, by their emitted names, while its
    /// constructor is written. The defaults end up inside the constructor, where a parameter or
    /// local of the same name would hide them, so that one is renamed.
    /// </summary>
    private Dictionary<string, SymID>? _fieldDefaultNames;

    private void EmitClass(ClassDecl declaration)
    {
        var enclosing = (_class, _superClassName);
        var name = EmittedName(declaration.Name);
        var current = new EmittedClass(declaration, TryResolveType<ClassType>(declaration.Name, out var type) ? type : null, name,
            declaration.BaseClass != null ? ResolveName(declaration.BaseClass) : null);
        _class = current;
        _superClassName = current.BaseName;
        if (pkg.Scopes.EnclosingScope(declaration.ID, out var scope)) _staticMemberTables[scope] = name;
        RenameNamesHidingClass(current);

        _gen.WriteStatement($"{Binding(declaration.Name)} = {ClassTable(current)}");
        if (!current.IsCreatedByHost) EmitClassMetatable(current);
        EmitImplementedInterfaces(current);
        foreach (var accessor in declaration.Accessors)
        {
            _gen.MarkSourceLine(accessor.Span.StartLn);
            var prefix = accessor.Kind == AccessorKind.Getter ? "__get_" : "__set_";
            EmitFunction($"function {name}.{prefix}{accessor.Name.Name}", accessor.Parameters, accessor.Body, accessor.ReturnStmt, isAsync: false, hasSelf: true);
        }

        EmitConstructors(current);
        EmitMethods(current, isStatic: false);
        if (current.IsCreatedByHost) EmitHostOperatorHooks(current);
        EmitMethods(current, isStatic: true);
        if (!current.IsCreatedByHost) EmitInheritedOperators(current);
        if (current is { HasAccessors: true, IsCreatedByHost: false })
        {
            var internalNames = current.Declares("__op_index") ? ", " + _gen.GetInternalNamesHelper() : "";
            _gen.WriteStatement($"{name}.{ProxyField} = {_gen.GetClassProxyHelper()}({name}{internalNames})");
        }

        foreach (var field in declaration.Fields.Where(field => field is { IsStatic: true, DefaultValue: not null }))
        {
            _gen.MarkSourceLine(field.Span.StartLn);
            EmitFieldDefault($"{name}.{field.Name.Name}", field.DefaultValue!);
        }

        (_class, _superClassName) = enclosing;
    }

    private string ClassTable(EmittedClass current)
    {
        if (current.IsCreatedByHost)
        {
            return current.Type!.EffectiveInheritTemplate!
                .Replace("$base", current.BaseName)
                .Replace("$name", LuaString.Quote(current.Declaration.Name.Name));
        }

        return current.BaseName == null ? "{}" : $"{_gen.Global("setmetatable")}({{}}, {{ __index = {current.BaseName} }})";
    }

    /// <summary>
    /// Makes the table of a class the metatable of its instances and gives it its name. With index
    /// operators, the declared fields are recorded as well: those are never handed to the
    /// operator, so one that is not set yet still reads <c>nil</c>.
    /// </summary>
    private void EmitClassMetatable(EmittedClass current)
    {
        var name = current.Name;
        var (hasIndex, hasNewIndex) = (current.Declares("__op_index"), current.Declares("__op_newindex"));
        if (hasIndex || hasNewIndex)
        {
            var fields = IR.Type.ClassChainOf(current.Type!).SelectMany(parent => parent.InstanceFields.Keys)
                .Distinct().Order(StringComparer.Ordinal)
                .Select(field => $"[{LuaString.Quote(field)}] = true");
            _gen.WriteStatement($"{name}.{FieldSet} = {{ {string.Join(", ", fields)} }}");
        }

        var (table, key, value) = (NameBeside("t", name), NameBeside("k", name), NameBeside("v", name));
        if (hasIndex && !current.HasAccessors)
        {
            EmitHelperMethod($"{name}.__index = function", $"{table}, {key}",
                $"local {value} = {name}[{key}]",
                $"if {name}.{FieldSet}[{key}] or ({value} ~= nil and not {_gen.GetInternalNamesHelper()}[{key}]) then return {value} end",
                $"return {name}.__op_index({table}, {key})");
        }
        else
        {
            _gen.WriteStatement($"{name}.__index = {name}");
        }

        if (hasNewIndex && !current.HasAccessors)
        {
            var arguments = $"{table}, {key}, {value}";
            EmitHelperMethod($"{name}.__newindex = function", arguments,
                $"if {name}.{FieldSet}[{key}] then {_gen.Global("rawset")}({arguments}) else {name}.__op_newindex({arguments}) end");
        }

        if (current.Declares("__op_call")) _gen.WriteStatement($"{name}.__call = function(self, ...) return {name}.__op_call(self, ...) end");
        _gen.WriteStatement($"{name}.__name = {LuaString.Quote(current.Declaration.Name.Name)}");
        if (current.Type is { SharesName: true, ReflectionId: { } id }) _gen.WriteStatement($"{name}.__nebra_id = {LuaString.Quote(id)}");
    }

    /// <summary>The name of a parameter in a function that uses the variable <paramref name="other"/>.</summary>
    private static string NameBeside(string name, string other) => name == other ? name + "_" : name;

    private void EmitHelperMethod(string header, string parameters, params string[] lines)
    {
        _gen.Write(header);
        WriteFunction(parameters, () =>
        {
            foreach (var line in lines) _gen.WriteStatement(line);
        });
        _gen.EndStatement();
    }

    /// <summary>
    /// Records the interfaces a class implements on its table, so an <c>is</c> test against an
    /// interface has something to look up at runtime.
    /// </summary>
    private void EmitImplementedInterfaces(EmittedClass current)
    {
        if (current.Type == null) return;

        var names = IR.Type.ImplementedInterfaces(current.Type).Select(implemented => implemented.RuntimeName ?? implemented.Name)
            .Distinct().Order(StringComparer.Ordinal)
            .Select(name => $"[{LuaString.Quote(name)}] = true")
            .ToList();
        if (names.Count > 0) _gen.WriteStatement($"{current.Name}.__interfaces = {{ {string.Join(", ", names)} }}");
    }

    /// <summary>
    /// Writes the instance or static methods of a class: the ones it declares, then the defaults it
    /// takes over from its interfaces. Overloads of one name are written together.
    /// </summary>
    private void EmitMethods(EmittedClass current, bool isStatic)
    {
        var separator = isStatic ? "." : ":";
        var split = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in current.Declaration.Methods.Where(method => method.IsStatic == isStatic))
        {
            if (!EmitSplit(method.Name.Name)) EmitMethod($"function {current.Name}{separator}{method.Name.Name}", method);
        }

        foreach (var inherited in DefaultsOf(current, isStatic))
        {
            if (!EmitSplit(inherited.Name)) EmitDefaultMethod(current, inherited, inherited.Name);
        }

        if (current.Type == null) return;
        foreach (var (name, _) in MethodRoutes.RoutedIn(current.Type).Where(routed => routed.IsStatic == isStatic && !split.Contains(routed.Name)))
            EmitPickers(current, current.Type, name, isStatic);

        bool EmitSplit(string name)
        {
            if (current.Type == null || !OverloadNames.IsSplit(current.Type, name, isStatic)) return false;
            if (split.Add(name)) EmitSplitMethods(current, current.Type, name, isStatic);
            return true;
        }
    }

    private static List<InheritedDefault> DefaultsOf(EmittedClass current, bool isStatic)
    {
        return (current.Type?.InheritedDefaults ?? []).Where(inherited => inherited.IsStatic == isStatic)
            .OrderBy(inherited => inherited.Name, StringComparer.Ordinal).ToList();
    }

    private void EmitMethod(string header, ClassMethodNode method)
    {
        _gen.MarkSourceLine(method.Span.StartLn);
        if (!method.IsAbstract)
        {
            EmitFunction(header, method.Parameters, method.Body, method.ReturnStmt, method.IsAsync);
            return;
        }

        _gen.Write(header);
        WriteFunction(method.Parameters, method.IsAsync,
            () => _gen.WriteStatement($"{_gen.Global("error")}({LuaString.Quote($"Abstract method '{method.Name.Name}' must be implemented")}, 2)"));
        _gen.EndStatement();
    }

    /// <summary>
    /// Gives a class the operators it inherits, which Lua looks up on the metatable alone. When
    /// all classes it extends are compiled from source these are known, often none; one declared
    /// for code compiled elsewhere may carry any.
    /// </summary>
    private void EmitInheritedOperators(EmittedClass current)
    {
        if (current.BaseName == null) return;

        var parents = current.Type?.BaseClass != null ? IR.Type.ClassChainOf(current.Type.BaseClass).ToList() : [];
        if (parents.Count == 0 || parents.Any(parent => !parent.IsCompiledFromSource))
        {
            _gen.WriteStatement($"{_gen.GetInheritOperatorsHelper()}({current.Name}, {current.BaseName})");
            return;
        }

        var own = current.Declaration.Methods.Select(method => method.Name.Name).Where(name => !TakesOverPlainName(current.Type!, name)).ToHashSet(StringComparer.Ordinal);
        foreach (var metamethod in LuaGenerator.MetamethodNames.Where(name => !own.Contains(name) && parents.Any(parent => parent.Methods.ContainsKey(name))))
            _gen.WriteStatement($"{current.Name}.{metamethod} = {current.BaseName}.{metamethod}");
    }

    /// <summary>Whether the overloads a class adds to the operator <paramref name="name"/> leave the function it inherits under the plain name as it is.</summary>
    private bool TakesOverPlainName(ClassType classType, string name) => OverloadNames.IsSplit(classType, name, isStatic: false)
        && !MethodRoutes.IsNew(classType, name, isStatic: false, MethodRoutes.OfPlainName(classType, name, isStatic: false, ctx.Types), ctx.Types);

    #region Constructors

    /// <summary>
    /// Writes the constructors of a class: one <c>new</c>, or for overloaded constructors each one
    /// under its variant name, such as <c>new__string</c>, and a <c>new</c> that dispatches to the
    /// one whose parameters fit the arguments. The host calls those of a class it creates as
    /// methods named <c>Constructor</c> on the instance it spawned. With an initializer, that one
    /// takes the constructors, and each <c>new</c> calls it with a new instance.
    /// </summary>
    private void EmitConstructors(EmittedClass current)
    {
        var constructors = current.Declaration.Constructors;
        var (name, separator) = current.IsCreatedByHost ? ("Constructor", ":") : current.HasInitializer ? (Initializer, ":") : ("new", ".");
        var variants = new List<string>();
        _fieldDefaultNames = NamesReadByFieldDefaults(current.Declaration);

        if (constructors.Count < 2 || current.Type?.ConstructorNames.Count != constructors.Count)
        {
            EmitConstructor(current, current.Declaration.Constructor, name);
        }
        else
        {
            var branches = new List<OverloadBranch>();
            for (var i = 0; i < constructors.Count; i++)
            {
                var variant = name + current.Type.ConstructorNames[i][OverloadNames.Constructor.Length..];
                variants.Add(variant);
                EmitConstructor(current, constructors[i], variant);
                branches.Add(new OverloadBranch(current.Type.ConstructorOverloads[i], false, $"{current.Name}.{variant}", separator == ":" ? "self, " : ""));
            }

            EmitOverloadDispatcher($"function {current.Name}{separator}{name}", current.HasInitializer ? "new" : name, branches);
        }

        if (current.HasInitializer) foreach (var variant in variants.Append(name)) EmitCreation(current, variant);
        _fieldDefaultNames = null;
    }

    /// <summary>Writes the <c>new</c> that belongs to <paramref name="initializer"/>.</summary>
    private void EmitCreation(EmittedClass current, string initializer)
    {
        EmitHelperMethod($"function {current.Name}.{CreatorOf(initializer)}", "...",
            $"local self = {_gen.Global("setmetatable")}({{}}, {current.Metatable})",
            $"{current.Name}.{initializer}(self, ...)",
            "return self");
    }

    private static string CreatorOf(string initializer) => "new" + initializer[Initializer.Length..];

    private static string InitializerOf(string creator) => Initializer + creator["new".Length..];

    private Dictionary<string, SymID>? NamesReadByFieldDefaults(ClassDecl declaration)
    {
        var defaults = declaration.Fields.Where(field => field is { IsStatic: false, DefaultValue: not null }).Select(field => field.DefaultValue!).ToList();
        if (defaults.Count == 0 || declaration.Constructors.Count == 0) return null;

        var nodes = defaults.SelectMany(value => NodeTree.Index(value).Values).ToList();
        var own = nodes.SelectMany(VariableUsage.NamesBoundBy).Select(name => name.Sym).ToHashSet();
        var names = new Dictionary<string, SymID>(StringComparer.Ordinal);
        foreach (var name in nodes.OfType<NameExpr>().Select(expression => expression.Name))
        {
            if (name.Sym != SymID.Invalid && name.Name != "self" && !own.Contains(name.Sym)) names.TryAdd(EmittedName(name), name.Sym);
        }

        return names;
    }

    /// <summary>Writes one constructor, or the one of a class declaring none.</summary>
    private void EmitConstructor(EmittedClass current, ClassConstructorNode? constructor, string name)
    {
        _gen.MarkSourceLine((constructor?.Span ?? current.Declaration.Span).StartLn);
        _gen.Write($"function {current.Name}{(current.IsCreatedByHost || current.HasInitializer ? ":" : ".")}{name}");
        if (constructor == null)
        {
            var forwards = current.IsCreatedByHost || (current.BaseName != null && current.InheritsConstructorArguments);
            WriteFunction(forwards ? "..." : "", () => EmitConstructorBody(current, null, forwards));
        }
        else
        {
            WriteFunction(constructor.Parameters, isAsync: false, () =>
            {
                EmitParameterPreamble(constructor.Parameters);
                EmitConstructorBody(current, constructor, false);
            });
        }

        _gen.EndStatement();
    }

    private void EmitConstructorBody(EmittedClass current, ClassConstructorNode? constructor, bool forwards)
    {
        var body = constructor?.Body ?? [];
        var callsSuper = current.BaseName != null && body.Any(IsSuperCall);
        if (current.IsCreatedByHost)
        {
            _function = new FunctionContext();
            if (!callsSuper) EmitHostSuperCall(current, [], forwards);
            EmitStatements(body, constructor?.ReturnStmt);
            return;
        }

        if (current.HasInitializer || current.InheritsInitializer)
        {
            _function = new FunctionContext { ReturnsSelf = !current.HasInitializer };
            if (!current.HasInitializer) _gen.WriteStatement($"local self = {_gen.Global("setmetatable")}({{}}, {current.Metatable})");
            if (!callsSuper) EmitBaseInitializer(current, "new", [], forwards);
            EmitStatements(body, constructor?.ReturnStmt, isFollowed: !current.HasInitializer && constructor?.ReturnStmt == null);
            if (!current.HasInitializer && constructor?.ReturnStmt == null) _gen.WriteStatement("return self");
            return;
        }

        _function = new FunctionContext { ReturnsSelf = true };
        if (TryCollectFields(current, constructor, out var fields))
        {
            EmitInstance("return ", current, fields);
            return;
        }

        if (!callsSuper)
        {
            if (current.BaseName == null)
            {
                var initial = InitialFields(current);
                EmitInstance("local self = ", current, initial);
                EmitFieldDefaults(current.Declaration, skip: initial.Count);
            }
            else
            {
                var instance = $"{_gen.Global("setmetatable")}({current.BaseName}.new({(forwards ? "..." : "")}), {current.Metatable})";
                var hasNothingToAdd = body.Count == 0 && constructor?.ReturnStmt == null && InstanceDefaults(current.Declaration).Count == 0;
                _gen.WriteStatement((hasNothingToAdd ? "return " : "local self = ") + instance);
                if (hasNothingToAdd) return;
                EmitFieldDefaults(current.Declaration);
            }
        }

        var returns = constructor?.ReturnStmt != null;
        EmitStatements(body, constructor?.ReturnStmt, isFollowed: !returns);
        if (!returns) _gen.WriteStatement("return self");
    }

    private static bool IsSuperCall(Stmt statement) => statement is ExprStmt { Expression: SuperCallExpr };

    /// <summary>
    /// Writes a <c>super(...)</c> statement. It creates the instance through the base class, which
    /// is why nothing may use <c>self</c> before it, and sets the defaults of the class's own fields.
    /// </summary>
    private void EmitSuperCall(SuperCallExpr call)
    {
        if (_class is not { BaseName: not null } current) return;
        if (current.IsCreatedByHost)
        {
            EmitHostSuperCall(current, call.Arguments, false);
            return;
        }

        if (current.HasInitializer || current.InheritsInitializer)
        {
            EmitBaseInitializer(current, call.OverloadName ?? "new", call.Arguments, false);
            return;
        }

        _gen.Statement(() =>
        {
            var arguments = LowerInOrder(OpenList(call.Arguments));
            var instance = Call($"{current.BaseName}.{call.OverloadName ?? "new"}", arguments);
            _gen.Write(LuaCode.Join(Precedence.Or, "local self = ", Call(_gen.Global("setmetatable"), instance, current.Metatable)));
        }, keepsScope: true);
        EmitFieldDefaults(current.Declaration);
    }

    /// <summary>
    /// Lets the base class construct <c>self</c>, then sets the defaults of the class's own fields. A
    /// base class of a library without an initializer never shows its instance to other code, so
    /// the fields of one it creates are taken over.
    /// </summary>
    private void EmitBaseInitializer(EmittedClass current, string creator, List<Expr> arguments, bool forwards)
    {
        if (current.BaseName != null)
        {
            _gen.Statement(() =>
            {
                LuaCode[] codes = forwards ? ["..."] : LowerInOrder(OpenList(arguments));
                _gen.Write(current.InheritsInitializer
                    ? Call($"{current.BaseName}.{InitializerOf(creator)}", ["self", .. codes])
                    : Call(_gen.GetAdoptFieldsHelper(), "self", Call($"{current.BaseName}.{creator}", codes)));
            }, keepsScope: true);
        }

        EmitFieldDefaults(current.Declaration);
    }

    /// <summary>
    /// Writes the call finishing the instance of a class created by its host: the constructor of a
    /// base class compiled from source, or the one of the host through <c>self.Super</c>.
    /// </summary>
    private void EmitHostSuperCall(EmittedClass current, List<Expr> arguments, bool forwards)
    {
        _gen.Statement(() =>
        {
            LuaCode[] codes = forwards ? ["..."] : LowerInOrder(OpenList(arguments));
            _gen.Write(current.Type!.BaseClass is { IsCompiledFromSource: true }
                ? Call(current.BaseName + ".Constructor", ["self", .. codes])
                : Call("self.Super:Constructor", codes));
        }, keepsScope: true);
        EmitFieldDefaults(current.Declaration);
    }

    private static List<ClassFieldNode> InstanceDefaults(ClassDecl declaration) =>
        declaration.Fields.Where(field => field is { IsStatic: false, DefaultValue: not null }).ToList();

    private void EmitFieldDefaults(ClassDecl declaration, int skip = 0)
    {
        foreach (var field in InstanceDefaults(declaration).Skip(skip))
        {
            _gen.MarkSourceLine(field.Span.StartLn);
            EmitFieldDefault("self." + field.Name.Name, field.DefaultValue!);
        }
    }

    private void EmitFieldDefault(string field, Expr value)
    {
        _gen.Statement(() =>
        {
            var destination = Destination.Variable(field, isVisible: true);
            var code = Lower(value, destination);
            if (!destination.IsUsed) _gen.Write(destination.Store(code));
        });
    }

    /// <summary>Writes the creation of an instance that starts with <paramref name="fields"/>.</summary>
    private void EmitInstance(string start, EmittedClass current, List<(string Name, Expr Value)> fields)
    {
        var values = fields.Select(field => field.Value).ToList();
        if ((values.Find(value => EffectsOf([value]).RunsCode) ?? values.FirstOrDefault()) is { } first) _gen.MarkSourceLine(first.Span.StartLn);

        _gen.Statement(() =>
        {
            var entries = fields
                .Where(field => Unwrap(field.Value) is not NilLiteralExpr)
                .Select(field => new TableField(TableFieldKind.Named, null, new NameRef(field.Name, field.Value.Span), field.Value, field.Value.Span))
                .ToList();
            var table = LowerTable(new TableConstructorExpr(NodeID.Invalid, current.Declaration.Span, entries));
            _gen.Write(LuaCode.Join(Precedence.Or, start, Call(_gen.Global("setmetatable"), table, current.Metatable)));
        }, keepsScope: true);
    }

    /// <summary>The field defaults that can be written into the table of a new instance: all up to the first one using <c>self</c>.</summary>
    private static List<(string Name, Expr Value)> InitialFields(EmittedClass current)
    {
        return InstanceDefaults(current.Declaration)
            .TakeWhile(field => !UsesSelf(field.DefaultValue!))
            .Select(field => (field.Name.Name, field.DefaultValue!))
            .ToList();
    }

    /// <summary>
    /// Whether a constructor does nothing but set fields, each once and without using the instance
    /// for their values, so that the instance can be created with all of them and returned at once.
    /// </summary>
    private static bool TryCollectFields(EmittedClass current, ClassConstructorNode? constructor, out List<(string Name, Expr Value)> fields)
    {
        fields = InitialFields(current);
        if (current.BaseName != null || current.HasAccessors || current.Declares("__op_newindex") || constructor?.ReturnStmt != null) return false;
        if (fields.Count != InstanceDefaults(current.Declaration).Count) return false;

        foreach (var statement in constructor?.Body ?? [])
        {
            if (statement is not AssignStmt { Targets: [DotAccessExpr { IsOptional: false, Object: NameExpr { Name.Name: "self" } } target], Values: [var value] }) return false;
            if (UsesSelf(value)) return false;
            fields.Add((target.FieldName.Name, value));
        }

        return fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() == fields.Count;
    }

    private static bool UsesSelf(Expr expression) =>
        NodeTree.Index(expression).Values.Any(node => node is NameExpr { Name.Name: "self" } or MethodCallExpr { IsSuper: true });

    #endregion

    #region Creation

    private LuaCode LowerNew(NewExpr creation)
    {
        var instance = LowerCreation(creation);
        var record = ctx.Cache.GetValueOrDefault(Passes.InferTypesPass.GenericTypeChecksKey) is Dictionary<TypID, Nebra.IR.Type> tested ? TypeArgumentRecord(creation.Type, tested.Values) : null;
        return record == null ? instance : Call(_gen.GetGenericRecordHelper(), instance, record);
    }

    private LuaCode LowerCreation(NewExpr creation)
    {
        var className = ResolveName(creation.ClassName);
        var arguments = LowerInOrder(OpenList(creation.Arguments));
        if (CreationTemplate(creation.ClassName) is not { } template)
            return Call($"{className}.{creation.OverloadName ?? "new"}", arguments);

        template = template.Replace("$class", className);
        var position = template.IndexOf("$args", StringComparison.Ordinal);
        if (position < 0) return Call(template, arguments);

        var call = Call("", arguments).ToString();
        var text = template[..position] + call[1..^1] + template[(position + "$args".Length)..];
        return new LuaCode(text, IsCall(text) ? Precedence.Prefix : Precedence.Or);
    }

    /// <summary>The Lua a class declares with <c>@overrideNew</c> for creating its instances, if any.</summary>
    private string? CreationTemplate(NameRef className)
    {
        if (!TryResolveType<IR.Type>(className, out var named) || IR.Type.ClassOf(named) is not { } type) return null;
        return type.EffectiveInheritTemplate != null ? type.NearestCtorTemplate : type.CtorTemplate;
    }

    #endregion

    #region Hosts

    /// <summary>Names the index operators a class declares after the methods its host calls for them.</summary>
    private void EmitHostOperatorHooks(EmittedClass current)
    {
        EmitHook("__op_index", current.Type!.NearestIndexHook);
        EmitHook("__op_newindex", current.Type!.NearestNewIndexHook);

        void EmitHook(string operatorName, string? hook)
        {
            if (hook != null && current.Declaration.Methods.Any(method => method.Name.Name == operatorName))
                _gen.WriteStatement($"{current.Name}.{hook} = {current.Name}.{operatorName}");
        }
    }

    /// <summary>
    /// Whether a <c>super:method()</c> call of a class created by its host reaches a method of
    /// the host rather than one of a base class compiled from source.
    /// </summary>
    private bool CallsHostMethod(MethodCallExpr call)
    {
        if (_class is not { IsCreatedByHost: true, Type.BaseClass: { } parent }) return false;

        foreach (var current in IR.Type.ClassChainOf(parent))
        {
            if (!current.IsCompiledFromSource) return true;
            if (current.Methods.ContainsKey(call.MethodName.Name)) return false;
        }

        return true;
    }

    #endregion

    #region Extensions

    /// <summary>
    /// Writes the members of an <c>extend</c> block as functions under their generated names. An
    /// exported block also hands them to its importers through the module's export table.
    /// </summary>
    private void EmitExtend(ExtendDecl extend)
    {
        foreach (var member in extend.Methods.Where(member => member.LuaName.Length > 0))
        {
            _gen.MarkSourceLine(member.Span.StartLn);
            _gen.Write(Binding(member, "function "));
            WriteFunction(member.Parameters, member.IsAsync, () => EmitFunctionBody(member.Parameters, member.Body, member.ReturnStmt, member.IsAsync, member), hasSelf: true);
            _gen.EndStatement();
        }
    }

    /// <summary>
    /// The extensions this file uses that <paramref name="import"/> brings in, which the import binds
    /// to locals of the same name. One inside of a block brings in those used there that no import
    /// at the top level does.
    /// </summary>
    private List<ExtensionMethodNode> ImportedExtensions(ImportStmt import)
    {
        if (file.Filename == null) return [];
        if (!ctx.Cache.TryGetValue(Passes.InferTypesPass.UsedExtensionsKey(file.Filename), out var cached) || cached is not Dictionary<ExtensionMethodNode, List<TextSpan>> used) return [];

        var resolved = ResolvedImport(import);
        var nested = file.Hir.NestedImports.Find(nested => nested.Import == import);
        return used.Where(use => nested == null || use.Value.Any(nested.Reaches)).Select(use => use.Key)
            .Where(member => !member.IsGlobal && member.DeclaringFile != null
                && (member.DeclaringModule != null || !string.Equals(Path.GetFullPath(member.DeclaringFile), Path.GetFullPath(file.Filename), StringComparison.Ordinal))
                && Passes.InferTypesPass.ExtensionComesFrom(member, import, resolved)
                && (nested == null || !file.Hir.Body.OfType<ImportStmt>().Any(other => Passes.InferTypesPass.ExtensionComesFrom(member, other, ResolvedImport(other))))
                && _boundExtensions.Add((member, nested?.Block)))
            .OrderBy(member => member.LuaName, StringComparer.Ordinal)
            .ToList();
    }

    #endregion
}
