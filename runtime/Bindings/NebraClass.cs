using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using KeraLua;

namespace Nebra.Runtime.Bindings;

/// <summary>
/// Describes a class that should be visible from Lua. Owns a constructor (optional),
/// instance methods, static members, and an opaque metatable name. When pushed, the
/// class materialises as a Lua table whose <c>new</c> field constructs userdata
/// instances; the table is also callable (<c>MyClass(args)</c>) via a <c>__call</c>
/// metamethod. Instances are userdata with the class's metatable
/// providing method dispatch through <c>__index</c>.
/// </summary>
public class NebraClass : NebraValue
{
    /// <summary>Name under which this class appears in Lua tables / globals.</summary>
    public string Name { get; }

    /// <summary>Unique identifier of the instance metatable in Lua's registry.</summary>
    public string MetaName { get; }

    /// <summary>The CLR type backing this class, or null for purely Lua-side classes.</summary>
    public Type? ClrType { get; }

    private const DynamicallyAccessedMemberTypes ExportedMembers =
        DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicConstructors;

    private CtorEntry? _constructor;
    private bool _flushesOutput;
    private readonly Dictionary<string, MethodEntry> _instanceMembers = new();
    private readonly Dictionary<string, MethodEntry> _staticMembers = new();
    private readonly Dictionary<string, object?> _staticFields = new();

    private static int _autoMetaId;

    public NebraClass(string name, Type? clrType = null)
    {
        Name = name;
        ClrType = clrType;
        MetaName = clrType != null
            ? $"nebracls:{clrType.FullName}"
            : $"nebracls:{name}#{Interlocked.Increment(ref _autoMetaId)}";
    }

    /// <summary>Sets the constructor delegate. Its signature defines the Lua call shape.</summary>
    public NebraClass WithConstructor(Delegate ctor)
    {
        _constructor = CtorEntry.FromDelegate(ctor);
        return this;
    }

    /// <summary>
    /// Adds an instance method. The delegate's first parameter is the <c>self</c>
    /// instance and must be assignment-compatible with <see cref="ClrType"/>.
    /// </summary>
    public NebraClass WithMethod(string name, Delegate method)
    {
        _instanceMembers[name] = MethodEntry.FromInstanceDelegate(method);
        return this;
    }

    /// <summary>Adds a static (class-level) function callable as <c>MyClass.foo(...)</c>.</summary>
    public NebraClass WithStatic(string name, Delegate method)
    {
        _staticMembers[name] = MethodEntry.FromStandalone(method);
        return this;
    }

    /// <summary>Adds a static value (constant) accessible as <c>MyClass.field</c>.</summary>
    public NebraClass WithStaticField(string name, object? value)
    {
        _staticFields[name] = value;
        return this;
    }

    /// <summary>
    /// Builds a <see cref="NebraClass"/> by reflecting <typeparamref name="T"/>. If
    /// <typeparamref name="T"/> is annotated with <see cref="NebraExportAttribute"/>
    /// every public member is exposed; otherwise only those members carrying the
    /// attribute themselves are. The constructor is picked the same way (preferring
    /// an attributed ctor), and falls back to the parameterless ctor when present.
    /// </summary>
    public static NebraClass FromReflection<[DynamicallyAccessedMembers(ExportedMembers)] T>(string? name = null) where T : class
        => FromReflection(typeof(T), name);

    /// <summary>Non-generic variant of <see cref="FromReflection{T}"/>.</summary>
    public static NebraClass FromReflection([DynamicallyAccessedMembers(ExportedMembers)] Type type, string? name = null)
    {
        var classAttr = type.GetCustomAttribute<NebraExportAttribute>();
        var implicitMode = classAttr != null;
        var displayName = name ?? classAttr?.Name ?? type.Name;
        var cls = new NebraClass(displayName, type) { _flushesOutput = classAttr?.WritesOutput ?? false };

        var ctor = PickConstructor(type, implicitMode);
        if (ctor != null)
            cls._constructor = CtorEntry.FromConstructor(ctor);

        foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (m.DeclaringType == typeof(object)) continue;
            if (m.IsSpecialName) continue;
            var memberAttr = m.GetCustomAttribute<NebraExportAttribute>();
            if (!implicitMode && memberAttr == null) continue;
            var alias = memberAttr?.Name ?? m.Name;
            cls._instanceMembers[alias] = MethodEntry.FromMethodInfo(m);
        }

        foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (m.IsSpecialName) continue;
            var memberAttr = m.GetCustomAttribute<NebraExportAttribute>();
            if (!implicitMode && memberAttr == null) continue;
            var alias = memberAttr?.Name ?? m.Name;
            cls._staticMembers[alias] = MethodEntry.FromMethodInfo(m);
        }

        return cls;
    }

    internal override void Push(NebraRuntime rt, Lua state)
    {
        if (ClrType != null)
            rt.ClassRegistry[ClrType] = this;

        EnsureMetatable(rt, state);
        BuildClassTable(rt, state);
    }

    private void EnsureMetatable(NebraRuntime rt, Lua state)
    {
        if (state.NewMetaTable(MetaName))
        {
            state.NewTable();
            foreach (var (name, entry) in _instanceMembers)
            {
                LuaFunctionWrapper.Push(rt, state, entry.WrapInstance(rt, this, name), _flushesOutput);
                state.SetField(-2, name);
            }
            state.SetField(-2, "__index");

            var collect = NebraMarshal.CollectUserdata(rt);
            rt.PinnedDelegates.Add(collect);
            state.PushCFunction(collect);
            state.SetField(-2, "__gc");
        }
        state.Pop(1);
    }

    private void BuildClassTable(NebraRuntime rt, Lua state)
    {
        state.NewTable();

        foreach (var (name, entry) in _staticMembers)
        {
            LuaFunctionWrapper.Push(rt, state, entry.WrapStandalone(rt, name), _flushesOutput);
            state.SetField(-2, name);
        }

        foreach (var (name, value) in _staticFields)
        {
            NebraMarshal.PushField(rt, state, name, value);
        }

        if (_constructor != null)
        {
            LuaFunctionWrapper.Push(rt, state, LuaFunctionWrapper.WrapConstructor(rt, this, _constructor, 1), _flushesOutput);
            state.SetField(-2, "new");

            state.NewTable();
            LuaFunctionWrapper.Push(rt, state, LuaFunctionWrapper.WrapConstructor(rt, this, _constructor, 2), _flushesOutput);
            state.SetField(-2, "__call");
            state.SetMetaTable(-2);
        }
    }

    private static ConstructorInfo? PickConstructor([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type, bool implicitMode)
    {
        var ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        var attributed = ctors.FirstOrDefault(c => c.GetCustomAttribute<NebraExportAttribute>() != null);
        if (attributed != null) return attributed;
        if (!implicitMode) return null;
        return ctors
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault();
    }
}

/// <summary>
/// Storage for a constructor reachable either through reflection or as a
/// user-supplied delegate. Holds the parameter shape (used to read Lua args) and a
/// uniform invoker that returns the freshly-built CLR instance.
/// </summary>
internal sealed class CtorEntry
{
    public ParameterInfo[] Parameters { get; }
    public Func<object?[], object?> Invoker { get; }

    private CtorEntry(ParameterInfo[] pars, Func<object?[], object?> invoker)
    {
        Parameters = pars;
        Invoker = invoker;
    }

    public static CtorEntry FromConstructor(ConstructorInfo ci)
        => new(ci.GetParameters(), ci.Invoke);

    public static CtorEntry FromDelegate(Delegate del)
        => new(del.Method.GetParameters(), del.DynamicInvoke);
}

/// <summary>
/// Internal sum type that distinguishes the three ways a class member can be
/// supplied: a CLR <see cref="MethodInfo"/> (reflection path), a free-standing
/// delegate, or an instance-style delegate whose first parameter is <c>self</c>.
/// Each variant knows how to produce the corresponding Lua wrapper.
/// </summary>
internal sealed class MethodEntry
{
    private readonly MethodInfo? _method;
    private readonly Delegate? _delegate;
    private readonly Kind _kind;

    private enum Kind { MethodInfo, StandaloneDelegate, InstanceDelegate }

    private MethodEntry(Kind kind, MethodInfo? method, Delegate? del)
    {
        _kind = kind;
        _method = method;
        _delegate = del;
    }

    public static MethodEntry FromMethodInfo(MethodInfo m) => new(Kind.MethodInfo, m, null);
    public static MethodEntry FromStandalone(Delegate d) => new(Kind.StandaloneDelegate, null, d);
    public static MethodEntry FromInstanceDelegate(Delegate d) => new(Kind.InstanceDelegate, null, d);

    public LuaFunction WrapStandalone(NebraRuntime rt, string name)
    {
        return _kind switch
        {
            Kind.StandaloneDelegate => LuaFunctionWrapper.WrapStandalone(rt, name, _delegate!),
            Kind.MethodInfo when _method!.IsStatic =>
                LuaFunctionWrapper.WrapStaticMethod(rt, name, _method),
            _ => throw new InvalidOperationException("Cannot wrap an instance member as standalone."),
        };
    }

    public LuaFunction WrapInstance(NebraRuntime rt, NebraClass owner, string name)
    {
        return _kind switch
        {
            Kind.MethodInfo when !_method!.IsStatic =>
                LuaFunctionWrapper.WrapInstanceMethod(rt, owner, name, _method),
            Kind.InstanceDelegate => LuaFunctionWrapper.WrapInstanceDelegate(rt, owner, name, _delegate!),
            _ => throw new InvalidOperationException("Cannot wrap a static member as instance."),
        };
    }
}
