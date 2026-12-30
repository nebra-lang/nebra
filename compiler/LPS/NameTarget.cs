using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.LPS;

/// <summary>What a name stands for. Two names with an equal target mean the same thing.</summary>
public abstract record NameTarget;

/// <summary>A variable, function, parameter, type or type parameter.</summary>
public sealed record SymbolTarget(SymID Symbol) : NameTarget;

/// <summary>A field, method, accessor or enum member, by the type that declares it.</summary>
public sealed record MemberTarget(Type Owner, string Name) : NameTarget;

/// <summary>A method or getter an <c>extend</c> block adds to a type.</summary>
public sealed record ExtensionTarget(ExtensionMethodNode Member) : NameTarget;

/// <summary>
/// A field of a table without a declared type, by the variable that holds the table and the
/// names leading to the field, such as <c>start</c> of <c>local M = {}</c>.
/// </summary>
public sealed record PathTarget(SymID Root, string Path) : NameTarget;

/// <summary>A label a <c>goto</c> jumps to.</summary>
public sealed record LabelTarget(LabelStmt Label) : NameTarget;

/// <summary>A parameter of an annotation, which the file defining the annotation declares.</summary>
public sealed record AnnotationParameterTarget(string Annotation, string Name) : NameTarget;

/// <summary>The parameter a type predicate narrows where the signature does not name its parameters.</summary>
public sealed record UnboundTarget(NameRef Name) : NameTarget;

/// <summary>A member of a value whose type says nothing about its members.</summary>
public sealed record UnknownMemberTarget(string Name) : NameTarget;
