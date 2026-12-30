using Nebra.Compiler.Codegen;
using Nebra.Configuration.Converter;
using Nebra.Diagnostics;
using Nebra.Compiler.Declarations;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

/// <summary>
/// The resolve type refs pass is responsible for resolving type references in the source code. It binds their
/// type references to their respective type IDs.
/// </summary>
public class ResolveTypeRefsPass() : Pass(PassName, PassScope.PerBuild)
{
    public const string PassName = "ResolveTypeRefs";

    private PassContext _ctx = null!;

    /// <summary>The name of the <c>declare module</c> each declaration in one is a member of.</summary>
    private readonly Dictionary<NodeID, string> _declaringModule = new();
    private PackageContext _pkg = null!;
    private ScopeID _currentScope = ScopeID.Invalid;

    /// <summary>How many blocks and functions enclose the statements being resolved.</summary>
    private int _depth;

    /// <summary>The classes, interfaces and enums written in source, and the names of all there are.</summary>
    private readonly HashSet<Type> _sourceTypes = [];
    private readonly Dictionary<string, HashSet<Type>> _typesByName = new(StringComparer.Ordinal);

    public override bool Run(PassContext context)
    {
        _ctx = context;
        _declaringModule.Clear();
        _sourceTypes.Clear();
        _typesByName.Clear();
        foreach (var module in context.Pkgs.SelectMany(package => package.Files).SelectMany(file => file.Hir.Body).OfType<DeclareModuleDecl>())
        {
            foreach (var member in module.Members)
            {
                _declaringModule[member.ID] = module.ModuleName.Name;
            }
        }

        var copies = CopiedTypes.Replace(context);
        foreach (var pkg in context.Pkgs)
        {
            _pkg = pkg;
            foreach (var f in pkg.Files)
            {
                DeclareTypes(pkg, f.Hir.Body);
            }
        }

        foreach (var copy in copies) ResolveImportsPass.CopySymbolType(copy.Source, copy.Original, copy.Target, copy.Name);
        ResolveImportsPass.PropagateImportTypes(context);

        foreach (var pkg in context.Pkgs)
        {
            _pkg = pkg;
            foreach (var file in pkg.Files) ResolveBounds(pkg.Types, file.Hir.Body);
        }

        foreach (var pkg in context.Pkgs)
        {
            _pkg = pkg;
            foreach (var f in pkg.Files)
            {
                // A file pulled in from another module is bound into a scope of its own under the
                // package root, so its top-level declarations - and the imported names they refer
                // to - are not visible from the root itself.
                _currentScope = f.BindingScopeOverride ?? pkg.Root;
                foreach (var statement in f.Hir.Body) ResolveStmtTypes(pkg.Types, statement);

                if (f.Hir.Return != null)
                {
                    ResolveStmtTypes(pkg.Types, f.Hir.Return);
                }
            }
        }

        foreach (var type in _typesByName.Values.Where(types => types.Count > 1).SelectMany(types => types).Where(_sourceTypes.Contains)) type.SharesName = true;
        return true;
    }

    /// <summary>
    /// Gives a class, interface or enum the names generated code knows it by. A declaration only
    /// shares its name when the library it describes was built that way.
    /// </summary>
    private void NameType(PackageContext pkg, Type type, Decl declaration, NameRef name, List<Annotation> annotations, bool isDeclared)
    {
        var describesLua = isDeclared && Annotations.BuiltinAnnotations.ExtractCompiled(annotations) == null;
        type.ReflectionId = ReflectionIdOf(pkg, declaration, name, annotations);
        type.RuntimeName = describesLua ? name.Name : type.ReflectionId;
        type.DeclaredAt ??= name;
        type.SharesName = isDeclared && Annotations.BuiltinAnnotations.IsCompiledWith(annotations, Annotations.BuiltinAnnotations.Qualified);
        if (!isDeclared) _sourceTypes.Add(type);
        if (!_typesByName.TryGetValue(name.Name, out var types)) _typesByName[name.Name] = types = [];
        types.Add(type);
    }

    private ScopeID ScopeOfDecl(NodeID id)
    {
        return _pkg.Scopes.EnclosingScope(id, out var s) ? s : _pkg.Root;
    }

    /// <summary>
    /// The reflection namespace for a package: the module path of its file, so same-named types in
    /// different files get distinct ids. See <see cref="ReflectionRegistry.Namespace"/>. The
    /// declarations of a library compiled by Nebra carry the namespace its own build used.
    /// </summary>
    private string ReflectNamespace(PackageContext pkg, Decl declaration, NameRef declared, List<Annotation> annotations)
    {
        if (Annotations.BuiltinAnnotations.ExtractCompiled(annotations) is { } compiled) return compiled;

        return _declaringModule.TryGetValue(declaration.ID, out var module)
            ? module
            : ReflectionRegistry.Namespace(_ctx, declared.Span.File, pkg.IsLibrary && PreparsedFile.IsDeclarationPath(declared.Span.File));
    }

    /// <summary>
    /// What keeps a type apart from one of the same name declared elsewhere: the file of a type
    /// written in source, with the place in it for a type of a block or function, and the module of
    /// one in a <c>declare module</c>. A type declared for everyone is known by its name alone.
    /// </summary>
    private string? OriginOf(Decl declaration, NameRef name, bool isDeclared)
    {
        if (isDeclared) return _declaringModule.GetValueOrDefault(declaration.ID);
        return _depth == 0 ? name.Span.File : $"{name.Span.File}:{name.Span.StartLn}:{name.Span.StartCol}";
    }

    /// <summary>
    /// The id reflection knows a type by. One of a block or function carries its place, as a file may
    /// declare several of its name.
    /// </summary>
    private string ReflectionIdOf(PackageContext pkg, Decl declaration, NameRef name, List<Annotation> annotations)
    {
        var id = $"{ReflectNamespace(pkg, declaration, name, annotations)}::{name.Name}";
        return _depth == 0 ? id : ReflectionRegistry.IdInBlock(id, name);
    }

    /// <summary>
    /// Creates the types of the enums, classes and interfaces a block declares, so its statements
    /// can name them regardless of the order they are written in.
    /// </summary>
    private void DeclareTypes(PackageContext pkg, List<Stmt> stmts)
    {
        DeclareEnumTypes(pkg, stmts);
        DeclareClassAndInterfaceTypes(pkg, stmts);
    }

    private void DeclareEnumTypes(PackageContext pkg, List<Stmt> stmts)
    {
        foreach (var stmt in stmts)
        {
            switch (stmt)
            {
                case EnumDecl enumDecl:
                    DeclareEnumType(pkg, enumDecl);
                    break;
                case ExportStmt { Declaration: EnumDecl exported }:
                    DeclareEnumType(pkg, exported);
                    break;
                case DeclareModuleDecl module:
                    foreach (var member in module.Members.OfType<EnumDecl>()) DeclareEnumType(pkg, member);
                    break;
            }
        }
    }

    private void DeclareClassAndInterfaceTypes(PackageContext pkg, List<Stmt> stmts)
    {
        foreach (var stmt in stmts)
        {
            switch (stmt)
            {
                case ClassDecl cd:
                    DeclareClassType(pkg, cd);
                    break;
                case InterfaceDecl id:
                    DeclareInterfaceType(pkg, id);
                    break;
                case ExportStmt es:
                    if (es.Declaration is ClassDecl cd2) DeclareClassType(pkg, cd2);
                    else if (es.Declaration is InterfaceDecl id2) DeclareInterfaceType(pkg, id2);
                    break;
                case DeclareModuleDecl dmd:
                    foreach (var member in dmd.Members)
                    {
                        if (member is ClassDecl cd3) DeclareClassType(pkg, cd3);
                        else if (member is InterfaceDecl id3) DeclareInterfaceType(pkg, id3);
                    }
                    break;
            }
        }
    }

    /// <summary>The type of a written function type, carrying the parameter names written in it.</summary>
    private static FunctionType FunctionTypeOf(FunctionTypeRef written, List<IR.Type> paramTypes, IR.Type returnType)
    {
        var rest = paramTypes.LastOrDefault() as VariadicType;
        var parameters = paramTypes.Take(rest != null ? paramTypes.Count - 1 : paramTypes.Count)
            .Select((type, index) => Tuple.Create(written.ParamNames.ElementAtOrDefault(index) ?? $"arg{index}", type));
        return new FunctionType(parameters, returnType, rest != null, rest?.ElementType.Kind == TypeKind.PrimitiveAny ? null : rest?.ElementType);
    }

    private void DeclareClassType(PackageContext pkg, ClassDecl decl)
    {
        if (decl.Name.Sym == SymID.Invalid) return;
        if (!pkg.Syms.GetByID(decl.Name.Sym, out var sym)) return;
        if (sym.Type != TypID.Invalid) return;

        var origin = OriginOf(decl, decl.Name, decl.IsDeclare);
        var classType = pkg.Types.ClassOf(decl.Name.Name, isAbstract: decl.IsAbstract, origin: origin);
        classType.IsSealed = decl.IsSealed;
        classType.HasLocalConstructor = decl.Constructors.Count > 0 && decl.Constructors.All(constructor => constructor.IsLocal);
        var isRepeated = classType.DeclaredAt != null;
        NameType(pkg, classType, decl, decl.Name, decl.Annotations, decl.IsDeclare);
        pkg.Syms.SetType(decl.Name.Sym, classType.ID);
        MaterializeTypeParams(pkg, decl.TypeParams, $"class:{decl.Name.Name}@{origin}", isRepeated ? [.. classType.TypeParams] : classType.TypeParams, ScopeOfDecl(decl.ID));
    }

    private void DeclareInterfaceType(PackageContext pkg, InterfaceDecl decl)
    {
        if (decl.Name.Sym == SymID.Invalid) return;
        if (!pkg.Syms.GetByID(decl.Name.Sym, out var sym)) return;
        if (sym.Type != TypID.Invalid)
        {
            if (sym.DeclaringNode != decl.ID && pkg.Types.GetByID(sym.Type, out var extended) && extended is InterfaceType other) AddToInterface(pkg, decl, other);
            return;
        }

        var origin = OriginOf(decl, decl.Name, decl.IsDeclare);
        if (decl.IsIntrinsic) CheckIntrinsicType(decl);
        var interfaceType = pkg.Types.InterfaceOf(decl.Name.Name, isIntrinsic: decl.IsIntrinsic, origin: origin);
        interfaceType.IsContract = decl.IsContract;
        var isRepeated = interfaceType.DeclaredAt != null;
        NameType(pkg, interfaceType, decl, decl.Name, decl.Annotations, decl.IsDeclare);
        pkg.Syms.SetType(decl.Name.Sym, interfaceType.ID);
        MaterializeTypeParams(pkg, decl.TypeParams, $"iface:{decl.Name.Name}@{origin}", isRepeated ? [.. interfaceType.TypeParams] : interfaceType.TypeParams, ScopeOfDecl(decl.ID));
    }

    /// <summary>
    /// Lets <paramref name="declaration"/>, which adds members to the interface <paramref name="extended"/>, name the
    /// type parameters of that one. The first of its own stands for the first there, whatever they are called.
    /// </summary>
    private void AddToInterface(PackageContext pkg, InterfaceDecl declaration, InterfaceType extended)
    {
        MaterializeTypeParams(pkg, declaration.TypeParams, $"iface:{extended.Name}@{extended.Origin}", extended.TypeParams, ScopeOfDecl(declaration.ID));
        if (declaration.TypeParams.Count > 0 && declaration.TypeParams.Count != extended.TypeParams.Count)
            _ctx.Diag.Report(declaration.Name.Span, DiagnosticCode.ErrTypeParamArityMismatch, extended.Name, extended.TypeParams.Count, declaration.TypeParams.Count);
    }

    /// <summary>
    /// Resolves the types of a method's signature and body in the method's own scope, where its
    /// type parameters are declared, so <c>function first&lt;T&gt;(items: T[]): T</c> can name them.
    /// </summary>
    private void ResolveMethodTypes(TypeTable tt, string ownerKey, List<TypeParamDef> typeParams, List<Parameter> parameters,
        TypeRef? returnType, List<Stmt>? body, ReturnStmt? returnStmt)
    {
        var prev = _currentScope;
        var anchor = parameters.Count > 0 ? parameters[0].ID : returnType?.ID;
        if (anchor is { } node && _pkg.Scopes.EnclosingScope(node, out var methodScope))
            _currentScope = methodScope;

        MaterializeFunctionTypeParams(_pkg, typeParams, $"{ownerKey}@{anchor}", _currentScope);
        ResolveTypeParamBounds(tt, typeParams);

        ResolveParameterTypes(tt, parameters);
        if (returnType != null) ResolveTypeRef(tt, returnType);
        if (body != null) ResolveStmtListTypes(tt, body, returnStmt);
        _currentScope = prev;
    }

    private void ResolveParameterTypes(TypeTable tt, List<Parameter> parameters)
    {
        foreach (var parameter in parameters)
        {
            if (parameter.TypeAnnotation != null) ResolveTypeRef(tt, parameter.TypeAnnotation);
            if (parameter.DefaultValue != null) ResolveExprTypes(tt, parameter.DefaultValue);
        }
    }

    /// <summary>
    /// Resolves the <c>extends</c> and <c>implements</c> bounds of a function's or method's type
    /// parameters and records them on the parameters' types.
    /// </summary>
    private void ResolveTypeParamBounds(TypeTable tt, List<TypeParamDef> typeParams)
    {
        foreach (var typeParam in typeParams)
        {
            if (typeParam.ExtendsBound != null) ResolveTypeRef(tt, typeParam.ExtendsBound);
            foreach (var bound in typeParam.ImplementsBounds) ResolveTypeRef(tt, bound);
        }
        PopulateTypeParamBounds(tt, typeParams);
    }

    /// <summary>
    /// Resolves the bounds of the type parameters of every class and interface among
    /// <paramref name="statements"/>, before a type naming one of them is resolved.
    /// </summary>
    private void ResolveBounds(TypeTable tt, IEnumerable<Stmt> statements)
    {
        var enclosing = _currentScope;
        foreach (var statement in statements)
        {
            var declaration = statement is ExportStmt export ? export.Declaration : statement;
            if (declaration is DeclareModuleDecl module) ResolveBounds(tt, module.Members);

            var typeParams = (declaration as ClassDecl)?.TypeParams ?? (declaration as InterfaceDecl)?.TypeParams ?? [];
            if (typeParams.Count == 0) continue;

            _currentScope = ScopeOfDecl(declaration.ID);
            ResolveTypeParamBounds(tt, typeParams);
        }

        _currentScope = enclosing;
    }

    /// <summary>
    /// Tells the interfaces a type parameter implements from the type parameters behind it, which
    /// read alike in <c>&lt;T implements Named, U&gt;</c>: from the first name on that is no known
    /// type, what is listed are further type parameters.
    /// </summary>
    private void SeparateTypeParams(PackageContext pkg, List<TypeParamDef> defs, ScopeID scope)
    {
        for (var index = 0; index < defs.Count; index++)
        {
            var bounds = defs[index].ImplementsBounds;
            var known = bounds.TakeWhile((bound, position) => position == 0 || bound is not NamedTypeRef named || LookupTypeName(scope, named.Name.Name, out _)).Count();
            if (known == bounds.Count || !bounds.Skip(known).All(bound => bound is NamedTypeRef)) continue;

            var further = bounds.Skip(known).Cast<NamedTypeRef>().ToList();
            bounds.RemoveRange(known, further.Count);
            foreach (var name in further.Select(bound => bound.Name))
            {
                if (defs.Exists(def => def.Name.Name == name.Name)) _ctx.Diag.Report(name.Span, DiagnosticCode.ErrDuplicateTypeParam, name.Name);
            }

            defs.InsertRange(index + 1, further.Select(bound => DeclareTypeParam(pkg, bound, scope)));
            index += further.Count;
        }
    }

    private static TypeParamDef DeclareTypeParam(PackageContext pkg, NamedTypeRef written, ScopeID scope)
    {
        var name = written.Name;
        name.Sym = pkg.Syms.NewSymbol(SymbolKind.TypeParam, name.Name, scope, TypID.Invalid, written.ID, SymbolFlags.None);
        pkg.Scopes.DeclareSymbol(scope, name.Name, name.Sym, pkg.Syms, name.Span);
        return new TypeParamDef(written.ID, written.Span, name, null, []);
    }

    private void MaterializeFunctionTypeParams(PackageContext pkg, List<TypeParamDef> defs, string ownerKey, ScopeID declScope)
    {
        var sink = new List<TypeParameterType>();
        MaterializeTypeParams(pkg, defs, ownerKey, sink, declScope);
        foreach (var typeParameter in sink) typeParameter.BelongsToFunction = true;
    }

    /// <summary>
    /// Creates the types of the type parameters <paramref name="defs"/> and adds them to <paramref name="sink"/>. If those of
    /// a type declared more than once are in there already, each stands for the one at its position.
    /// </summary>
    private void MaterializeTypeParams(PackageContext pkg, List<TypeParamDef> defs, string ownerKey, List<TypeParameterType> sink, ScopeID declScope)
    {
        SeparateTypeParams(pkg, defs, declScope);
        var declared = sink.ToList();
        for (var i = 0; i < defs.Count; i++)
        {
            var def = defs[i];
            var tp = declared.ElementAtOrDefault(i) ?? pkg.Types.TypeParamOf(def.Name.Name, ownerKey, i);
            def.ResolvedType = tp.ID;
            if (declared.Count == 0) sink.Add(tp);

            if (declScope != ScopeID.Invalid
                && pkg.Scopes.LookupOnlyCurrent(declScope, def.Name.Name, out var tpSymId)
                && pkg.Syms.GetByID(tpSymId, out var tpSym)
                && tpSym.Type == TypID.Invalid)
            {
                pkg.Syms.SetType(tpSymId, tp.ID);
            }
        }
    }

    /// <summary>
    /// After type-param bounds (<c>extends</c> / <c>implements</c>) have had their
    /// <see cref="TypeRef.ResolvedType"/> filled in, copy those resolved IDs onto
    /// the corresponding <see cref="TypeParameterType"/> so later passes can read
    /// the bounds from the type universe (used for assignability and the
    /// generic-constraint validator).
    /// </summary>
    private void PopulateTypeParamBounds(TypeTable tt, List<TypeParamDef> defs)
    {
        foreach (var def in defs)
        {
            if (def.ResolvedType == TypID.Invalid) continue;
            if (!tt.GetByID(def.ResolvedType, out var t) || t is not TypeParameterType tpType) continue;

            if (def.ExtendsBound != null && def.ExtendsBound.ResolvedType != TypID.Invalid && !IsOwnBound(tt, tpType, def.ExtendsBound))
                tpType.ExtendsBound = def.ExtendsBound.ResolvedType;

            foreach (var ib in def.ImplementsBounds)
            {
                if (ib.ResolvedType == TypID.Invalid || IsOwnBound(tt, tpType, ib)) continue;
                if (!tpType.ImplementsBounds.Contains(ib.ResolvedType))
                    tpType.ImplementsBounds.Add(ib.ResolvedType);
            }
        }
    }

    /// <summary>The bounds that lead back to their own type parameter and are reported already, since those of a class are resolved twice.</summary>
    private readonly HashSet<TypeRef> _cyclicBounds = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Whether <paramref name="bound"/> leads back to <paramref name="typeParameter"/>, as in
    /// <c>&lt;T extends U, U implements T&gt;</c>, which is reported: it says nothing about either.
    /// </summary>
    private bool IsOwnBound(TypeTable tt, TypeParameterType typeParameter, TypeRef bound)
    {
        if (!LeadsBack(bound.ResolvedType)) return false;

        if (_cyclicBounds.Add(bound) && bound is not GenericTypeRef) _ctx.Diag.Report(bound.Span, DiagnosticCode.ErrCyclicBound, typeParameter.Name);
        return true;

        bool LeadsBack(TypID id) => tt.GetByID(id, out var type) && type switch
        {
            TypeParameterType next => next == typeParameter || next.ImplementsBounds.Prepend(next.ExtendsBound ?? TypID.Invalid).Any(LeadsBack),
            UnionType union => union.Types.Any(member => LeadsBack(member.ID)),
            _ => false,
        };
    }

    private void DeclareEnumType(PackageContext pkg, EnumDecl decl)
    {
        if (decl.Name.Sym == SymID.Invalid) return;
        if (!pkg.Syms.GetByID(decl.Name.Sym, out var sym)) return;
        if (sym.Type != TypID.Invalid) return;

        var members = EnumMembers(decl);
        var hasText = members.Any(member => member.Value is string);
        var hasNumbers = members.Any(member => member.Value is not (string or null));
        pkg.Types.GetByID(pkg.Types.UnionOf([pkg.Types.PrimNumber, pkg.Types.PrimString]), out var either);
        var baseType = !hasText ? pkg.Types.PrimNumber : hasNumbers ? either : pkg.Types.PrimString;
        var enumType = pkg.Types.EnumOf(decl.Name.Name, members, baseType, OriginOf(decl, decl.Name, decl.IsDeclare));
        NameType(pkg, enumType, decl, decl.Name, decl.Annotations, decl.IsDeclare);
        enumType.IsDeclared = decl.IsDeclare && members.Any(member => member.Value == null);
        pkg.Syms.SetType(decl.Name.Sym, enumType.ID);
    }

    /// <summary>
    /// The members of an enum with their values: the constant written for one, else the number
    /// after the one before it. A declaration does not know the values it leaves out.
    /// </summary>
    private List<EnumType.Member> EnumMembers(EnumDecl declaration)
    {
        var folder = new ConstantFolder(LuaFeatureSet.For(_ctx.Config.Target), LuaGenerator.ConcatOperator(_ctx.Config));
        var one = new NumberLiteralExpr(NodeID.Invalid, declaration.Span, "1", NumberKind.Int);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var members = new List<EnumType.Member>();
        Expr? next = new NumberLiteralExpr(NodeID.Invalid, declaration.Span, "0", NumberKind.Int);
        var isValueKnown = true;
        foreach (var member in declaration.Members)
        {
            var name = member.Name.Name;
            if (!names.Add(name)) _ctx.Diag.Report(member.Name.Span, DiagnosticCode.ErrDuplicateMember, name, $"'{declaration.Name.Name}'");

            object? value = null;
            if (member.Value != null || !declaration.IsDeclare)
            {
                if ((member.Value ?? next) is { } written && folder.TryFold(written, out var constant) && constant.Value is long or double or string)
                {
                    value = constant.Value;
                    next = value is string ? null : new BinaryExpr(NodeID.Invalid, declaration.Span, BinaryOp.Add, written, one);
                }
                else
                {
                    if (member.Value != null) ReportEnumValue(name, member.Value);
                    else if (isValueKnown) _ctx.Diag.Report(member.Name.Span, DiagnosticCode.ErrEnumValueMissing, name);
                    next = null;
                }

                isValueKnown = value != null;
            }

            members.Add(new EnumType.Member(name, value));
        }

        return members;
    }

    /// <summary>
    /// Reports the value of the enum member <paramref name="name"/>, which is not known while
    /// compiling: an operator the target does not have, or something that is no constant at all.
    /// </summary>
    private void ReportEnumValue(string name, Expr value)
    {
        var target = _ctx.Config.Target;
        var operation = LuaFeatureSet.For(target).BitwiseStyle == BitwiseStyle.None ? BitwiseOperationIn(value) : null;
        if (operation == null) _ctx.Diag.Report(value.Span, DiagnosticCode.ErrEnumValueNotConstant, name);
        else _ctx.Diag.Report(operation.Span, DiagnosticCode.ErrBitwiseUnsupported, LuaVersionConverter.NameOf(target));
    }

    private static Expr? BitwiseOperationIn(Expr expression) => expression switch
    {
        BinaryExpr { Op: BinaryOp.BitwiseAnd or BinaryOp.BitwiseOr or BinaryOp.BitwiseXor or BinaryOp.LShift or BinaryOp.RShift } => expression,
        UnaryExpr { Op: UnaryOp.BitwiseNot } => expression,
        BinaryExpr binary => BitwiseOperationIn(binary.Left) ?? BitwiseOperationIn(binary.Right),
        UnaryExpr unary => BitwiseOperationIn(unary.Operand),
        ParenExpr paren => BitwiseOperationIn(paren.Inner),
        _ => null,
    };

    /// <summary>
    /// Resolves the types named in a block or the body of a function, where the types it declares
    /// itself are known, and in <paramref name="tail"/>, which is written in the same scope: a
    /// final <c>return</c> or the condition of a <c>repeat</c> loop.
    /// </summary>
    private void ResolveStmtListTypes(TypeTable tt, List<Stmt> stmts, Node? tail = null)
    {
        var enclosing = _currentScope;
        var scope = _pkg.Scopes.ScopeOf(stmts);
        if (scope != ScopeID.Invalid) _currentScope = scope;
        _depth++;

        DeclareTypes(_pkg, stmts);
        ResolveBounds(tt, stmts);
        foreach (var stmt in stmts) ResolveStmtTypes(tt, stmt);
        if (tail is Stmt statement) ResolveStmtTypes(tt, statement);
        else if (tail is Expr expression) ResolveExprTypes(tt, expression);

        _depth--;
        _currentScope = enclosing;
    }
    
    private void ResolveStmtTypes(TypeTable tt, Stmt stmt)
    {
        if (stmt == null) return;
        switch (stmt)
        {
            case Decl decl:
                ResolveDeclTypes(tt, decl);
                break;
            case AssignStmt assignStmt:
                foreach (var target in assignStmt.Targets)
                {
                    ResolveExprTypes(tt, target);
                }

                foreach (var value in assignStmt.Values)
                {
                    ResolveExprTypes(tt, value);
                }
                break;
            case ExprStmt exprStmt:
                ResolveExprTypes(tt, exprStmt.Expression);
                break;
            case LabelStmt:
            case BreakStmt:
            case ContinueStmt:
            case GotoStmt:
                break;
            case DoBlockStmt doBlockStmt:
                ResolveStmtListTypes(tt, doBlockStmt.Body);
                break;
            case TryStmt tryStmt:
                foreach (var block in tryStmt.Blocks) ResolveStmtListTypes(tt, block);
                break;
            case WhileStmt whileStmt:
                ResolveExprTypes(tt, whileStmt.Condition);
                ResolveStmtListTypes(tt, whileStmt.Body);
                break;
            case RepeatStmt repeatStmt:
                ResolveStmtListTypes(tt, repeatStmt.Body, repeatStmt.Condition);
                break;
            case IfStmt ifStmt:
                ResolveExprTypes(tt, ifStmt.Condition);
                ResolveStmtListTypes(tt, ifStmt.Body);
                foreach (var elseIf in ifStmt.ElseIfs)
                {
                    ResolveExprTypes(tt, elseIf.Condition);
                    ResolveStmtListTypes(tt, elseIf.Body);
                }
                
                if (ifStmt.ElseBody != null)
                {
                    ResolveStmtListTypes(tt, ifStmt.ElseBody);
                }
                
                break;
            case NumericForStmt numericForStmt:
                ResolveExprTypes(tt, numericForStmt.Start);
                ResolveExprTypes(tt, numericForStmt.Limit);
                if (numericForStmt.Step != null)
                {
                    ResolveExprTypes(tt, numericForStmt.Step);
                }
                ResolveStmtListTypes(tt, numericForStmt.Body);
                break;
            case GenericForStmt genericForStmt:
                foreach (var iterator in genericForStmt.Iterators)
                {
                    ResolveExprTypes(tt, iterator);
                }
                ResolveStmtListTypes(tt, genericForStmt.Body);
                break;
            case ReturnStmt returnStmt:
                foreach (var value in returnStmt.Values)
                {
                    ResolveExprTypes(tt, value);
                }
                break;
            case ImportStmt:
                break;
            case ExportStmt exportStmt:
                ResolveDeclTypes(tt, exportStmt.Declaration);
                break;
            case MatchStmt matchStmt:
                ResolveExprTypes(tt, matchStmt.Scrutinee);
                foreach (var arm in matchStmt.Arms)
                {
                    if (arm.Pattern.ValueExpr != null) ResolveExprTypes(tt, arm.Pattern.ValueExpr);
                    if (arm.Pattern.TypeRef != null) ResolveTestedType(tt, arm.Pattern.TypeRef);
                    if (arm.Guard != null) ResolveExprTypes(tt, arm.Guard);
                    ResolveStmtListTypes(tt, arm.Body);
                }
                break;
            case DeferStmt ds:
                if (ds.Call != null) ResolveExprTypes(tt, ds.Call);
                if (ds.Block != null) ResolveStmtListTypes(tt, ds.Block);
                break;
            case GuardStmt gs:
                ResolveExprTypes(tt, gs.Condition);
                if (gs.ElseExpr != null) ResolveExprTypes(tt, gs.ElseExpr);
                break;
            default:
                throw new InvalidOperationException($"Unknown statement kind: {stmt.GetType().Name}");
        }
    }

    private void ResolveDeclTypes(TypeTable tt, Decl decl)
    {
        switch (decl)
        {
            case FunctionDecl functionDecl:
            {
                var prev = _currentScope;
                _currentScope = ScopeOfDecl(functionDecl.ID);
                MaterializeFunctionTypeParams(_pkg, functionDecl.TypeParams,
                    $"fn:{string.Join(".", functionDecl.NamePath.Select(n => n.Name))}@{functionDecl.ID}", _currentScope);
                ResolveTypeParamBounds(tt, functionDecl.TypeParams);
                ResolveParameterTypes(tt, functionDecl.Parameters);

                if (functionDecl.ReturnType != null)
                {
                    ResolveTypeRef(tt, functionDecl.ReturnType);
                }

                ResolveStmtListTypes(tt, functionDecl.Body, functionDecl.ReturnStmt);
                _currentScope = prev;
                break;
            }
            case LocalFunctionDecl localFunctionDecl:
            {
                var prev = _currentScope;
                _currentScope = ScopeOfDecl(localFunctionDecl.ID);
                MaterializeFunctionTypeParams(_pkg, localFunctionDecl.TypeParams,
                    $"lfn:{localFunctionDecl.Name.Name}@{localFunctionDecl.ID}", _currentScope);
                ResolveTypeParamBounds(tt, localFunctionDecl.TypeParams);
                ResolveParameterTypes(tt, localFunctionDecl.Parameters);

                if (localFunctionDecl.ReturnType != null)
                {
                    ResolveTypeRef(tt, localFunctionDecl.ReturnType);
                }

                ResolveStmtListTypes(tt, localFunctionDecl.Body, localFunctionDecl.ReturnStmt);
                _currentScope = prev;
                break;
            }
            case LocalDecl localDecl:
                foreach (var variable in localDecl.Variables)
                {
                    if (variable.TypeAnnotation != null)
                    {
                        ResolveTypeRef(tt, variable.TypeAnnotation);
                    }
                }
                
                foreach (var value in localDecl.Values)
                {
                    ResolveExprTypes(tt, value);
                }
                
                break;
            case DeclareFunctionDecl declareFunctionDecl:
            {
                var prev = _currentScope;
                _currentScope = ScopeOfDecl(declareFunctionDecl.ID);
                MaterializeFunctionTypeParams(_pkg, declareFunctionDecl.TypeParams,
                    $"dfn:{string.Join(".", declareFunctionDecl.NamePath.Select(n => n.Name))}@{declareFunctionDecl.ID}", _currentScope);
                ResolveTypeParamBounds(tt, declareFunctionDecl.TypeParams);
                ResolveParameterTypes(tt, declareFunctionDecl.Parameters);

                if (declareFunctionDecl.ReturnType != null)
                {
                    ResolveTypeRef(tt, declareFunctionDecl.ReturnType);
                }
                _currentScope = prev;
                break;
            }
            case DeclareVariableDecl declareVariableDecl:
                ResolveTypeRef(tt, declareVariableDecl.TypeAnnotation);
                break;
            case DeclareModuleDecl declareModuleDecl:
            {
                var prev = _currentScope;
                _currentScope = ScopeOfDecl(declareModuleDecl.ID);
                foreach (var member in declareModuleDecl.Members)
                {
                    ResolveDeclTypes(tt, member);
                }

                _currentScope = prev;
                break;
            }
            case EnumDecl enumDecl:
                if (enumDecl.IsDeclare)
                {
                    DeclareEnumType(_pkg, enumDecl);
                }
                foreach (var member in enumDecl.Members)
                {
                    if (member.TypeAnnotation != null)
                    {
                        ResolveTypeRef(tt, member.TypeAnnotation);
                    }
                }
                break;
            case ClassDecl classDecl:
            {
                var prev = _currentScope;
                _currentScope = ScopeOfDecl(classDecl.ID);
                ResolveTypeArgs(tt, classDecl.BaseClassTypeArgs);
                foreach (var interfaceArgs in classDecl.InterfaceTypeArgs) ResolveTypeArgs(tt, interfaceArgs);
                foreach (var field in classDecl.Fields)
                {
                    if (field.TypeAnnotation != null) ResolveTypeRef(tt, field.TypeAnnotation);
                    if (field.DefaultValue != null) ResolveExprTypes(tt, field.DefaultValue);
                }
                foreach (var method in classDecl.Methods)
                {
                    ResolveMethodTypes(tt, $"method:{classDecl.Name.Name}.{method.Name.Name}", method.TypeParams,
                        method.Parameters, method.ReturnType, method.Body, method.ReturnStmt);
                }
                foreach (var classConstructor in classDecl.Constructors)
                {
                    ResolveMethodTypes(tt, $"constructor:{classDecl.Name.Name}", classConstructor.TypeParams,
                        classConstructor.Parameters, null, classConstructor.Body, classConstructor.ReturnStmt);
                }
                foreach (var accessor in classDecl.Accessors)
                {
                    ResolveMethodTypes(tt, $"accessor:{classDecl.Name.Name}.{accessor.Name.Name}", accessor.TypeParams,
                        accessor.Parameters, accessor.ReturnType, accessor.Body, accessor.ReturnStmt);
                }
                _currentScope = prev;
                break;
            }
            case InterfaceDecl interfaceDecl:
            {
                var prev = _currentScope;
                _currentScope = ScopeOfDecl(interfaceDecl.ID);
                foreach (var baseArgs in interfaceDecl.BaseInterfaceTypeArgs) ResolveTypeArgs(tt, baseArgs);
                foreach (var field in interfaceDecl.Fields)
                {
                    ResolveTypeRef(tt, field.TypeAnnotation);
                }
                foreach (var method in interfaceDecl.Methods)
                {
                    ResolveMethodTypes(tt, $"method:{interfaceDecl.Name.Name}.{method.Name.Name}", method.TypeParams,
                        method.Parameters, method.ReturnType, method.Body, method.ReturnStmt);
                }
                _currentScope = prev;
                break;
            }
            case ExtendDecl extendDecl:
            {
                var prev = _currentScope;
                _currentScope = ScopeOfDecl(extendDecl.ID);
                // TargetType is null when the `extend <target>` head failed to parse; the method
                // bodies below are still resolved so the user gets full diagnostics, not a crash.
                if (extendDecl.TargetType != null) ResolveTypeRef(tt, extendDecl.TargetType);
                foreach (var method in extendDecl.Methods)
                {
                    ResolveMethodTypes(tt, $"extension:{method.Name.Name}", method.TypeParams,
                        method.Parameters, method.ReturnType, method.Body, method.ReturnStmt);
                }
                _currentScope = prev;
                break;
            }
            default:
                throw new InvalidOperationException($"Unknown declaration kind: {decl.GetType().Name}");
        }
    }

    private void ResolveExprTypes(TypeTable tt, Expr expr)
    {
        if (expr == null) return;
        switch (expr)
        {
            case MissingExpr:
            case NilLiteralExpr:
            case BoolLiteralExpr:
            case NumberLiteralExpr:
            case StringLiteralExpr:
            case VarargExpr:
                break;
            case FunctionDefExpr function:
            {
                var prev = _currentScope;
                _currentScope = _pkg.Scopes.ScopeOf(function.Body);
                MaterializeFunctionTypeParams(_pkg, function.TypeParams, $"function@{function.ID}", _currentScope);
                ResolveTypeParamBounds(tt, function.TypeParams);
                ResolveParameterTypes(tt, function.Parameters);
                if (function.ReturnType != null) ResolveTypeRef(tt, function.ReturnType);
                ResolveStmtListTypes(tt, function.Body, function.ReturnStmt);
                _currentScope = prev;
                break;
            }
            case BinaryExpr binaryExpr:
                ResolveExprTypes(tt, binaryExpr.Left);
                ResolveExprTypes(tt, binaryExpr.Right);
                break;
            case UnaryExpr unaryExpr:
                ResolveExprTypes(tt, unaryExpr.Operand);
                break;
            case NameExpr:
                break;
            case ParenExpr parenExpr:
                ResolveExprTypes(tt, parenExpr.Inner);
                break;
            case DotAccessExpr dotAccessExpr:
                ResolveExprTypes(tt, dotAccessExpr.Object);
                break;
            case IndexAccessExpr indexAccessExpr:
                ResolveExprTypes(tt, indexAccessExpr.Object);
                ResolveExprTypes(tt, indexAccessExpr.Index);
                break;
            case FunctionCallExpr functionCallExpr:
                ResolveExprTypes(tt, functionCallExpr.Callee);
                
                foreach (var arg in functionCallExpr.Arguments)
                {
                    ResolveExprTypes(tt, arg);
                }
                
                break;
            case MethodCallExpr methodCallExpr:
                ResolveExprTypes(tt, methodCallExpr.Object);
                
                foreach (var arg in methodCallExpr.Arguments)
                {
                    ResolveExprTypes(tt, arg);
                }
                
                break;
            case InterpolatedStringExpr interpolatedStringExpr:
                foreach (var part in interpolatedStringExpr.Parts)
                {
                    if (part is InterpExprPart exprPart)
                    {
                        ResolveExprTypes(tt, exprPart.Expression);
                    }
                }
                break;
            case NonNilAssertExpr nonNilAssert:
                ResolveExprTypes(tt, nonNilAssert.Inner);
                break;
            case IncDecExpr incDec:
                ResolveExprTypes(tt, incDec.Target);
                break;
            case TypeCheckExpr typeCheck:
                ResolveExprTypes(tt, typeCheck.Inner);
                ResolveTestedType(tt, typeCheck.TargetType);
                break;
            case TypeCastExpr typeCast:
                ResolveExprTypes(tt, typeCast.Inner);
                ResolveTypeRef(tt, typeCast.TargetType);
                break;
            case TypeOfExpr typeOf:
                ResolveExprTypes(tt, typeOf.Inner);
                break;
            case InstanceOfExpr instOf:
                ResolveExprTypes(tt, instOf.Inner);
                if (instOf.TargetType != null) ResolveInstanceOfTarget(tt, instOf.TargetType, instOf.ClassName);
                break;
            case TableConstructorExpr tableConstructorExpr:
                foreach (var field in tableConstructorExpr.Fields)
                {
                    if (field.Key != null)
                    {
                        ResolveExprTypes(tt, field.Key);
                    }

                    ResolveExprTypes(tt, field.Value);
                }

                break;
            case AwaitExpr awaitExpr:
                ResolveExprTypes(tt, awaitExpr.Expression);
                break;
            case NewExpr newExpr:
                foreach (var arg in newExpr.Arguments) ResolveExprTypes(tt, arg);
                break;
            case SuperCallExpr superCallExpr:
                foreach (var arg in superCallExpr.Arguments) ResolveExprTypes(tt, arg);
                break;
            case MatchExpr matchExpr:
                ResolveExprTypes(tt, matchExpr.Scrutinee);
                foreach (var arm in matchExpr.Arms)
                {
                    if (arm.Pattern.ValueExpr != null) ResolveExprTypes(tt, arm.Pattern.ValueExpr);
                    if (arm.Pattern.TypeRef != null) ResolveTestedType(tt, arm.Pattern.TypeRef);
                    if (arm.Guard != null) ResolveExprTypes(tt, arm.Guard);
                    ResolveExprTypes(tt, arm.Value);
                }
                break;
            default:
                throw new InvalidOperationException($"Unknown expression kind: {expr.GetType().Name}");
        }
    }

    /// <summary>
    /// Looks up the symbol a type name stands for. A static class member is a value, not a type,
    /// so the lookup passes over it to whatever the name means outside the class. So does a
    /// variable or function, such as the parameter <c>Vector</c> in <c>(Vector: Vector)</c>,
    /// unless no type of that name is in scope. A type an import binds comes before one declared for every file.
    /// </summary>
    private bool LookupTypeName(ScopeID scope, string name, out SymID sym)
    {
        SymID? firstValue = null;
        while (scope != ScopeID.Invalid)
        {
            foreach (var candidate in _pkg.Scopes.LookupInScope(scope, name))
            {
                if (!_pkg.Syms.GetByID(candidate, out var symbol) || symbol.Flags.HasFlag(SymbolFlags.Static)) continue;
                if (ClassReference.KindOf(symbol) is SymbolKind.Variable or SymbolKind.Function)
                {
                    firstValue ??= candidate;
                    continue;
                }

                sym = candidate;
                return true;
            }

            if (!_pkg.Scopes.ParentScope(scope, out scope)) break;
        }

        sym = firstValue ?? SymID.Invalid;
        return firstValue != null;
    }

    /// <summary>Whether <paramref name="name"/> is bound by an import that failed, which is reported there.</summary>
    private bool IsReported(SymID name) => _pkg.Syms.GetByID(name, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.Missing);

    /// <summary>
    /// Reports a generic class or interface named without its type arguments, such as <c>Box</c>
    /// for <c>Box&lt;T&gt;</c>: what its type parameters stand for would be left open.
    /// </summary>
    private void ReportMissingTypeArguments(Nebra.Diagnostics.TextSpan span, string name, Type? type)
    {
        var arity = type switch
        {
            ClassType classType => classType.TypeParams.Count,
            InterfaceType interfaceType => interfaceType.TypeParams.Count,
            _ => 0,
        };
        if (arity > 0 && !_resolvingTestedType)
            _ctx.Diag.Report(span, Nebra.Diagnostics.DiagnosticCode.ErrTypeParamArityMismatch, name, arity, 0);
    }

    /// <summary>
    /// Set while the type an <c>is</c>, an <c>instanceof</c> or a match pattern tests against is
    /// resolved. There a generic class named without type arguments asks for the class alone.
    /// </summary>
    private bool _resolvingTestedType;

    /// <summary>Resolves the class or interface an <c>instanceof</c> names, reporting a name that stands for something else.</summary>
    private void ResolveInstanceOfTarget(TypeTable tt, TypeRef target, NameRef name)
    {
        if (target is not (NamedTypeRef or GenericTypeRef)) return;

        var scope = _currentScope != ScopeID.Invalid ? _currentScope : _pkg.Root;
        var isKnown = LookupTypeName(scope, name.Name, out var found);
        var isValue = isKnown && !IsReported(found) && _pkg.Syms.GetByID(found, out var symbol) && symbol.Type == TypID.Invalid;
        if (isKnown && !isValue) ResolveTestedType(tt, target);
        else target.ResolvedType = tt.PrimAny.ID;

        if (isValue || (tt.GetByID(target.ResolvedType, out var type) && type is not (ClassType or InterfaceType) && type.Kind != TypeKind.PrimitiveAny))
            _ctx.Diag.Report(target.Span, Nebra.Diagnostics.DiagnosticCode.ErrInstanceOfNonClass, name.Name);
    }

    private void ResolveTestedType(TypeTable tt, TypeRef type)
    {
        _resolvingTestedType = true;
        try
        {
            ResolveTypeRef(tt, type);
        }
        finally
        {
            _resolvingTestedType = false;
        }
    }

    /// <summary>The utility types a generic type reference names when no declaration in scope takes the name, with their number of type arguments.</summary>
    private static readonly Dictionary<string, (UtilityKind Kind, int Arity)> UtilityTypes = new(StringComparer.Ordinal)
    {
        ["Partial"] = (UtilityKind.Partial, 1),
        ["Required"] = (UtilityKind.Required, 1),
        ["Pick"] = (UtilityKind.Pick, 2),
        ["Omit"] = (UtilityKind.Omit, 2),
    };

    /// <summary>Reports a <c>declare type</c> for a type the compiler does not build itself, or with other type parameters than it has.</summary>
    private void CheckIntrinsicType(InterfaceDecl declaration)
    {
        var name = declaration.Name.Name;
        if (!UtilityTypes.TryGetValue(name, out var utility))
            _ctx.Diag.ReportWithHelp(declaration.Name.Span, DiagnosticCode.ErrUnknownIntrinsicType,
                $"the compiler builds {string.Join(", ", UtilityTypes.Keys)}; describe a type of your own with 'declare interface {name}'", null, name);
        else if (declaration.TypeParams.Count != utility.Arity)
            _ctx.Diag.Report(declaration.Name.Span, DiagnosticCode.ErrTypeParamArityMismatch, name, utility.Arity, declaration.TypeParams.Count);
    }

    /// <summary>Whether <paramref name="symbol"/> names a type declared with <c>declare type</c>, such as the standard library's <c>Partial</c>.</summary>
    private bool IsIntrinsicType(TypeTable tt, SymID symbol)
    {
        return _pkg.Syms.GetByID(symbol, out var declared)
            && tt.GetByID(declared.Type, out var type)
            && type is InterfaceType { IsIntrinsic: true };
    }

    /// <summary>Resolves a utility type such as <c>Partial&lt;User&gt;</c> or <c>Pick&lt;User, "name"&gt;</c>.</summary>
    private Type ResolveUtilityType(TypeTable tt, GenericTypeRef reference, UtilityKind kind, int arity)
    {
        if (reference.Arguments.Count != arity)
            _ctx.Diag.Report(reference.Span, Nebra.Diagnostics.DiagnosticCode.ErrTypeParamArityMismatch, reference.Name.Name, arity, reference.Arguments.Count);

        ResolveTypeArgs(tt, reference.Arguments);
        var arguments = reference.Arguments
            .Select(argument => argument is ConcreteTypeArgRef concrete && tt.GetByID(concrete.Type.ResolvedType, out var resolved) ? resolved : tt.PrimAny)
            .ToList();
        var target = arguments.Count > 0 ? arguments[0] : tt.PrimAny;
        var keys = arity > 1 ? arguments.Count > 1 ? arguments[1] : tt.PrimAny : null;

        var result = tt.DeclareType(new UtilityType(kind, target, keys));
        reference.ResolvedType = result.ID;
        return result;
    }

    private void ResolveTypeArgs(TypeTable tt, List<TypeArgRef> arguments)
    {
        foreach (var argRef in arguments)
        {
            switch (argRef)
            {
                case ConcreteTypeArgRef cta:
                    ResolveTypeRef(tt, cta.Type);
                    break;
                case WildcardTypeArgRef wta:
                    if (wta.Bound != null) ResolveTypeRef(tt, wta.Bound);
                    break;
            }
        }
    }

    /// <summary>
    /// The instantiation <paramref name="arguments"/> make of the generic class or interface
    /// <paramref name="definition"/>, such as <c>Box&lt;number&gt;</c>. A wrong number of them leaves
    /// the definition itself, which accepts every instantiation.
    /// </summary>
    public static Type Instantiation(TypeTable tt, Type definition, List<TypeArgRef> arguments)
    {
        var typeParams = (definition as ClassType)?.TypeParams ?? (definition as InterfaceType)?.TypeParams ?? [];
        if (arguments.Count != typeParams.Count) return definition;

        var concrete = arguments.Zip(typeParams, (argument, typeParam) => TypeArgument(tt, argument, typeParam)).ToList();
        if (concrete.Any(type => type == null)) return definition;

        return definition switch
        {
            ClassType classType => tt.Instantiate(classType, concrete!),
            InterfaceType interfaceType => tt.Instantiate(interfaceType, concrete!),
            _ => definition,
        };
    }

    /// <summary>
    /// The type a type argument stands for. An instantiation fits another one whose arguments its own
    /// fit, so <c>? extends Animal</c> is <c>Animal</c>, and <c>?</c> the bound of the type parameter.
    /// </summary>
    private static Type? TypeArgument(TypeTable tt, TypeArgRef argument, TypeParameterType typeParam)
    {
        var written = argument is ConcreteTypeArgRef concrete ? concrete.Type : (argument as WildcardTypeArgRef)?.Bound;
        if (written == null) return tt.GetByID(typeParam.ExtendsBound ?? typeParam.ImplementsBounds.FirstOrDefault(TypID.Invalid), out var bound) ? bound : tt.PrimAny;
        if (!tt.GetByID(written.ResolvedType, out var type)) return null;
        return argument is WildcardTypeArgRef { Kind: WildcardKind.Super } ? tt.DeclareType(new SupertypeOf(type)) : type;
    }

    /// <summary>
    /// The type of a value that has one of the types <paramref name="alternatives"/>. Groups of results
    /// are joined position by position, so <c>(string, number)?</c> gives a <c>string?</c> and a
    /// <c>number?</c>.
    /// </summary>
    private static Type OneOf(TypeTable tt, List<Type> alternatives)
    {
        if (!alternatives.Exists(type => type is TupleType or VariadicType)) return tt.DeclareType(new UnionType(alternatives));

        var groups = alternatives.Select(type => type is TupleType group ? group.Fields.Select(field => field.Type).ToList() : [type]).ToList();
        var count = groups.Max(group => group.Count(type => type is not VariadicType));
        var fields = Enumerable.Range(0, count).Select(position => Joined(groups.Select(group => At(group, position)))).ToList();
        var rest = groups.Select(group => group.LastOrDefault()).OfType<VariadicType>().Select(variadic => variadic.ElementType).ToList();
        if (rest.Count > 0) fields.Add(tt.DeclareType(new VariadicType(Joined(rest))));
        return tt.DeclareType(new TupleType(fields.Select(type => new TupleType.Field(type))));

        Type Joined(IEnumerable<Type> types) => types.Distinct().ToList() is [var only] ? only : tt.DeclareType(new UnionType(types));

        Type At(List<Type> group, int position)
        {
            if (position < group.Count && group[position] is not VariadicType) return group[position];
            return group.LastOrDefault() is VariadicType { ElementType: var element } ? tt.DeclareType(new UnionType([element, tt.PrimNil])) : tt.PrimNil;
        }
    }

    private Type ResolveTypeRef(TypeTable tt, TypeRef tr)
    {
        // Error recovery leaves holes where a type was expected (`local t: = {`), so a reference
        // can be missing entirely. The syntax error is already reported; `any` keeps the rest of
        // the pass running over what did parse.
        if (tr == null) return tt.PrimAny;

        if (tr.ResolvedType != TypID.Invalid)
        {
            tt.GetByID(tr.ResolvedType, out var resolvedType);
            return resolvedType;
        }

        var lookupScope = _currentScope != ScopeID.Invalid ? _currentScope : _pkg.Root;

        if (tr is TypePredicateRef tpr)
        {
            // `param is Type` — resolve the narrowed-to target; the guard's runtime type is boolean.
            ResolveTypeRef(tt, tpr.TargetType);
            tr.ResolvedType = tt.PrimBool.ID;
            return tt.PrimBool;
        }

        if (tr is NamedTypeRef nrt)
        {
            if (LookupTypeName(lookupScope, nrt.Name.Name, out var symId)
                && _pkg.Syms.GetByID(symId, out var sym)
                && sym.Type != TypID.Invalid)
            {
                tt.GetByID(sym.Type, out var resolved);
                nrt.Name.Sym = symId;
                tr.ResolvedType = sym.Type;
                ReportMissingTypeArguments(tr.Span, nrt.Name.Name, resolved);
                return resolved;
            }

            if (!nrt.Name.IsMissing && !IsReported(symId)) _ctx.Diag.Report(tr.Span, Nebra.Diagnostics.DiagnosticCode.ErrUndeclaredSymbol, nrt.Name.Name);
            tr.ResolvedType = tt.PrimAny.ID;
            return tt.PrimAny;
        }

        if (tr is GenericTypeRef gtr)
        {
            var found = LookupTypeName(lookupScope, gtr.Name.Name, out var gSym);
            if (UtilityTypes.TryGetValue(gtr.Name.Name, out var utility) && (!found || IsIntrinsicType(tt, gSym)))
            {
                if (found) gtr.Name.Sym = gSym;
                return ResolveUtilityType(tt, gtr, utility.Kind, utility.Arity);
            }

            if (!found
                || !_pkg.Syms.GetByID(gSym, out var gsym)
                || gsym.Type == TypID.Invalid
                || !tt.GetByID(gsym.Type, out var gDefType))
            {
                ResolveTypeArgs(tt, gtr.Arguments);
                if (!gtr.Name.IsMissing && !IsReported(gSym)) _ctx.Diag.Report(tr.Span, Nebra.Diagnostics.DiagnosticCode.ErrUndeclaredSymbol, gtr.Name.Name);
                tr.ResolvedType = tt.PrimAny.ID;
                return tt.PrimAny;
            }

            gtr.Name.Sym = gSym;

            int expectedArity;
            switch (gDefType)
            {
                case ClassType ct: expectedArity = ct.TypeParams.Count; break;
                case InterfaceType it: expectedArity = it.TypeParams.Count; break;
                default:
                    _ctx.Diag.Report(tr.Span, Nebra.Diagnostics.DiagnosticCode.ErrNonGenericTypeArgs, gtr.Name.Name);
                    tr.ResolvedType = gDefType.ID;
                    return gDefType;
            }

            if (expectedArity == 0)
            {
                _ctx.Diag.Report(tr.Span, Nebra.Diagnostics.DiagnosticCode.ErrNonGenericTypeArgs, gtr.Name.Name);
                tr.ResolvedType = gDefType.ID;
                return gDefType;
            }

            if (gtr.Arguments.Count != expectedArity)
            {
                _ctx.Diag.Report(tr.Span, Nebra.Diagnostics.DiagnosticCode.ErrTypeParamArityMismatch,
                    gtr.Name.Name, expectedArity, gtr.Arguments.Count);
            }

            ResolveTypeArgs(tt, gtr.Arguments);

            var instance = Instantiation(tt, gDefType, gtr.Arguments);
            tr.ResolvedType = instance.ID;
            return instance;
        }

        if (tr is NullableTypeRef nt)
        {
            var inner = ResolveTypeRef(tt, nt.InnerType);
            var unionType = OneOf(tt, [inner, tt.PrimNil]);
            tr.ResolvedType = unionType.ID;
            return unionType;
        }

        Type result;
        switch (tr.Kind)
        {
            case TypeKind.PrimitiveAny:
                result = tt.PrimAny;
                if (InferTypesPass.RejectsAny(_ctx, tr.Span))
                    _ctx.Diag.Report(tr.Span, Nebra.Diagnostics.DiagnosticCode.ErrAnyNotAllowed);
                break;
            case TypeKind.PrimitiveNil:
                result = tt.PrimNil;
                break;
            case TypeKind.PrimitiveString:
                result = tt.PrimString;
                break;
            case TypeKind.PrimitiveNumber:
                result = tt.PrimNumber;
                break;
            case TypeKind.PrimitiveBool:
                result = tt.PrimBool;
                break;
            case TypeKind.PrimitiveFunction:
                result = tt.PrimFunction;
                break;
            case TypeKind.PrimitiveThread:
                result = tt.PrimThread;
                break;
            case TypeKind.PrimitiveUserdata:
                result = tt.PrimUserdata;
                break;
            case TypeKind.PrimitiveNever:
                result = tt.PrimNever;
                break;
            case TypeKind.TableArray:
            {
                var et = ResolveTypeRef(tt, ((ArrayTypeRef) tr).ElementType);
                result = tt.DeclareType(new TableArrayType(et));
                break;
            }
            case TypeKind.TableMap:
            {
                var t = (MapTypeRef) tr;
                if (t.IsTable)
                {
                    result = tt.DeclareType(new TableMapType(tt.PrimAny, tt.PrimAny));
                    break;
                }

                var kt = ResolveTypeRef(tt, t.KeyType);
                var vt = ResolveTypeRef(tt, t.ValueType);
                result = tt.DeclareType(new TableMapType(kt, vt));
                break;
            }
            case TypeKind.Tuple:
            {
                var t = (TupleTypeRef) tr;
                result = tt.DeclareType(new TupleType(t.ElementTypes.Select(et => new TupleType.Field(ResolveTypeRef(tt, et))).ToList()));
                break;
            }
            case TypeKind.Union:
            {
                var t = (UnionTypeRef) tr;
                result = OneOf(tt, t.Types.Select(ut => ResolveTypeRef(tt, ut)).ToList());
                break;
            }
            case TypeKind.Variadic:
            {
                var t = (VariadicTypeRef) tr;
                result = tt.DeclareType(new VariadicType(ResolveTypeRef(tt, t.ElementType)));
                break;
            }
            case TypeKind.Struct:
            {
                var t = (StructTypeRef) tr;
                result = tt.DeclareType(new StructType(t.Fields.Select(f => new StructType.Field(f.Name, ResolveTypeRef(tt, f.Type), f.IsMeta)).ToList()));
                break;
            }
            case TypeKind.Function:
            {
                var t = (FunctionTypeRef) tr;
                var paramTypes = t.ParamTypes.Select(pt => ResolveTypeRef(tt, pt)).ToList();
                var returnType = ResolveTypeRef(tt, t.ReturnType);
                result = tt.DeclareType(FunctionTypeOf(t, paramTypes, returnType));
                break;
            }
            case TypeKind.Literal:
                result = tt.LiteralOf(((LiteralTypeRef) tr).Value);
                break;
            case TypeKind.KeyOf:
                result = tt.DeclareType(new KeyOfType(ResolveTypeRef(tt, ((KeyOfTypeRef) tr).Target)));
                break;
            case TypeKind.IndexedAccess:
            {
                var t = (IndexedAccessTypeRef) tr;
                result = tt.DeclareType(new IndexedAccessType(ResolveTypeRef(tt, t.Target), ResolveTypeRef(tt, t.Index)));
                break;
            }
            default:
                throw new InvalidOperationException($"Unknown type kind: {tr.Kind}");
        }

        tr.ResolvedType = result.ID;
        return result;
    }
}