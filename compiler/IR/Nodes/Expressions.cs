using Nebra.Diagnostics;

namespace Nebra.IR;

/// <summary>
/// Stands where a syntax error left out an expression, such as the right side of an unfinished
/// <c>x = 1 +</c>. Its type is <c>any</c>, so it causes no errors besides the one already reported.
/// </summary>
public sealed class MissingExpr(NodeID id, TextSpan span) : Expr(id, span);

public sealed class NilLiteralExpr(NodeID id, TextSpan span) : Expr(id, span);

public sealed class BoolLiteralExpr(NodeID id, TextSpan span, bool value) : Expr(id, span)
{
    public bool Value { get; } = value;
}

public sealed class NumberLiteralExpr(NodeID id, TextSpan span, string raw, NumberKind kind) : Expr(id, span)
{
    public string Raw { get; } = raw;
    public NumberKind Kind { get; } = kind;
}

public sealed class StringLiteralExpr(NodeID id, TextSpan span, string value) : Expr(id, span)
{
    public string Value { get; } = value;
}

public sealed class InterpolatedStringExpr(NodeID id, TextSpan span, List<InterpStringPart> parts) : Expr(id, span)
{
    public List<InterpStringPart> Parts { get; } = parts;
}

public abstract class InterpStringPart(TextSpan span)
{
    public TextSpan Span { get; } = span;
}

public sealed class InterpTextPart(TextSpan span, string text) : InterpStringPart(span)
{
    public string Text { get; } = text;
}

public sealed class InterpExprPart(TextSpan span, Expr expression) : InterpStringPart(span)
{
    public Expr Expression { get; } = expression;
}

public sealed class VarargExpr(NodeID id, TextSpan span) : Expr(id, span);

public sealed class FunctionDefExpr(
    NodeID id, TextSpan span,
    List<Parameter> parameters, TypeRef? returnType,
    List<Stmt> body, ReturnStmt? returnStmt,
    bool isAsync = false
) : Expr(id, span)
{
    public List<Parameter> Parameters { get; } = parameters;
    public TypeRef? ReturnType { get; } = returnType;
    public List<Stmt> Body { get; } = body;
    public ReturnStmt? ReturnStmt { get; } = returnStmt;
    public bool IsAsync { get; } = isAsync;
    public List<TypeParamDef> TypeParams { get; set; } = [];

    /// <summary>Whether the function is written as <c>function name()</c>, assigning the variable of that name.</summary>
    public bool IsNamed { get; init; }
}

public sealed class BinaryExpr(NodeID id, TextSpan span, BinaryOp op, Expr left, Expr right) : Expr(id, span)
{
    public BinaryOp Op { get; } = op;
    public Expr Left { get; } = left;
    public Expr Right { get; } = right;

    /// <summary>
    /// Set by type inference when <c>..</c> joins two numbers: the expression is the range of
    /// every number from the left one up to the right one, rather than a concatenation.
    /// </summary>
    public bool IsRange { get; set; }

    /// <summary>
    /// Whether the configured concatenation operator, such as <c>+</c>, joins text here, which the
    /// type checker decides from the operands.
    /// </summary>
    public bool JoinsText { get; set; }

    /// <summary>
    /// Set by type inference for a comparison with <c>operator ==</c> whose right operand may be no
    /// table. Lua compares such values by itself, so the operator is called as a method.
    /// </summary>
    public bool CallsOperatorDirectly { get; set; }

    /// <summary>
    /// Set by type inference when the operator picks one of several overloads of its class that the one Lua calls by
    /// itself may not run: the name of the Lua function holding that overload.
    /// </summary>
    public string? OverloadName { get; set; }

    /// <summary>
    /// Set by type inference when the operator is an extension of the left operand's type: the
    /// extension it lowers to, called with both operands.
    /// </summary>
    public ExtensionMethodNode? Extension { get; set; }
}

public sealed class UnaryExpr(NodeID id, TextSpan span, UnaryOp op, Expr operand) : Expr(id, span)
{
    public UnaryOp Op { get; } = op;
    public Expr Operand { get; } = operand;

    /// <summary>
    /// Set by type inference when the operator is an extension of the operand's type: the
    /// extension it lowers to, called with the operand.
    /// </summary>
    public ExtensionMethodNode? Extension { get; set; }
}

public sealed class NameExpr(NodeID id, TextSpan span, NameRef name) : Expr(id, span)
{
    public NameRef Name { get; } = name;

    /// <summary>
    /// Set by type inference when this name is called and the call picks one overload of it at
    /// compile time, so codegen calls that overload directly instead of its dispatcher.
    /// </summary>
    public bool CallsResolvedOverload { get; set; }

    /// <summary>
    /// The Lua function that the name of a static method means inside its class where the one under the plain name might run
    /// another overload, set by type inference.
    /// </summary>
    public string? OverloadName { get; set; }

    /// <summary>The signature of the function a call of this name runs, the overload picked where there are several, set by type inference.</summary>
    public FunctionType? Called { get; set; }

    /// <summary>
    /// Set by name resolution when no declaration of the name is in scope. Type inference may
    /// still read it as a member of the enum expected where it stands, as <c>RED</c> in
    /// <c>local color: Color = RED</c>, and reports it otherwise.
    /// </summary>
    public bool IsUnresolved { get; set; }

    /// <summary>The type a name without a declaration is written for, set by type inference, or an invalid one where none is expected.</summary>
    public TypID ExpectedType { get; set; } = TypID.Invalid;

    /// <summary>The enum member an unresolved name stands for, set by type inference.</summary>
    public EnumType.Member? EnumMember { get; set; }

    /// <summary>The enum <see cref="EnumMember"/> belongs to.</summary>
    public EnumType? Enum { get; set; }
}

public sealed class ParenExpr(NodeID id, TextSpan span, Expr inner) : Expr(id, span)
{
    public Expr Inner { get; } = inner;
}

public sealed class DotAccessExpr(NodeID id, TextSpan span, Expr @object, NameRef fieldName, bool isOptional = false) : Expr(id, span)
{
    public Expr Object { get; } = @object;
    public NameRef FieldName { get; } = fieldName;
    public bool IsOptional { get; } = isOptional;

    /// <summary>
    /// Set by type inference when this access is the callee of a static method call that picks
    /// one overload at compile time: the name of the Lua function holding that overload.
    /// </summary>
    public string? OverloadName { get; set; }

    /// <summary>
    /// Set by type inference when the field is an extension getter of the object's type: the
    /// extension it lowers to, called with the object.
    /// </summary>
    public ExtensionMethodNode? Extension { get; set; }

    /// <summary>The signature of the function a call through this access runs, the overload picked where there are several, set by type inference.</summary>
    public FunctionType? Called { get; set; }
}

public sealed class IndexAccessExpr(NodeID id, TextSpan span, Expr @object, Expr index) : Expr(id, span)
{
    public Expr Object { get; } = @object;
    public Expr Index { get; } = index;

    /// <summary>
    /// Set by type inference when the access goes through an extension index operator of the
    /// object's type: <c>operator []</c> for a read, <c>operator []=</c> when the access is the
    /// target of an assignment. Codegen calls it instead of indexing.
    /// </summary>
    public ExtensionMethodNode? Extension { get; set; }

    /// <summary>
    /// Set by type inference when <c>++</c> or <c>~~</c> writes the access through an extension's
    /// <c>operator []=</c>, while <see cref="Extension"/> is the <c>operator []</c> reading it.
    /// </summary>
    public ExtensionMethodNode? Setter { get; set; }

    /// <summary>
    /// Set by type inference when the access goes through an index operator, a class's or an
    /// extension's. The operator receives the key as written, so it is not shifted by the
    /// configured index base.
    /// </summary>
    public bool UsesIndexOperator { get; set; }

    /// <summary>The function of a class the index operator is called as, for <c>operator []=</c> when the access is the target of an assignment, as for <see cref="BinaryExpr.OverloadName"/>.</summary>
    public string? OverloadName { get; set; }

    /// <summary>The function writing the access where <c>++</c> or <c>~~</c> does, while <see cref="OverloadName"/> is the one reading it.</summary>
    public string? SetterOverloadName { get; set; }
}

public sealed class FunctionCallExpr(NodeID id, TextSpan span, Expr callee, List<Expr> arguments, bool isOptional = false) : Expr(id, span)
{
    public Expr Callee { get; } = callee;
    public List<Expr> Arguments { get; } = arguments;
    public bool IsOptional { get; } = isOptional;

    /// <summary>
    /// Set by type inference when the callee is a value whose type has an extension call operator:
    /// the extension, called with the callee and the arguments.
    /// </summary>
    public ExtensionMethodNode? Extension { get; set; }

    /// <summary>The function of its class that <c>operator ()</c> of the callee is called as, as for <see cref="BinaryExpr.OverloadName"/>.</summary>
    public string? OverloadName { get; set; }

    /// <summary>
    /// Set by type inference where the call runs an async function without <c>await</c>: how many
    /// arguments come before the callback, which a further value of the last one is not. <c>-1</c>
    /// for every other call.
    /// </summary>
    public int CallbackPosition { get; set; } = -1;
}

public sealed class MethodCallExpr(NodeID id, TextSpan span, Expr @object, NameRef methodName, List<Expr> arguments) : Expr(id, span)
{
    public Expr Object { get; } = @object;
    public NameRef MethodName { get; } = methodName;
    public List<Expr> Arguments { get; } = arguments;

    /// <summary>
    /// Written <c>super:method(args)</c>: calls the base class's version of the method on
    /// <c>self</c>, which <see cref="Object"/> then is, instead of the one the class declares.
    /// </summary>
    public bool IsSuper { get; init; }

    /// <summary>The extension method called, set by type inference. The call then lowers to a plain call with the receiver first.</summary>
    public ExtensionMethodNode? Extension { get; set; }

    /// <summary>
    /// Set by type inference when this call picks one overload of the method at compile time:
    /// the name of the Lua function holding that overload.
    /// </summary>
    public string? OverloadName { get; set; }

    /// <summary>
    /// Set by type inference where the call runs an async function without <c>await</c>: how many
    /// arguments come before the callback, which a further value of the last one is not. <c>-1</c>
    /// for every other call.
    /// </summary>
    public int CallbackPosition { get; set; } = -1;

    /// <summary>The signature of the method the call runs, the overload picked where there are several, set by type inference.</summary>
    public FunctionType? Called { get; set; }
}

public sealed class NonNilAssertExpr(NodeID id, TextSpan span, Expr inner) : Expr(id, span)
{
    public Expr Inner { get; } = inner;
}

public sealed class IncDecExpr(NodeID id, TextSpan span, Expr target, bool isPre, bool isIncrement) : Expr(id, span)
{
    public Expr Target { get; } = target;
    public bool IsPre { get; } = isPre;
    public bool IsIncrement { get; } = isIncrement;

    /// <summary>The function of its class that the operator changing the value is called as, as for <see cref="BinaryExpr.OverloadName"/>.</summary>
    public string? OverloadName { get; set; }
}

public sealed class TypeCheckExpr(NodeID id, TextSpan span, Expr inner, TypeRef targetType) : Expr(id, span)
{
    public Expr Inner { get; } = inner;
    public TypeRef TargetType { get; } = targetType;
}

public sealed class TypeCastExpr(NodeID id, TextSpan span, Expr inner, TypeRef targetType) : Expr(id, span)
{
    public Expr Inner { get; } = inner;
    public TypeRef TargetType { get; } = targetType;
}

public sealed class TypeOfExpr(NodeID id, TextSpan span, Expr inner) : Expr(id, span)
{
    public Expr Inner { get; } = inner;
}

public sealed class InstanceOfExpr(NodeID id, TextSpan span, Expr inner, NameRef className) : Expr(id, span)
{
    public Expr Inner { get; } = inner;
    public NameRef ClassName { get; } = className;
    /// <summary>
    /// The full type reference from the source, including any generic type arguments
    /// (e.g. <c>List&lt;number&gt;</c>). Null if the instanceof target was a bare name.
    /// Generic arguments are validated at compile time and erased at runtime.
    /// </summary>
    public TypeRef? TargetType { get; set; }
}

public sealed class AwaitExpr(NodeID id, TextSpan span, Expr expression) : Expr(id, span)
{
    public Expr Expression { get; } = expression;

    /// <summary>
    /// How many arguments the awaited call passes before its callback: arguments left out before
    /// it are passed as <c>nil</c>, so the callback lands in its own parameter. <c>-1</c> when the
    /// callee is untyped.
    /// </summary>
    public int CallbackPosition { get; set; } = -1;

    /// <summary>
    /// Whether the callee takes varargs, so there may be more arguments before the callback than
    /// <see cref="CallbackPosition"/> says.
    /// </summary>
    public bool CalleeHasVarargs { get; set; }
}

public sealed class TableConstructorExpr(NodeID id, TextSpan span, List<TableField> fields) : Expr(id, span)
{
    public List<TableField> Fields { get; } = fields;

    /// <summary>The type with fields the table is written for, such as the interface of the variable it is given to, set by type inference; null without one.</summary>
    public Type? WrittenFor { get; set; }
}

public sealed class MatchExpr(NodeID id, TextSpan span, Expr scrutinee, List<MatchExprArm> arms) : Expr(id, span)
{
    public Expr Scrutinee { get; } = scrutinee;
    public List<MatchExprArm> Arms { get; } = arms;
}

public sealed class NewExpr(NodeID id, TextSpan span, NameRef className, List<Expr> arguments) : Expr(id, span)
{
    public NameRef ClassName { get; } = className;
    public List<Expr> Arguments { get; } = arguments;

    /// <summary>
    /// The name of the constructor overload the arguments pick, such as <c>new__string</c>, set
    /// when it is known at compile time; <c>null</c> calls <c>new</c>, which dispatches at runtime.
    /// </summary>
    public string? OverloadName { get; set; }

    /// <summary>The signature of the constructor that runs, the overload picked where there are several, set by type inference.</summary>
    public FunctionType? Called { get; set; }
}

public sealed class SuperCallExpr(NodeID id, TextSpan span, List<Expr> arguments) : Expr(id, span)
{
    public List<Expr> Arguments { get; } = arguments;

    /// <summary>The name of the base constructor overload the arguments pick, as for <see cref="NewExpr.OverloadName"/>.</summary>
    public string? OverloadName { get; set; }

    /// <summary>The signature of the base constructor that runs, the overload picked where there are several, set by type inference.</summary>
    public FunctionType? Called { get; set; }
}
