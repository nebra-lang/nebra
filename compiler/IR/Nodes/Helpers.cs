using Nebra.Configuration;
using Nebra.Diagnostics;

namespace Nebra.IR;

/// <summary>A declaration, a member of one or a parameter: what an annotation can be written on.</summary>
public interface IAnnotated
{
    List<Annotation> Annotations { get; set; }

    TextSpan Span { get; }
}

public sealed class Parameter(NodeID id, NameRef name, TypeRef? typeAnnotation, bool isVararg, Expr? defaultValue, TextSpan span) : Node(id, span), IAnnotated
{
    public NameRef Name { get; } = name;
    public TypeRef? TypeAnnotation { get; } = typeAnnotation;
    public bool IsVararg { get; } = isVararg;

    /// <summary>
    /// The default value, or <c>null</c> when the parameter is required. Settable because a class
    /// method adopts the default an implemented interface declares for the same position, so the
    /// promise the interface makes to callers also holds for the implementation.
    /// </summary>
    public Expr? DefaultValue { get; set; } = defaultValue;
    public List<Annotation> Annotations { get; set; } = [];
}

/// <summary>
/// A compile-time annotation attached to a declaration (e.g. <c>@Memoize(ttl = 60)</c>).
/// Executed by the <c>ApplyAnnotationsPass</c> which calls into a user-provided Nebra/Lua
/// script via the <c>NebraRuntime</c> to transform the target IR subtree.
/// </summary>
public sealed class Annotation(NodeID id, TextSpan span, NameRef name, List<AnnotationArg> args) : Node(id, span)
{
    public NameRef Name { get; } = name;
    public List<AnnotationArg> Args { get; } = args;
}

public sealed class AnnotationArg(string? name, Expr value, TextSpan span)
{
    /// <summary>The argument name for <c>k = v</c> form; <c>null</c> for positional.</summary>
    public string? Name { get; } = name;
    public Expr Value { get; } = value;
    public TextSpan Span { get; } = span;
}

public sealed class AttribVar(NameRef name, string? attribute, TypeRef? typeAnnotation, TextSpan span)
{
    public NameRef Name { get; } = name;
    public string? Attribute { get; } = attribute;

    /// <summary>Whether the variable is closed when its scope ends, as <c>&lt;close&gt;</c> asks for.</summary>
    public bool IsClosed => Attribute == "close";

    public TypeRef? TypeAnnotation { get; } = typeAnnotation;
    public TextSpan Span { get; } = span;
}

public sealed class ImportSpecifier(NodeID id, NameRef name, NameRef? alias, TextSpan span)
{
    public NameRef Name { get; } = name;
    public NameRef? Alias { get; } = alias;
    public TextSpan Span { get; } = span;
}

public sealed class ElseIfClause(Expr condition, List<Stmt> body, TextSpan span)
{
    public Expr Condition { get; } = condition;
    public List<Stmt> Body { get; } = body;
    public TextSpan Span { get; } = span;
}

public sealed class TableField(TableFieldKind kind, Expr? key, NameRef? name, Expr value, TextSpan span)
{
    public TableFieldKind Kind { get; } = kind;
    public Expr? Key { get; } = key;
    public NameRef? Name { get; } = name;
    public Expr Value { get; } = value;
    public TextSpan Span { get; } = span;
}

public sealed class StructTypeField(NameRef name, TypeRef type, bool isMeta, TextSpan span)
{
    public NameRef Name { get; } = name;
    public TypeRef Type { get; } = type;
    public bool IsMeta { get; } = isMeta;
    public TextSpan Span { get; } = span;
}

public enum MatchPatternKind { Value, TypeBinding, Wildcard }

public sealed class MatchPattern(MatchPatternKind kind, Expr? valueExpr, TypeRef? typeRef, NameRef? binding, TextSpan span)
{
    public MatchPatternKind Kind { get; } = kind;
    public Expr? ValueExpr { get; } = valueExpr;
    public TypeRef? TypeRef { get; } = typeRef;
    public NameRef? Binding { get; } = binding;
    public TextSpan Span { get; } = span;

    /// <summary>Set by type inference for a pattern that is a value: the comparison of what is matched with it.</summary>
    public BinaryExpr? Comparison { get; set; }
}

public sealed class MatchArm(MatchPattern pattern, Expr? guard, List<Stmt> body, TextSpan span)
{
    public MatchPattern Pattern { get; } = pattern;
    public Expr? Guard { get; } = guard;
    public List<Stmt> Body { get; } = body;
    public TextSpan Span { get; } = span;
}

public sealed class MatchExprArm(MatchPattern pattern, Expr? guard, Expr value, TextSpan span)
{
    public MatchPattern Pattern { get; } = pattern;
    public Expr? Guard { get; } = guard;
    public Expr Value { get; } = value;
    public TextSpan Span { get; } = span;
}

public sealed class ClassFieldNode(
    NameRef name, TypeRef? typeAnnotation, Expr? defaultValue,
    bool isLocal, bool isStatic, bool isProtected, TextSpan span) : IAnnotated
{
    public NameRef Name { get; } = name;
    public TypeRef? TypeAnnotation { get; } = typeAnnotation;
    public Expr? DefaultValue { get; } = defaultValue;
    public bool IsLocal { get; } = isLocal;
    public bool IsStatic { get; } = isStatic;
    public bool IsProtected { get; } = isProtected;
    public TextSpan Span { get; } = span;
    public List<Annotation> Annotations { get; set; } = [];
    public Nebra.Doc.DocComment? Doc { get; set; }
}

public sealed class ClassMethodNode(
    NameRef name, List<Parameter> parameters, TypeRef? returnType,
    List<Stmt> body, ReturnStmt? returnStmt,
    bool isLocal, bool isStatic, bool isAsync,
    bool isProtected, bool isOverride, bool isAbstract,
    TextSpan span, bool isOperator = false, string? operatorSymbol = null) : IAnnotated
{
    public NameRef Name { get; } = name;
    public List<Parameter> Parameters { get; } = parameters;
    public TypeRef? ReturnType { get; } = returnType;
    public List<Stmt> Body { get; } = body;
    public ReturnStmt? ReturnStmt { get; } = returnStmt;
    public bool IsLocal { get; } = isLocal;
    public bool IsStatic { get; } = isStatic;
    public bool IsAsync { get; } = isAsync;
    public bool IsProtected { get; } = isProtected;
    public bool IsOverride { get; } = isOverride;
    public bool IsAbstract { get; } = isAbstract;
    public TextSpan Span { get; } = span;
    public List<TypeParamDef> TypeParams { get; set; } = [];
    /// <summary>True when this method is an operator overload (e.g. <c>operator +</c>).</summary>
    public bool IsOperator { get; } = isOperator;
    /// <summary>The original operator symbol as written in source (e.g. <c>+</c>, <c>-</c>, <c>..</c>). Null for non-operators.</summary>
    public string? OperatorSymbol { get; } = operatorSymbol;
    public List<Annotation> Annotations { get; set; } = [];
    public Nebra.Doc.DocComment? Doc { get; set; }
}

public sealed class ClassConstructorNode(
    NameRef name, List<Parameter> parameters, List<Stmt> body, ReturnStmt? returnStmt, TextSpan span) : IAnnotated
{
    /// <summary>The word <c>constructor</c>, which tooling shows as the place of the constructor.</summary>
    public NameRef Name { get; } = name;
    public List<Parameter> Parameters { get; } = parameters;
    public List<Stmt> Body { get; } = body;
    public ReturnStmt? ReturnStmt { get; } = returnStmt;
    public TextSpan Span { get; } = span;
    public List<Annotation> Annotations { get; set; } = [];
    public Nebra.Doc.DocComment? Doc { get; set; }

    /// <summary>Type parameters the source declares although a constructor takes none, so that types naming them resolve.</summary>
    public List<TypeParamDef> TypeParams { get; init; } = [];

    /// <summary>Written <c>local constructor</c>: instances are created only inside the class itself.</summary>
    public bool IsLocal { get; init; }
}

public enum AccessorKind { Getter, Setter }

public sealed class ClassAccessorNode(
    AccessorKind kind, NameRef name,
    List<Parameter> parameters, TypeRef? returnType,
    List<Stmt> body, ReturnStmt? returnStmt,
    bool isOverride, TextSpan span) : IAnnotated
{
    /// <summary>Type parameters the source declares although an accessor takes none, so that types naming them resolve.</summary>
    public List<TypeParamDef> TypeParams { get; init; } = [];

    public AccessorKind Kind { get; } = kind;
    public NameRef Name { get; } = name;
    public List<Parameter> Parameters { get; } = parameters;
    public TypeRef? ReturnType { get; } = returnType;
    public List<Stmt> Body { get; } = body;
    public ReturnStmt? ReturnStmt { get; } = returnStmt;
    public bool IsOverride { get; } = isOverride;
    public TextSpan Span { get; } = span;
    public List<Annotation> Annotations { get; set; } = [];
    public Nebra.Doc.DocComment? Doc { get; set; }
}

/// <summary>A method declared inside an <c>extend Type</c> block. Its <c>self</c> is the extended type.</summary>
public sealed class ExtensionMethodNode(
    NameRef name, List<Parameter> parameters, TypeRef? returnType,
    List<Stmt> body, ReturnStmt? returnStmt, bool isAsync, TextSpan span) : IAnnotated
{
    public NameRef Name { get; } = name;
    public List<Parameter> Parameters { get; } = parameters;
    public TypeRef? ReturnType { get; } = returnType;
    public List<Stmt> Body { get; } = body;
    public ReturnStmt? ReturnStmt { get; } = returnStmt;
    public bool IsAsync { get; } = isAsync;
    public TextSpan Span { get; } = span;
    public List<TypeParamDef> TypeParams { get; set; } = [];
    public List<Annotation> Annotations { get; set; } = [];
    public Nebra.Doc.DocComment? Doc { get; set; }

    /// <summary>Whether this member is a method, a getter or an operator; an operator's name is its metamethod.</summary>
    public ExtensionMemberKind Kind { get; init; } = ExtensionMemberKind.Method;

    /// <summary>Whether a use of this member is one value, as with a getter and every operator but <c>()</c>.</summary>
    public bool GivesOneValue => Kind == ExtensionMemberKind.Getter || Kind == ExtensionMemberKind.Operator && Name.Name != "__op_call";

    /// <summary>Whether the end of the body can be reached without a <c>return</c>, set by type inference.</summary>
    public bool ReachesEnd { get; set; }

    /// <summary>
    /// The name of the Lua function holding this member, set by type inference once the extended
    /// type is known.
    /// </summary>
    public string LuaName { get; set; } = "";

    /// <summary>The member's signature with the receiver as its first parameter, set by type inference.</summary>
    public FunctionType? Signature { get; set; }

    /// <summary>The type the <c>extend</c> block names, set by type inference.</summary>
    public Type? Target { get; set; }

    /// <summary>The file declaring this member, set by type inference.</summary>
    public string? DeclaringFile { get; set; }

    /// <summary>
    /// The <c>declare module</c> holding this member when a declaration describes it, set by type
    /// inference; its importers may use it.
    /// </summary>
    public DeclareModuleDecl? DeclaringModule { get; set; }

    /// <summary>Whether modules importing the declaring one may use this member, set by type inference.</summary>
    public bool IsExported { get; set; }

    /// <summary>Where this member may be used from: its own <c>@side</c>, else that of the block around it. Set by type inference.</summary>
    public Side Side { get; set; } = Side.All;

    /// <summary>
    /// Whether this member is declared at the top level of a declaration file, so the runtime
    /// provides it as a global and every file may use it. Set by type inference.
    /// </summary>
    public bool IsGlobal { get; set; }
}

/// <summary>What an <c>extend</c> block adds to the type it extends.</summary>
public enum ExtensionMemberKind
{
    Method,
    Getter,
    Operator,
}

public sealed class InterfaceFieldNode(NameRef name, TypeRef typeAnnotation, TextSpan span) : IAnnotated
{
    public NameRef Name { get; } = name;
    public TypeRef TypeAnnotation { get; } = typeAnnotation;
    public TextSpan Span { get; } = span;
    public List<Annotation> Annotations { get; set; } = [];
    public Nebra.Doc.DocComment? Doc { get; set; }
}

public sealed class InterfaceMethodNode(
    NameRef name, List<Parameter> parameters, TypeRef? returnType,
    bool isAsync, TextSpan span,
    List<Stmt>? body = null, ReturnStmt? returnStmt = null) : IAnnotated
{
    public NameRef Name { get; } = name;
    public List<Parameter> Parameters { get; } = parameters;
    public TypeRef? ReturnType { get; } = returnType;
    public bool IsAsync { get; } = isAsync;
    public TextSpan Span { get; } = span;
    public List<TypeParamDef> TypeParams { get; set; } = [];
    public List<Annotation> Annotations { get; set; } = [];
    public Nebra.Doc.DocComment? Doc { get; set; }

    /// <summary>
    /// The default-implementation body, or <c>null</c> for a plain abstract signature.
    /// A method with a body is a <em>default</em>: implementing classes inherit it unless
    /// they override it, so it does not have to be implemented.
    /// </summary>
    public List<Stmt>? Body { get; } = body;
    public ReturnStmt? ReturnStmt { get; } = returnStmt;
    public bool IsDefault => Body != null;

    /// <summary>
    /// True for a member declared with <c>method</c>: an instance method that receives the value
    /// it is called on as <c>self</c>, so it must be called with <c>:</c>. A member declared with
    /// <c>function</c> is a plain function field and is called with <c>.</c>.
    /// </summary>
    public bool IsMethod { get; init; }
}
