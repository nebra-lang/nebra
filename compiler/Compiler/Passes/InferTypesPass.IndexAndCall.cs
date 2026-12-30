using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    private const string IndexOperator = "__op_index";
    private const string NewIndexOperator = "__op_newindex";
    private const string CallOperator = "__op_call";

    /// <summary>
    /// Types reading <c>object[key]</c> through <c>operator []</c>, declared by the object's class
    /// or by an extension of its type.
    /// </summary>
    private bool TryIndexOperator(PassContext pc, IndexAccessExpr idx, Type objectType, TypID key, out TypID result)
    {
        key = LiteralOr(pc, idx.Index, key);
        idx.OverloadName = null;
        var written = new CallArguments(idx.Index.Span, [idx.Index], [key]);
        if (ReportsOperatorOfClass(pc, idx.Object, objectType.ID, IndexOperator))
        {
            result = pc.Types.PrimAny.ID;
            return true;
        }

        if (TryUnionIndexOperator(pc, idx, objectType, IndexOperator, written, out result)) return true;
        if (TryClassOperator(pc, objectType, IndexOperator, written, NamesMember(pc, key) ? null : idx.Object, out result, out var directly))
        {
            idx.UsesIndexOperator = true;
            idx.OverloadName = directly;
            return true;
        }

        if (!TryExtensionCallOperator(pc, objectType, IndexOperator, new CallArguments(idx.Span, [idx.Index], [key]), out var extension, out result)) return false;

        idx.Extension = extension;
        idx.UsesIndexOperator = true;
        return true;
    }

    /// <summary>
    /// Types the assignment of a value of type <paramref name="value"/> to <c>container[key]</c> through
    /// <c>operator []=</c>, declared by the container's class or by an extension of its type. One that takes its
    /// type from the context is <paramref name="written"/> for the operators that take the key.
    /// </summary>
    private bool TryNewIndexOperator(PassContext pc, IndexAccessExpr target, TypID container, TypID key, Expr? written, ref TypID value)
    {
        target.OverloadName = null;
        var objectType = StripNil(pc, container);
        if (!pc.Pkg!.Types.GetByID(objectType, out var type)) return false;

        if (target.Index is StringLiteralExpr member && Type.ClassOf(type) is { } owner && owner.MembersNamed(member.Value).Any()) return false;

        key = LiteralOr(pc, target.Index, key);
        if (written != null && _waiting.ContainsKey(written) && OperandOf(pc, objectType, NewIndexOperator, 2, key) is var expected && expected != TypID.Invalid)
            value = LiteralOr(pc, written, SynthesizeOne(pc, written, expected));

        if (ReportsOperatorOfClass(pc, target.Object, type.ID, NewIndexOperator)) return true;
        if (TryUnionIndexOperator(pc, target, type, NewIndexOperator, new CallArguments(target.Span, [], [key, value]), out _)) return true;
        if (TryClassOperator(pc, type, NewIndexOperator, new CallArguments(target.Span, [], [key, value]), NamesMember(pc, key) ? null : target.Object, out _, out var directly))
        {
            target.UsesIndexOperator = true;
            target.OverloadName = directly;
            return true;
        }

        if (MembersOf(pc, objectType).FirstOrDefault(member => HasOperator(pc, member, IndexOperator) && !HasOperator(pc, member, NewIndexOperator)) is { } readOnly)
        {
            TryClassOperator(pc, readOnly, IndexOperator, new CallArguments(target.Index.Span, [target.Index], [key]), null, out _, out _);
            pc.Diag.Report(target.Span, DiagnosticCode.ErrIndexWithoutAssignment, TypeName(pc, readOnly.ID));
            return true;
        }

        if (!TryExtensionCallOperator(pc, type, NewIndexOperator, new CallArguments(target.Span, [], [key, value]), out var extension, out _))
            return ReportsUnassignableEntry(pc, target, type, key, value);

        target.Extension = extension;
        target.UsesIndexOperator = true;
        return true;
    }

    /// <summary>Whether <paramref name="key"/> may be the name of a member, which an object gives before its index operators are asked.</summary>
    private bool NamesMember(PassContext pc, TypID key) => MembersOf(pc, WithoutLiterals(pc, key)).Any(member => member.Kind is TypeKind.PrimitiveString or TypeKind.PrimitiveAny or TypeKind.TypeParameter);

    /// <summary>
    /// Reports an assignment to an entry that an extension can read but not write, for which it has
    /// no <c>operator []=</c> or one that takes other values.
    /// </summary>
    private bool ReportsUnassignableEntry(PassContext pc, IndexAccessExpr target, Type type, TypID key, TypID value)
    {
        if (!TryExtensionCallOperator(pc, type, IndexOperator, new CallArguments(target.Span, [target.Index], [key]), out _, out _)) return false;

        var writer = FindExtension(pc, type, ExtensionMemberKind.Operator, NewIndexOperator, candidate => IsTypeAssignable(pc, candidate.Signature!.ParamTypes[1].ID, key));
        if (writer == null) pc.Diag.Report(target.Span, DiagnosticCode.ErrIndexWithoutAssignment, TypeName(pc, type.ID));
        else pc.Diag.Report(target.Span, DiagnosticCode.ErrTypeMismatch, TypeName(pc, writer.Signature!.ParamTypes[2].ID), TypeName(pc, value));
        return true;
    }

    /// <summary>
    /// Types calling a value through <c>operator ()</c>, declared by its class or by an extension
    /// of its type, or through a method <c>__call</c>, which Lua calls the same way. Calling a class itself stays an error; instances are created with <c>new</c>.
    /// </summary>
    private bool TryCallOperator(PassContext pc, FunctionCallExpr call, Type calleeType, CallArguments arguments, out TypID result)
    {
        call.OverloadName = null;
        if (TryUnionCallOperator(pc, call, calleeType, arguments, out result)) return true;
        if (TryClassOperator(pc, calleeType, CallOperator, arguments, call.Callee, out result, out var directly))
        {
            call.OverloadName = directly;
            return true;
        }

        if (TryCallHeld(pc, calleeType, arguments, out result)) return true;
        if (!TryExtensionCallOperator(pc, calleeType, CallOperator, arguments, out var extension, out result)) return false;

        call.Extension = extension;
        return true;
    }

    /// <summary>Types calling an object or a table of <paramref name="type"/> whose own type says how to call it.</summary>
    private bool TryCallHeld(PassContext pc, Type type, CallArguments arguments, out TypID result) =>
        TryClassOperator(pc, type, CallOperator, arguments, null, out result, out _) || TryClassOperator(pc, type, "__call", arguments, null, out result, out _) || TryMetaCall(pc, type, arguments, out result);

    /// <summary>
    /// Types applying the class operator <paramref name="name"/> of <paramref name="type"/> to
    /// <paramref name="arguments"/>, reporting the use when none of its overloads takes them.
    /// Returns <c>false</c> when the class declares no such operator. The object is the value of <paramref name="receiver"/>
    /// where it may be called <paramref name="directly"/>, as for <see cref="ApplyOperator"/>.
    /// </summary>
    private bool TryClassOperator(PassContext pc, Type type, string name, CallArguments arguments, Expr? receiver, out TypID result, out string? directly)
    {
        result = pc.Types.PrimAny.ID;
        directly = null;
        if (type is not ClassType classType) return false;

        var (overloads, _) = CollectMethodOverloads(pc, classType, name, staticOnly: false);
        if (overloads.Count == 0) return false;

        var passed = arguments.WithReceiver(classType.ID);
        if (PickOperator(pc, classType, name, passed) is { } picked)
            result = CompleteCall(pc, ReachedAs(pc, classType, name, picked, passed, receiver, out directly).Function, passed);
        else if (overloads.Count == 1)
            result = CompleteCall(pc, overloads[0], NamedByBaseType(pc, overloads[0], passed));
        else
            ReportNoMatchingOverload(pc, $"operator {OperatorSymbol(name)}", overloads, passed, skipSelf: true);
        return true;
    }

    /// <summary>
    /// <paramref name="arguments"/> as a message should name them where <paramref name="function"/>
    /// does not take them: a literal by its base type, unless literals are what is asked for.
    /// </summary>
    private CallArguments NamedByBaseType(PassContext pc, FunctionType function, CallArguments arguments)
    {
        var types = arguments.Types.Select((type, position) =>
            ParameterAt(function, position) is { } parameter && LiteralBase(parameter) == null && !IsTypeAssignable(pc, parameter.ID, type) ? WithoutLiterals(pc, type) : type);
        return new CallArguments(arguments.Span, arguments.Written, types.ToList(), arguments.Rest, arguments.Receivers);
    }

    /// <summary>
    /// Types applying the extension operator <paramref name="name"/> of <paramref name="type"/> to
    /// <paramref name="arguments"/>: the first of its overloads that takes them.
    /// </summary>
    private bool TryExtensionCallOperator(PassContext pc, Type type, string name, CallArguments arguments,
        out ExtensionMethodNode? extension, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        extension = null;
        if (type.Kind == TypeKind.PrimitiveAny || pc.Types.ExtendedTypes.Count == 0 || HasOwnOperator(pc, type, name, null)) return false;

        var passed = arguments.WithReceiver(type.ID);
        extension = FindExtension(pc, type, ExtensionMemberKind.Operator, name, candidate => TakesEnumMembers(pc, candidate.Signature!, passed))
            ?? FindExtension(pc, type, ExtensionMemberKind.Operator, name, candidate => Takes(pc, candidate.Signature!, passed));
        if (extension == null) return false;

        UseExtension(pc, extension, arguments.Span, type);
        result = CompleteCall(pc, extension.Signature!, passed);
        return true;
    }
}
