using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Checks every type written in a build: that type arguments fit the bounds of the type parameters
/// they fill in, and that <c>keyof</c>, indexed access and utility types are given types with fields.
/// Runs after <see cref="InferTypesPass"/>, which wires up the class hierarchy and the members
/// these depend on.
/// </summary>
public sealed class ValidateGenericConstraintsPass() : Pass(PassName, PassScope.PerBuild, noErrors: false, InferTypesPass.PassName)
{
    public const string PassName = "ValidateGenericConstraints";

    private readonly InferTypesPass _inference = new();
    private PassContext _context = null!;

    public override bool Run(PassContext context)
    {
        foreach (var pkg in context.Pkgs)
        {
            _context = new PassContext(context.Diag, context.Pkgs, pkg, null, context.Types, context.SymAlloc, context.ScopeAlloc, context.NodeAlloc,
                context.Names, context.Cache, context.Config);
            foreach (var file in pkg.Files)
            {
                foreach (var statement in file.Hir.Body) Visit(statement);
                if (file.Hir.Return != null) Visit(file.Hir.Return);
            }
        }
        return true;
    }

    private void Visit(Node node)
    {
        using var typeParams = _inference.FixTypeParams(WrittenTypes.TypeParamsOf(node));
        if (node is ClassDecl or InterfaceDecl) ValidateHeritage((Decl)node);
        if (node is InterfaceDecl declaration) ValidateMembers(declaration);
        foreach (var type in WrittenTypes.Of(node)) VisitType(type);
        foreach (var child in NodeTree.Children(node)) Visit(child);
    }

    private void VisitType(TypeRef type)
    {
        foreach (var part in WrittenTypes.PartsOf(type)) VisitType(part);
        switch (type)
        {
            case GenericTypeRef generic:
                ValidateUtilityType(generic);
                if (_context.Types.GetByID(generic.ResolvedType, out var instance)) ValidateArguments(instance, generic.Arguments);
                break;
            case KeyOfTypeRef keyOf:
                ValidateKeyOf(keyOf);
                break;
            case IndexedAccessTypeRef indexed:
                ValidateIndexedAccess(indexed);
                break;
            case StructTypeRef structure:
                ReportRepeated(structure.Fields.Select(field => field.Name), field => field.Name, "this type");
                break;
        }
    }

    /// <summary>Reports a field an interface declares twice, and a method it declares twice with the same parameters.</summary>
    private void ValidateMembers(InterfaceDecl declaration)
    {
        ReportRepeated(declaration.Fields.Select(field => field.Name), field => field.Name, $"'{declaration.Name.Name}'");

        var signatures = declaration.Methods.ToDictionary(method => method.Name, method =>
            $"{method.Name.Name}({string.Join(", ", method.Parameters.Select(ParameterKey))}) @{Annotations.BuiltinAnnotations.ExtractSide(method.Annotations)}",
            ReferenceEqualityComparer.Instance);
        ReportRepeated(declaration.Methods.Select(method => method.Name), method => signatures[method], $"'{declaration.Name.Name}'");

        static string ParameterKey(Parameter parameter) => $"{(parameter.IsVararg ? "..." : "")}{parameter.TypeAnnotation?.ResolvedType.ToString() ?? "any"}";
    }

    private void ReportRepeated(IEnumerable<NameRef> members, Func<NameRef, string> keyOf, string owner)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in members.Where(member => !seen.Add(keyOf(member))))
            _context.Diag.Report(member.Span, DiagnosticCode.ErrDuplicateMember, member.Name, owner);
    }

    /// <summary>Checks the type arguments a class or interface gives to what it extends and implements.</summary>
    private void ValidateHeritage(Decl declaration)
    {
        IEnumerable<(NameRef Name, List<TypeArgRef> Arguments)> heritage = declaration switch
        {
            ClassDecl classDecl => classDecl.Interfaces.Zip(classDecl.InterfaceTypeArgs)
                .Concat(classDecl.BaseClass == null ? [] : [(classDecl.BaseClass, classDecl.BaseClassTypeArgs)]),
            InterfaceDecl interfaceDecl => interfaceDecl.BaseInterfaces.Zip(interfaceDecl.BaseInterfaceTypeArgs),
            _ => [],
        };
        foreach (var (name, arguments) in heritage)
        {
            foreach (var wildcard in arguments.OfType<WildcardTypeArgRef>())
                if (!name.IsMissing) _context.Diag.Report(wildcard.Span, DiagnosticCode.ErrWildcardNotAllowedHere, name.Name);
            if (_context.Pkg!.Syms.GetByID(name.Sym, out var symbol) && _context.Types.GetByID(symbol.Type, out var definition))
                ValidateArguments(definition, arguments);
        }
    }

    /// <summary>
    /// Reports each of the type arguments <paramref name="written"/> for the generic class or interface
    /// <paramref name="type"/> that does not fit a bound of its type parameter.
    /// </summary>
    private void ValidateArguments(IR.Type type, List<TypeArgRef> written)
    {
        var typeParams = type switch
        {
            ClassType classType => (classType.GenericDefinition ?? classType).TypeParams,
            InterfaceType interfaceType => (interfaceType.GenericDefinition ?? interfaceType).TypeParams,
            _ => [],
        };
        var arguments = written.Zip(typeParams, (argument, typeParam) => (Reference: WrittenTypes.OfArguments([argument]).FirstOrDefault(), TypeParam: typeParam))
            .Where(argument => argument.Reference != null && argument.Reference.ResolvedType != TypID.Invalid).ToList();
        var bindings = written.Zip(typeParams).ToDictionary(pair => pair.Second.ID, pair =>
            pair.First is ConcreteTypeArgRef concrete && _context.Types.GetByID(concrete.Type.ResolvedType, out var given) ? given : _context.Types.PrimAny);

        foreach (var (reference, typeParam) in arguments)
        {
            if (_inference.ViolatedByWritten(_context, typeParam, reference!.ResolvedType, bindings) is { } bound)
                _context.Diag.Report(reference.Span, DiagnosticCode.ErrTypeParamBoundViolation, TypeName(reference.ResolvedType), TypeName(bound), typeParam.Name);
        }
    }

    /// <summary>
    /// Reports a utility type of a type without fields, such as <c>Partial&lt;number&gt;</c>, and a
    /// <c>Pick</c> or <c>Omit</c> naming a field its type does not have.
    /// </summary>
    private void ValidateUtilityType(GenericTypeRef reference)
    {
        if (!_context.Types.GetByID(reference.ResolvedType, out var resolved) || resolved is not UtilityType utility) return;

        var target = utility.Target;
        if (target is TypeParameterType or KeyOfType or IndexedAccessType or UtilityType || target.Kind == TypeKind.PrimitiveAny) return;
        if (IR.Type.PublicFieldNamesOf(target) is not { } names)
        {
            _context.Diag.Report(reference.Span, DiagnosticCode.ErrUtilityNonShape, reference.Name.Name, TypeName(target.ID));
            return;
        }

        if (utility.Keys == null || reference.Arguments.Count < 2) return;
        var keys = utility.Keys is UnionType union ? union.Types : [utility.Keys];
        foreach (var key in keys)
        {
            if (key is not LiteralType { Value.StringValue: { } name } literal || names.Contains(name)) continue;
            if (utility.Utility == UtilityKind.Omit && IR.Type.FieldNamesOf(target)!.Contains(name)) continue;

            _context.Diag.Report(reference.Arguments[1].Span, DiagnosticCode.ErrNoSuchKey, TypeName(target.ID), literal.Value.Text,
                string.Join(", ", names.Select(field => LiteralValue.Of(field).Text)));
        }
    }

    /// <summary>Reports a <c>keyof</c> of a type that has no fields to name, such as <c>keyof number</c>.</summary>
    private void ValidateKeyOf(KeyOfTypeRef keyOf)
    {
        if (!_context.Types.GetByID(keyOf.Target.ResolvedType, out var target)) return;
        if (target is TypeParameterType or KeyOfType or IndexedAccessType || target.Kind == TypeKind.PrimitiveAny) return;
        if (IR.Type.PublicFieldNamesOf(target) == null)
            _context.Diag.Report(keyOf.Target.Span, DiagnosticCode.ErrKeyOfNonShape, TypeName(target.ID));
    }

    /// <summary>
    /// Reports an indexed access type naming a field its type does not have, such as
    /// <c>Events["nope"]</c>, and one of a type that is no table.
    /// </summary>
    private void ValidateIndexedAccess(IndexedAccessTypeRef indexed)
    {
        if (!_context.Types.GetByID(indexed.Target.ResolvedType, out var target) || !_context.Types.GetByID(indexed.Index.ResolvedType, out var index)) return;
        if (target is TypeParameterType or KeyOfType or IndexedAccessType or UtilityType || target.Kind == TypeKind.PrimitiveAny) return;
        if (index is TypeParameterType or KeyOfType or IndexedAccessType || index.Kind == TypeKind.PrimitiveAny) return;

        if (IR.Type.FieldNamesOf(target) is not { } names)
        {
            var keyType = target switch
            {
                TableArrayType => _context.Types.PrimNumber,
                TableMapType map => map.KeyType,
                _ => null,
            };
            if (keyType == null) _context.Diag.Report(indexed.Target.Span, DiagnosticCode.ErrTypeNotIndexable, TypeName(target.ID));
            else if (!_inference.Fits(_context, keyType.ID, index.ID)) _context.Diag.Report(indexed.Index.Span, DiagnosticCode.ErrTypeMismatch, TypeName(keyType.ID), TypeName(index.ID));
            return;
        }

        var keys = index is UnionType union ? union.Types : [index];
        foreach (var key in keys)
        {
            if (key is LiteralType { Value.StringValue: { } name } && names.Contains(name)) continue;

            _context.Diag.Report(indexed.Index.Span, DiagnosticCode.ErrNoSuchKey, TypeName(target.ID), TypeName(key.ID),
                string.Join(", ", names.Select(field => LiteralValue.Of(field).Text)));
        }
    }

    private string TypeName(TypID id) =>
        _context.Types.GetByID(id, out var type) ? InferTypesPass.FormatTypeName(type) : "<unknown>";
}
