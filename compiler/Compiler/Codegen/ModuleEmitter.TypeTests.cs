using System.Text;
using Nebra.Compiler.Annotations;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Codegen;

internal sealed partial class ModuleEmitter
{
    private LuaCode LowerTypeCheck(TypeCheckExpr check) => TestType(check.TargetType, Lower(check.Inner));

    /// <summary>The test whether <paramref name="value"/> holds the type written as <paramref name="target"/>.</summary>
    private LuaCode TestType(TypeRef target, LuaCode value)
    {
        return pkg.Types.GetByID(target.ResolvedType, out var type) ? TestType(type, target, value) : new LuaCode("false", Precedence.Literal);
    }

    private LuaCode TestType(Type type, TypeRef? written, LuaCode value)
    {
        switch (type)
        {
            case UnionType union:
            {
                var tested = Repeatable(value);
                var members = union.Types.Select(member => TestType(member, WrittenMember(written, member), tested).AtLeast(Precedence.Or)).ToList();
                return LuaCode.Join(Precedence.Or, [.. members.SelectMany((member, index) => index == 0 ? new[] { member } : [" or ", member])]);
            }
            case LiteralType literal:
                return LuaCode.Join(Precedence.Comparison, value.AtLeast(Precedence.Comparison), " == ", literal.Value.Text);
            case KeyOfType:
                return TestLuaType(value, "string");
            case ClassType { NearestIsTemplate: { } template } templated:
                return ExpandIsTemplate(template, Repeatable(value), ClassReference(templated, written) ?? templated.Name);
            case ClassType classType:
                return TestClass(classType, ClassReference(classType, written), value);
            case InterfaceType { IsContract: true } contract:
                return Call(ContractValidator(contract), value);
            case InterfaceType { GenericDefinition: not null } instance when RuntimeArguments(instance.TypeArguments) is { } arguments:
                return Call(_gen.GetGenericInterfaceCheckHelper(), value, LuaString.Quote(instance.Name), arguments);
            case InterfaceType interfaceType:
                return Call(_gen.GetImplementsHelper(), value, LuaString.Quote(interfaceType.Name));
            case EnumType enumeration:
                return Call(_gen.GetEnumCheckHelper(), value, EnumTable(enumeration, written));
            case TypeParameterType { ExtendsBound: { } bound } when pkg.Types.GetByID(bound, out var boundType):
                return TestType(boundType, null, value);
        }

        return type.Kind switch
        {
            TypeKind.PrimitiveNil => LuaCode.Join(Precedence.Comparison, value.AtLeast(Precedence.Comparison), " == nil"),
            TypeKind.PrimitiveAny or TypeKind.TypeParameter => LuaCode.Join(Precedence.Comparison, value.AtLeast(Precedence.Comparison), " ~= nil"),
            _ when LuaTypeName(type) is { } name => TestLuaType(value, name),
            _ => new LuaCode("false", Precedence.Literal),
        };
    }

    private LuaCode TestLuaType(LuaCode value, string name) =>
        LuaCode.Join(Precedence.Comparison, Call(_gen.Global("type"), value), $" == \"{name}\"");

    /// <summary>What <c>type</c> returns for every value of <paramref name="type"/>, or <c>null</c> if that is not one answer.</summary>
    private static string? LuaTypeName(Type type) => type.Kind switch
    {
        TypeKind.PrimitiveNumber => "number",
        TypeKind.PrimitiveString => "string",
        TypeKind.PrimitiveBool => "boolean",
        TypeKind.PrimitiveThread => "thread",
        TypeKind.PrimitiveUserdata => "userdata",
        TypeKind.Function or TypeKind.PrimitiveFunction => "function",
        _ when IsTableValue(type) => "table",
        _ => null,
    };

    private static bool IsTableValue(Type type) => type.Kind is TypeKind.Class or TypeKind.Interface
        or TypeKind.TableArray or TypeKind.TableMap or TypeKind.Struct or TypeKind.Tuple;

    /// <summary>The part of a union written in the source that names <paramref name="member"/>.</summary>
    private static TypeRef? WrittenMember(TypeRef? written, Type member) => written switch
    {
        NullableTypeRef nullable => WrittenMember(nullable.InnerType, member),
        UnionTypeRef union => union.Types.Select(part => WrittenMember(part, member)).FirstOrDefault(part => part != null),
        { } single when single.ResolvedType == member.ID => single,
        _ => null,
    };

    private LuaCode TestClass(ClassType classType, string? reference, LuaCode value)
    {
        if (reference == null) return Call(_gen.GetClassCheckHelper(), value, LuaString.Quote(classType.Name));
        if (classType.GenericDefinition != null && RuntimeArguments(classType.TypeArguments) is { } arguments)
            return Call(_gen.GetGenericClassCheckHelper(), value, reference, LuaString.Quote(classType.Name), arguments);

        return Call(_gen.GetInstanceOfHelper(), value, reference);
    }

    /// <summary>
    /// The variable holding <paramref name="type"/> at runtime where the source names it, or
    /// <c>null</c> when it is named through an alias or a type import, which bind none.
    /// </summary>
    private string? ClassReference(Type type, TypeRef? written)
    {
        var name = written switch
        {
            NamedTypeRef named => named.Name,
            GenericTypeRef generic => generic.Name,
            _ => null,
        };
        if (name == null || !pkg.Syms.GetByID(name.Sym, out var symbol) || symbol.Flags.HasFlag(SymbolFlags.TypeImport)) return null;

        var kind = symbol.ImportedKind ?? symbol.Kind;
        return kind == (type is EnumType ? SymbolKind.Enum : SymbolKind.Class) ? ResolveName(name) : null;
    }

    /// <summary>The table of an enum's members, or one listing its values where the enum itself is not in scope.</summary>
    private LuaCode EnumTable(EnumType enumeration, TypeRef? written)
    {
        if (ClassReference(enumeration, written) is { } reference) return reference;
        if (enumeration.IsDeclared) return enumeration.Name;

        return $"{{ {string.Join(", ", enumeration.Members.Select(member => ConstantText(member.Value)))} }}";
    }

    /// <summary>Fills in the test a class declares with <c>@overrideIs</c>.</summary>
    private static LuaCode ExpandIsTemplate(string template, LuaCode value, string className) =>
        "(" + template.Replace("$value", value.ToString()).Replace("$class", className) + ")";

    private LuaCode LowerInstanceOf(InstanceOfExpr instanceOf)
    {
        var value = Lower(instanceOf.Inner);
        if (instanceOf.TargetType != null && ctx.Types.GetByID(instanceOf.TargetType.ResolvedType, out var target)
            && target is ClassType or InterfaceType)
            return TestType(target, instanceOf.TargetType, value);

        return Call(_gen.GetInstanceOfHelper(), value, ResolveName(instanceOf.ClassName));
    }

    /// <summary>
    /// The name of a value's type. It is known while compiling for a primitive, whose operand then
    /// only has to be evaluated if that does something, for an enum, whose values are plain numbers
    /// and strings at runtime, and for a class declared for code compiled elsewhere.
    /// </summary>
    private LuaCode LowerTypeOf(TypeOfExpr typeOf)
    {
        var name = TypeOf(typeOf.Inner) switch
        {
            EnumType enumeration => enumeration.Name,
            ClassType { IsCompiledFromSource: false } declared => declared.Name,
            { Kind: TypeKind.PrimitiveString } => "string",
            { Kind: TypeKind.PrimitiveNumber } => "number",
            { Kind: TypeKind.PrimitiveBool } => "boolean",
            { Kind: TypeKind.PrimitiveNil } => "nil",
            _ => null,
        };
        if (name == null) return Call(_gen.GetTypeOfHelper(), Lower(typeOf.Inner));

        if (EffectsOf([typeOf.Inner]).RunsCode || VariableUsage.OwnNodes(typeOf.Inner).Any(node => node is IncDecExpr))
            _gen.Prerequisite(() => _gen.Statement(() => Discard(typeOf.Inner)));
        return new LuaCode(LuaString.Quote(name), Precedence.Literal);
    }

    #region Contracts

    /// <summary>
    /// The Lua function testing a value against <paramref name="contract"/>. Each lives in one
    /// table of the chunk, so contracts may refer to each other in any order, themselves included.
    /// </summary>
    private string ContractValidator(InterfaceType contract)
    {
        var validators = _gen.RequireHelper("contracts", name => $"local {name} = {{}}");
        var validator = _gen.RequireHelper($"contract_{contract.ID.Value}", name => ContractValidatorBody(validators, name, contract));
        return $"{validators}.{validator}";
    }

    private string ContractValidatorBody(string validators, string name, InterfaceType contract)
    {
        var members = Type.BaseInterfacesOf(contract).Prepend(contract).ToList();
        var fields = members.SelectMany(member => member.Fields).GroupBy(field => field.Key).Select(group => group.First()).ToList();
        var methods = members.SelectMany(member => member.Methods.Keys).Distinct().ToList();
        var keys = fields.Select(field => field.Key).Concat(methods).Select(key => $"k ~= {LiteralValue.Of(key).Text}").ToList();

        var body = new StringBuilder();
        body.Append($"{validators}.{name} = function(v)\n");
        body.Append($"  if {_gen.Global("type")}(v) ~= \"table\" then return false end\n");
        body.Append(keys.Count > 0
            ? $"  for k in {_gen.Global("pairs")}(v) do if {string.Join(" and ", keys)} then return false end end\n"
            : "  if next(v) ~= nil then return false end\n");

        foreach (var field in fields) AppendContractField(body, field.Key, field.Value.Type, contract.RulesOf(field.Key));
        foreach (var method in methods)
            body.Append($"  if {_gen.Global("type")}(v[{LiteralValue.Of(method).Text}]) ~= \"function\" then return false end\n");

        body.Append("  return true\n");
        body.Append("end");
        return body.ToString();
    }

    private void AppendContractField(StringBuilder body, string name, Type type, IReadOnlyList<ContractRule> rules)
    {
        var typeCheck = RuntimeCheck(type, "f", precise: false, testsLiterals: true);
        if (typeCheck == null && rules.Count == 0) return;

        body.Append("  do\n");
        body.Append($"    local f = v[{LiteralValue.Of(name).Text}]\n");
        if (typeCheck != null) body.Append($"    if not ({typeCheck}) then return false end\n");
        if (rules.Count > 0)
        {
            var conditions = string.Join(" and ", rules.Select(rule => $"({rule.LuaCondition("f")})"));
            body.Append($"    if f ~= nil and not ({conditions}) then return false end\n");
        }
        body.Append("  end\n");
    }

    /// <summary>
    /// A Lua condition for code at the top of the chunk, testing that <paramref name="value"/>
    /// holds a <paramref name="type"/>, or <c>null</c> when nothing can be tested at runtime.
    /// Classes and interfaces are only told apart from other tables when
    /// <paramref name="precise"/>, and literal types from their base type when
    /// <paramref name="testsLiterals"/>.
    /// </summary>
    private string? RuntimeCheck(Type type, string value, bool precise, bool testsLiterals = false)
    {
        switch (type)
        {
            case UnionType union:
            {
                var checks = union.Types.Select(member => RuntimeCheck(member, value, precise, testsLiterals)).Distinct().ToList();
                if (checks.Any(check => check == null)) return null;
                return checks is [{ } only] ? only : "(" + string.Join(" or ", checks) + ")";
            }
            case LiteralType literal:
                return testsLiterals ? $"{value} == {literal.Value.Text}" : RuntimeCheck(literal.BaseType, value, precise);
            case KeyOfType:
                return $"{_gen.Global("type")}({value}) == \"string\"";
            case ClassType { NearestIsTemplate: not null }:
                return null;
            case ClassType classType when precise:
                return $"{_gen.GetClassCheckHelper()}({value}, {LuaString.Quote(classType.Name)})";
            case InterfaceType { IsContract: true } contract:
                return $"{ContractValidator(contract)}({value})";
            case InterfaceType interfaceType when precise:
                return $"{_gen.GetImplementsHelper()}({value}, {LuaString.Quote(interfaceType.Name)})";
            case EnumType enumeration:
                return RuntimeCheck(enumeration.BaseType, value, precise);
        }

        if (type.Kind == TypeKind.PrimitiveNil) return $"{value} == nil";
        return LuaTypeName(type) is { } name ? $"{_gen.Global("type")}({value}) == \"{name}\"" : null;
    }

    #endregion

    #region Type Arguments

    /// <summary>
    /// The type arguments a <c>new</c> records for the object it creates, as a Lua table from the
    /// name of each generic class and interface the object is an instance of to its arguments:
    /// <c>{ ["Box"] = { "number" } }</c> for a <c>Box&lt;number&gt;</c>. Arguments that are type
    /// parameters are not known at runtime and leave their entry out. <c>null</c> when there is
    /// nothing to record.
    /// </summary>
    private string? TypeArgumentRecord(TypID created)
    {
        if (!ctx.Types.GetByID(created, out var type) || type is not ClassType classType) return null;

        var classes = Type.ClassChainOf(classType)
            .Where(current => current.GenericDefinition != null)
            .Select(current => (current.Name, Arguments: RuntimeArguments(current.TypeArguments)));
        var interfaces = Type.ImplementedInterfaces(classType)
            .Where(current => current.GenericDefinition != null)
            .Select(current => (current.Name, Arguments: RuntimeArguments(current.TypeArguments)));
        var entries = classes.Concat(interfaces)
            .Where(entry => entry.Arguments != null)
            .Select(entry => $"[\"{entry.Name}\"] = {entry.Arguments}")
            .Distinct()
            .ToList();
        return entries.Count == 0 ? null : "{ " + string.Join(", ", entries) + " }";
    }

    /// <summary>
    /// <paramref name="arguments"/> as a Lua list of their runtime names, or <c>null</c> when one
    /// of them is a type parameter.
    /// </summary>
    private static string? RuntimeArguments(List<Type> arguments)
    {
        var names = arguments.Select(RuntimeTypeName).ToList();
        return names.Any(name => name == null) ? null : "{ " + string.Join(", ", names.Select(name => LuaString.Quote(name!))) + " }";
    }

    /// <summary>
    /// The name a type is recorded and checked under at runtime: the same for the same type, and
    /// <c>null</c> for one that contains a type parameter.
    /// </summary>
    private static string? RuntimeTypeName(Type type)
    {
        switch (type)
        {
            case TypeParameterType:
                return null;
            case ClassType { GenericDefinition: not null } instance:
                return RuntimeArgumentsText(instance.Name, instance.TypeArguments);
            case InterfaceType { GenericDefinition: not null } instance:
                return RuntimeArgumentsText(instance.Name, instance.TypeArguments);
            case ClassType classType:
                return classType.Name;
            case InterfaceType interfaceType:
                return interfaceType.Name;
            case EnumType enumType:
                return enumType.Name;
            case LiteralType literal:
                return literal.Value.Text;
            case TableArrayType array:
                return RuntimeTypeName(array.ElementType) is { } element ? element + "[]" : null;
            case TableMapType map:
                return RuntimeTypeName(map.KeyType) is { } key && RuntimeTypeName(map.ValueType) is { } value ? "{" + key + ":" + value + "}" : null;
            case UnionType union:
            {
                var members = union.Types.Select(RuntimeTypeName).ToList();
                return members.Any(member => member == null) ? null : string.Join("|", members.OrderBy(member => member, StringComparer.Ordinal));
            }
            case StructType or TupleType:
                return "table";
            default:
                return type.Kind == TypeKind.PrimitiveNil ? "nil" : LuaTypeName(type) ?? "any";
        }
    }

    private static string? RuntimeArgumentsText(string name, List<Type> arguments)
    {
        var names = arguments.Select(RuntimeTypeName).ToList();
        return names.Any(argument => argument == null) ? null : $"{name}<{string.Join(",", names)}>";
    }

    #endregion
}
