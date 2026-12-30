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
            case InterfaceType { IsTemplate: { } template } templated:
                return ExpandIsTemplate(template, Repeatable(value), templated.Name);
            case InterfaceType { GenericDefinition: not null } instance when TestedArguments(instance.TypeArguments) is { } arguments:
                return Call(_gen.GetGenericInterfaceCheckHelper(), value, InterfaceName(instance), LuaString.Quote(instance.Name), arguments);
            case InterfaceType interfaceType:
                return Call(_gen.GetImplementsHelper(), value, InterfaceName(interfaceType));
            case EnumType enumeration:
                return Call(_gen.GetEnumCheckHelper(), value, EnumTable(enumeration, written));
            case TypeParameterType { ExtendsBound: { } bound } when pkg.Types.GetByID(bound, out var boundType):
                return TestType(boundType, null, value);
        }

        return type.Kind switch
        {
            TypeKind.PrimitiveNil => LuaCode.Join(Precedence.Comparison, value.AtLeast(Precedence.Comparison), " == nil"),
            TypeKind.PrimitiveAny or TypeKind.TypeParameter => LuaCode.Join(Precedence.Comparison, value.AtLeast(Precedence.Comparison), " ~= nil"),
            _ when RuntimeValues.LuaTypeOf(type) is { } name => TestLuaType(value, name),
            _ => new LuaCode("false", Precedence.Literal),
        };
    }

    private LuaCode TestLuaType(LuaCode value, string name) =>
        LuaCode.Join(Precedence.Comparison, Call(_gen.Global("type"), value), $" == \"{name}\"");

    /// <summary>The part of a union written in the source that names <paramref name="member"/>.</summary>
    private static TypeRef? WrittenMember(TypeRef? written, Type member) => written switch
    {
        NullableTypeRef nullable => WrittenMember(nullable.InnerType, member),
        UnionTypeRef union => union.Types.Select(part => WrittenMember(part, member)).FirstOrDefault(part => part != null),
        { } single when single.ResolvedType == member.ID => single,
        _ => null,
    };

    private static string InterfaceName(InterfaceType type) => LuaString.Quote(type.RuntimeName ?? type.Name);

    /// <summary>
    /// What tells a class apart where the class itself is not in scope: its name, and its id when it
    /// is not the only one of that name. A package installed with its sources was compiled on its own,
    /// so whether its Lua has the id depends on classes this build may not know.
    /// </summary>
    private static string ClassNames(ClassType type)
    {
        var name = LuaString.Quote(type.Name);
        if (type.ReflectionId is not { } id) return name;
        if (type is { IsCompiledFromSource: true, DeclaredAt.Span.File: { } file } && SourcePaths.IsInstalled(file)) return $"{name}, {LuaString.Quote(id)}, true";

        return type.SharesName ? $"{name}, {LuaString.Quote(id)}" : name;
    }

    private LuaCode TestClass(ClassType classType, string? reference, LuaCode value)
    {
        if (reference == null) return Call(_gen.GetClassCheckHelper(), value, ClassNames(classType));
        if (classType.GenericDefinition != null && TestedArguments(classType.TypeArguments) is { } arguments)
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
        if (enumeration.IsDeclared) return HostEnumTable(enumeration);

        return $"{{ {string.Join(", ", enumeration.Members.Select(member => ConstantText(member.Value)))} }}";
    }

    /// <summary>Fills in the test a class or interface declares with <c>@overrideIs</c>.</summary>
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
    /// The name of a value's type. It is known while compiling for a primitive, for an enum, whose
    /// values are plain numbers and strings at runtime, and for a class declared for code compiled
    /// elsewhere. The operand then only has to be evaluated if that does something, or to tell
    /// <c>nil</c> where the value may be missing whatever its type says.
    /// </summary>
    private LuaCode LowerTypeOf(TypeOfExpr typeOf)
    {
        var type = TypeOf(typeOf.Inner) is LiteralType literal ? literal.BaseType : TypeOf(typeOf.Inner);
        var declaredName = type switch
        {
            EnumType enumeration => enumeration.Name,
            EnumTableType table => table.Enum.Name,
            ClassType { IsCompiledFromSource: false } declared => declared.Name,
            ClassTableType { Class: { IsCompiledFromSource: false } declared } => declared.Name,
            _ => null,
        };
        var name = declaredName ?? type?.Kind switch
        {
            TypeKind.PrimitiveNil => "nil",
            TypeKind.PrimitiveString or TypeKind.PrimitiveNumber or TypeKind.PrimitiveBool => RuntimeValues.LuaTypeOf(type),
            _ => null,
        };
        if (name == null) return Call(_gen.GetTypeOfHelper(), Lower(typeOf.Inner));

        if (type!.Kind != TypeKind.PrimitiveNil && !Presence.IsNeverNil(ctx.Types, typeOf.Inner, strictNil: false))
        {
            return declaredName == null
                ? Call(_gen.Global("type"), AsOneValue(typeOf.Inner, Lower(typeOf.Inner)))
                : LuaCode.Join(Precedence.Or, Lower(typeOf.Inner).AtLeast(Precedence.BitwiseOr), " == nil and \"nil\" or ", LuaString.Quote(name));
        }

        if (EffectsOf([typeOf.Inner]).RunsCode || VariableUsage.OwnNodes(typeOf.Inner).Any(node => node is IncDecExpr))
            _gen.Prerequisite(() => _gen.Statement(() => Discard(typeOf.Inner)));
        return new LuaCode(LuaString.Quote(name), Precedence.Literal);
    }

    /// <summary>
    /// A Lua condition for code at the top of the chunk, testing that <paramref name="value"/>
    /// holds a <paramref name="type"/>, or <c>null</c> when nothing can be tested at runtime.
    /// Classes and interfaces are only told apart from other tables when
    /// <paramref name="precise"/>, and literal types and enums from their base type when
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
            case KeyOfType keys when testsLiterals && RuntimeValues.NamesOf(keys) is { Count: > 0 } names:
                return "(" + string.Join(" or ", names.Select(name => $"{value} == {LuaString.Quote(name)}")) + ")";
            case KeyOfType:
                return $"{_gen.Global("type")}({value}) == \"string\"";
            case ClassType { NearestIsTemplate: not null }:
            case InterfaceType { IsTemplate: not null }:
                return null;
            case ClassType classType when precise:
                return $"{_gen.GetClassCheckHelper()}({value}, {ClassNames(classType)})";
            case InterfaceType { IsContract: true } contract:
                return $"{ContractValidator(contract)}({value})";
            case InterfaceType interfaceType when precise:
                return $"{_gen.GetImplementsHelper()}({value}, {InterfaceName(interfaceType)})";
            case EnumType { IsDeclared: false } enumeration when testsLiterals:
                return EnumCheck(enumeration, value);
            case EnumType enumeration:
                return RuntimeCheck(enumeration.BaseType, value, precise);
        }

        if (type.Kind == TypeKind.PrimitiveNil) return $"{value} == nil";
        return RuntimeValues.LuaTypeOf(type) is { } name ? $"{_gen.Global("type")}({value}) == \"{name}\"" : null;
    }

    #region Type Arguments

    /// <summary>
    /// The type arguments a <c>new</c> records for the object it creates, as a Lua table from the
    /// name of each generic class and interface the object is an instance of to its arguments:
    /// <c>{ ["Box"] = { "number" } }</c> for a <c>Box&lt;number&gt;</c>. Arguments that are type
    /// parameters are not known at runtime and leave their entry out. <c>null</c> when there is
    /// nothing to record.
    /// </summary>
    private string? TypeArgumentRecord(TypID created, IReadOnlyCollection<Type> tested)
    {
        if (!ctx.Types.GetByID(created, out var type) || type is not ClassType classType) return null;

        var classes = Type.ClassChainOf(classType)
            .Where(current => current.GenericDefinition != null)
            .Select(current => (current.Name, Arguments: RecordedArguments(current.TypeArguments, tested)));
        var interfaces = Type.ImplementedInterfaces(classType)
            .Where(current => current.GenericDefinition != null)
            .Select(current => (current.Name, Arguments: RecordedArguments(current.TypeArguments, tested)));
        var entries = classes.Concat(interfaces)
            .Where(entry => entry.Arguments != null)
            .Select(entry => $"[\"{entry.Name}\"] = {entry.Arguments}")
            .Distinct()
            .ToList();
        return entries.Count == 0 ? null : "{ " + string.Join(", ", entries) + " }";
    }

    /// <summary>
    /// <paramref name="arguments"/> as a Lua list. Each is the name of its type, or a list of the
    /// types it is a union of, where a type fitting others of <paramref name="tested"/> is
    /// a list of all these names: <c>{ { "Dog", "Animal" }, "nil" }</c> for a <c>Dog?</c>.
    /// <c>null</c> when one of them is a type parameter.
    /// </summary>
    private string? RecordedArguments(List<Type> arguments, IReadOnlyCollection<Type> tested)
    {
        var recorded = arguments.Select(argument => RecordedArgument(argument, tested)).ToList();
        return recorded.Any(argument => argument == null) ? null : LuaList(recorded!);
    }

    private string? RecordedArgument(Type argument, IReadOnlyCollection<Type> tested)
    {
        var members = argument is UnionType union ? union.Types : [argument];
        var recorded = members.Select(member =>
        {
            if (RuntimeTypeNames.Of(member) == null) return null;

            var names = RuntimeTypeNames.Fitting(member, tested, ctx.Types).Select(LuaString.Quote).ToList();
            return names is [var only] ? only : LuaList(names);
        }).ToList();
        if (recorded.Any(member => member == null)) return null;
        return recorded is [{ } single] && !single.StartsWith('{') ? single : LuaList(recorded!);
    }

    /// <summary>
    /// The arguments an object is checked for as a Lua list with the names of the types each of them
    /// takes, <c>{ { number = true } }</c>, or <c>true</c> where it takes any. <c>null</c> when none
    /// of them can be told apart at runtime.
    /// </summary>
    private static string? TestedArguments(List<Type> arguments)
    {
        if (!RuntimeTypeNames.AreKnown(arguments)) return null;

        var tested = arguments.Select(RuntimeTypeNames.Accepted)
            .Select(names => names.Contains("any") ? "true" : LuaList(names.Select(name => $"[{LuaString.Quote(name)}] = true")))
            .ToList();
        return tested.All(argument => argument == "true") ? null : LuaList(tested);
    }

    #endregion
}
