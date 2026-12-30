using System.Collections.Immutable;
using Nebra.Compiler.Annotations;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>
    /// The type a value is written for while it is typed: that of the parameter, variable, field or
    /// return value it is given to. Literals take their literal type from it, function literals the
    /// types of their parameters, table literals those of their fields, and names without a
    /// declaration the enum they are a member of.
    /// </summary>
    private readonly Dictionary<Expr, TypID> _expectedTypes = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The arguments and assigned values that are not typed yet, since the type they are written for
    /// is only known once the function called or the target is, each with what was known about the
    /// variables where it stands: <c>x, list = nil, { x }</c> reads <c>x</c> before it is <c>nil</c>.
    /// </summary>
    private readonly Dictionary<Expr, ImmutableDictionary<AccessPath, TypID>> _waiting = new(ReferenceEqualityComparer.Instance);

    /// <summary>The types <see cref="Probe"/> found.</summary>
    private readonly Dictionary<Expr, TypID> _probed = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Whether the type of <paramref name="value"/> depends on the type it is written for: it is a
    /// literal, or gives one through parentheses, <c>and</c>, <c>or</c>, <c>??</c> or <c>match</c>.
    /// </summary>
    private static bool TakesTypeFromContext(Expr value) => value switch
    {
        TableConstructorExpr or NameExpr { IsUnresolved: true } => true,
        FunctionDefExpr function => TakesSignatureFromContext(function),
        ParenExpr paren => TakesTypeFromContext(paren.Inner),
        BinaryExpr { Op: BinaryOp.And } both => TakesTypeFromContext(both.Right),
        BinaryExpr { Op: BinaryOp.Or or BinaryOp.NilCoalesce } either => TakesTypeFromContext(either.Left) || TakesTypeFromContext(either.Right),
        MatchExpr match => match.Arms.Any(arm => arm.Value != null && TakesTypeFromContext(arm.Value)),
        _ => LiteralValue.Of(value) != null,
    };

    /// <summary>
    /// Whether <paramref name="function"/> has a parameter without an annotation, or returns values
    /// without saying of which type.
    /// </summary>
    private static bool TakesSignatureFromContext(FunctionDefExpr function) =>
        function.Parameters.Any(parameter => parameter.TypeAnnotation == null)
        || function.ReturnType == null && (function.ReturnStmt != null || ReturnedValues(function.Body, null).Any());

    /// <summary>Whether <paramref name="value"/> is or holds a function literal with a parameter that has no annotation.</summary>
    private static bool HoldsUntypedFunction(Expr value) => value switch
    {
        FunctionDefExpr function => function.Parameters.Any(parameter => parameter.TypeAnnotation == null),
        TableConstructorExpr table => table.Fields.Any(field => HoldsUntypedFunction(field.Value)),
        ParenExpr paren => HoldsUntypedFunction(paren.Inner),
        BinaryExpr { Op: BinaryOp.And or BinaryOp.Or or BinaryOp.NilCoalesce } binary => HoldsUntypedFunction(binary.Left) || HoldsUntypedFunction(binary.Right),
        _ => false,
    };

    /// <summary>
    /// The type of <paramref name="value"/> where a value of type <paramref name="expected"/> is
    /// wanted, which it takes what it does not say itself from; see <see cref="_expectedTypes"/>.
    /// Whether it fits is for the caller to check.
    /// </summary>
    private TypID SynthesizeFor(PassContext pc, Expr value, TypID expected)
    {
        if (_waiting.Remove(value, out var known)) return Knowing(known, () => SynthesizeFor(pc, value, expected));
        if (expected == TypID.Invalid || !(TakesTypeFromContext(value) || MayChooseTested(value))) return AsTypeParameter(pc, value, expected, SynthesizeExpr(pc, value));

        if (value is NameExpr name) name.ExpectedType = expected;
        _expectedTypes[value] = expected;
        try
        {
            return AsTypeParameter(pc, value, expected, SynthesizeExpr(pc, value));
        }
        finally
        {
            _expectedTypes.Remove(value);
        }
    }

    /// <summary>The type <paramref name="value"/> is written for, or an invalid one where it is not known.</summary>
    private TypID ExpectedTypeOf(Expr value) => _expectedTypes.GetValueOrDefault(value, TypID.Invalid);

    /// <summary>Types the values among <paramref name="values"/> no expected type was found for.</summary>
    private void SynthesizeWaiting(PassContext pc, IEnumerable<Expr> values)
    {
        foreach (var value in values.Where(_waiting.ContainsKey)) SynthesizeFor(pc, value, TypID.Invalid);
    }

    /// <summary>
    /// The type <paramref name="value"/> has on its own, without reporting anything about it: a look
    /// ahead at a value that is typed once the type it is written for is known.
    /// </summary>
    private TypID Probe(PassContext pc, Expr value)
    {
        if (_probed.TryGetValue(value, out var known)) return known;

        var isWaiting = _waiting.TryGetValue(value, out var knownThere);
        var type = SynthesizeFor(WithoutDiagnostics(pc), value, TypID.Invalid);
        if (isWaiting) _waiting.Add(value, knownThere!);
        _probed[value] = type;
        return type;
    }

    /// <summary>
    /// Whether <paramref name="value"/>, which takes its type from the context, can be written where
    /// a value of <paramref name="expected"/> is wanted. Tells overloads and the members of a union
    /// apart before the value is typed for one of them.
    /// </summary>
    private bool CouldFit(PassContext pc, Expr value, TypID expected)
    {
        if (!pc.Pkg!.Types.GetByID(Evaluate(pc, expected), out var type) || type.Kind == TypeKind.PrimitiveAny) return true;
        if (type is TypeParameterType open && !IsFixed(open))
        {
            if (open.ExtendsBound is { } bound) return CouldFit(pc, value, bound);
            if (open.ImplementsBounds.Count == 0) return true;
        }

        switch (value)
        {
            case ParenExpr paren:
                return CouldFit(pc, paren.Inner, expected);
            case BinaryExpr { Op: BinaryOp.And } both:
                return CouldFit(pc, both.Right, expected);
            case BinaryExpr { Op: BinaryOp.Or or BinaryOp.NilCoalesce } either:
                return CouldFit(pc, either.Left, MakeNullable(pc, expected))
                    && (CouldFit(pc, either.Right, expected) || either.Op == BinaryOp.Or && !CanBeFalsy(pc, FirstValue(pc, Probe(pc, either.Left))));
            case MatchExpr match:
                return match.Arms.All(arm => CouldFit(pc, arm.Value, expected));
            case NameExpr { IsUnresolved: true } name when EnumsIn(pc, expected).Any(candidate => HasMember(candidate, name)):
                return true;
            case NameExpr { IsUnresolved: true } when _asksForEnumMembers:
                return false;
        }

        if (value is not (FunctionDefExpr or TableConstructorExpr))
            return IsTypeAssignable(pc, type.ID, LiteralValue.Of(value) is { } literal ? pc.Types.LiteralOf(literal).ID : FirstValue(pc, Probe(pc, value)));
        if (type is UnionType union) return union.Types.Any(member => CouldFit(pc, value, member.ID));

        return value is TableConstructorExpr table
            ? CouldBuild(pc, table, type)
            : type.Kind == TypeKind.PrimitiveFunction || type is FunctionType signature && CouldTake(pc, (FunctionDefExpr)value, signature);
    }

    /// <summary>Whether a value of <paramref name="type"/> may be left out.</summary>
    private bool TakesNil(PassContext pc, TypID type) => type == pc.Types.PrimAny.ID || IsNullable(pc, Evaluate(pc, type));

    /// <summary>
    /// Whether <paramref name="function"/> can be called with the arguments of
    /// <paramref name="signature"/>: those it declares beyond them have no type, a default value or
    /// allow <c>nil</c>, and the types of the others fit.
    /// </summary>
    private bool CouldTake(PassContext pc, FunctionDefExpr function, FunctionType signature)
    {
        var parameters = function.Parameters.Where(parameter => !parameter.IsVararg).ToList();
        for (var i = 0; i < parameters.Count; i++)
        {
            var type = ResolveParamType(pc, parameters[i]);
            if (ParameterAt(signature, i) is { } given)
            {
                if (!IsTypeAssignable(pc, type.ID, given.ID)) return false;
            }
            else if (!signature.IsVararg && parameters[i].DefaultValue == null && !TakesNil(pc, type.ID))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reports the literal fields of a table written for a contract that break a rule of the contract.</summary>
    private static void CheckContractLiteral(PassContext pc, TableConstructorExpr table, Type shape)
    {
        if (shape is not InterfaceType { IsContract: true } contract) return;

        foreach (var field in table.Fields)
        {
            var name = field.Name?.Name ?? (field.Key as StringLiteralExpr)?.Value;
            if (name == null) continue;

            foreach (var rule in contract.RulesOf(name).Where(rule => rule.Rejects(field.Value)))
            {
                pc.Diag.Report(field.Value.Span, DiagnosticCode.ErrContractViolation, name, contract.Name, rule.Requirement);
            }
        }
    }

    /// <summary>Records the rules written on a field of a contract, reporting those that are malformed or do not fit the field's type.</summary>
    private void ReadContractRules(PassContext pc, InterfaceType contract, InterfaceFieldNode field, Type fieldType)
    {
        var rules = new List<ContractRule>();
        foreach (var annotation in field.Annotations.Where(annotation => !BuiltinAnnotations.IsBuiltin(annotation.Name.Name)))
        {
            if (ContractRules.ParametersOf(annotation) is { } parameters && AnnotationArguments.ReportMisplaced(pc.Diag, annotation, parameters)) continue;

            var rule = ContractRules.Parse(annotation, out var problem);
            if (rule == null)
            {
                pc.Diag.Report(annotation.Span, DiagnosticCode.ErrContractRuleInvalid, annotation.Name.Name, problem!);
                continue;
            }

            if (!RuleFits(rule, fieldType))
            {
                pc.Diag.Report(annotation.Span, DiagnosticCode.ErrContractRuleType, annotation.Name.Name, TypeName(pc, fieldType.ID));
                continue;
            }

            rules.Add(rule);
        }

        contract.FieldRules[field.Name.Name] = rules;
    }

    private static bool RuleFits(ContractRule rule, Type fieldType)
    {
        if (fieldType is UnionType union)
        {
            return union.Types.Where(member => member.Kind != TypeKind.PrimitiveNil).All(member => RuleFits(rule, member));
        }

        if (fieldType.Kind == TypeKind.PrimitiveAny) return true;

        var isText = fieldType.Kind == TypeKind.PrimitiveString || fieldType is LiteralType { Value.Kind: LiteralKind.String };
        return rule.Kind switch
        {
            ContractRuleKind.Range or ContractRuleKind.Integer => fieldType.Kind == TypeKind.PrimitiveNumber || fieldType is LiteralType { Value.Kind: LiteralKind.Number },
            ContractRuleKind.Pattern => isText,
            _ => isText || fieldType.Kind == TypeKind.TableArray
        };
    }

    /// <summary><paramref name="function"/> with every parameter no argument told the type of taking anything.</summary>
    private FunctionType WithoutTypeParameters(PassContext pc, FunctionType function)
    {
        var parameters = function.ParamTypes.Select(type => HoldsOpenTypeParameter(type) ? pc.Types.PrimAny : type);
        var varargType = function.VarargType != null && HoldsOpenTypeParameter(function.VarargType) ? pc.Types.PrimAny : function.VarargType;
        return (FunctionType)GetType(pc, pc.Types.FuncOf(parameters, function.ReturnType, function.IsVararg, varargType));
    }

    private bool HoldsOpenTypeParameter(Type type) => TypeParametersIn(type).Any(typeParameter => !IsFixed(typeParameter));

    /// <summary>The signature <paramref name="literal"/> is written for, with <c>any</c> for the types nothing tells.</summary>
    private FunctionType? SignatureFor(PassContext pc, FunctionDefExpr literal)
    {
        var expected = ExpectedTypeOf(literal);
        if (expected == TypID.Invalid || ExpectedSignature(pc, Evaluate(pc, expected)) is not { } signature) return null;
        return signature.ParamTypes.Append(signature.VarargType).OfType<Type>().Any(HoldsOpenTypeParameter) ? WithoutTypeParameters(pc, signature) : signature;
    }

    /// <summary>
    /// The function type a value of <paramref name="expected"/> is: the type itself, or the one
    /// function type of a union such as <c>((number) -&gt; nil)?</c>.
    /// </summary>
    private FunctionType? ExpectedSignature(PassContext pc, TypID expected)
    {
        if (!pc.Pkg!.Types.GetByID(expected, out var type)) return null;
        if (type is FunctionType function) return function;
        if (type is not UnionType union) return null;

        var functions = union.Types.OfType<FunctionType>().ToList();
        return functions.Count == 1 ? functions[0] : null;
    }

    /// <summary>
    /// The signature <c>function a.b.c(...)</c> is written for: the type of the field <c>c</c> of
    /// what <c>a.b</c> is, as <c>love.update</c> is a field of the <c>love</c> table typed as the
    /// callback LÖVE calls. <c>null</c> for a plain function or a method, or a field of no function type.
    /// </summary>
    private FunctionType? ExpectedSignatureOfField(PassContext pc, FunctionDecl declaration)
    {
        var path = NamesOf(declaration);
        if (path.Count < 2 || TypeOfPath(pc, path) is not { } field) return null;

        var signature = ExpectedSignature(pc, Evaluate(pc, field.ID));
        if (signature == null || declaration.MethodName == null || signature.ParamNames.Count == 0 || signature.ParamNames[0] != "self") return signature;
        return (FunctionType)GetType(pc, pc.Types.FuncOf(signature.ParamTypes.Skip(1), signature.ReturnType, signature.IsVararg, signature.VarargType));
    }

    /// <summary>
    /// The type of <c>a.b.c</c>, each name a field of what the names before it are; <c>null</c>
    /// where one is not known.
    /// </summary>
    private Type? TypeOfPath(PassContext pc, List<NameRef> path)
    {
        if (!pc.Pkg!.Types.GetByID(LookupSymbolType(pc, path[0].Sym), out var current)) return null;

        foreach (var name in path.Skip(1))
        {
            if (!pc.Pkg.Types.GetByID(Evaluate(pc, StripNil(pc, current.ID)), out var owner)) return null;
            var member = Type.FieldTypeOf(owner, name.Name) ?? MethodOf(owner, name.Name);
            if (member == null) return null;
            current = member;
        }

        return current;
    }

    private static Type? MethodOf(Type owner, string name)
    {
        return owner switch
        {
            ClassTableType { Class: var named } => MethodOf(named, name),
            ClassType classType => Type.ClassChainOf(classType).Select(current => current.Methods.GetValueOrDefault(name)).FirstOrDefault(method => method != null),
            InterfaceType interfaceType => Type.BaseInterfacesOf(interfaceType).Prepend(interfaceType)
                .Select(candidate => candidate.Methods.GetValueOrDefault(name))
                .FirstOrDefault(method => method != null),
            _ => null,
        };
    }

    /// <summary>
    /// Types the implicit <c>self</c> of <c>function a.b:method(...)</c> as what <c>a.b</c> is,
    /// the table the method is called on. A method added to the <c>string</c> library is called on
    /// a string, and one added to a class on an instance.
    /// </summary>
    private void TypeMethodSelf(PassContext pc, FunctionDecl declaration)
    {
        if (declaration.MethodName == null) return;
        if (!pc.Pkg!.Scopes.EnclosingScope(declaration.ID, out var scope) || !pc.Pkg.Scopes.LookupOnlyCurrent(scope, "self", out var self)) return;

        var owner = TypeOfPath(pc, declaration.NamePath);
        if (owner is { Kind: not TypeKind.PrimitiveAny } && owner == pc.Types.PrimString.MethodLibrary) owner = pc.Types.PrimString;
        if (owner is ClassTableType { Class: var classType }) owner = classType;
        pc.Pkg.Syms.SetType(self, owner != null ? StripNil(pc, owner.ID) : pc.Types.PrimAny.ID);
    }

    /// <summary>The type of an unannotated parameter from the signature <paramref name="expected"/> a function is written for.</summary>
    private static Type? ParamTypeFrom(FunctionType? expected, Parameter parameter, int index)
    {
        if (expected == null || parameter.TypeAnnotation != null) return null;
        if (parameter.IsVararg) return expected.IsVararg ? expected.VarargType : null;
        if (index < expected.ParamTypes.Count) return expected.ParamTypes[index];
        return expected.IsVararg ? expected.VarargType : null;
    }
}
