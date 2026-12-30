using Nebra.Compiler.Annotations;
using Nebra.Compiler.Declarations;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Type = Nebra.IR.Type;

namespace Nebra.Compiler.Passes;

public sealed partial class InferTypesPass
{
    /// <summary>The names given to the Lua functions of extension members, each with the module holding it.</summary>
    private readonly HashSet<(string Module, string Name)> _extensionNames = [];

    private static readonly Dictionary<string, string> OperatorSymbols = new(StringComparer.Ordinal)
    {
        ["__add"] = "+", ["__sub"] = "-", ["__mul"] = "*", ["__div"] = "/", ["__idiv"] = "//",
        ["__mod"] = "%", ["__pow"] = "^", ["__concat"] = "..", ["__eq"] = "==", ["__lt"] = "<",
        ["__le"] = "<=", ["__len"] = "#", ["__unm"] = "-", ["__band"] = "&", ["__bor"] = "|",
        ["__bxor"] = "~", ["__bnot"] = "~", ["__shl"] = "<<", ["__shr"] = ">>",
        ["__op_index"] = "[]", ["__op_newindex"] = "[]=", ["__op_call"] = "()",
    };

    /// <summary>The symbol an operator is written with, given the name of its metamethod.</summary>
    public static string OperatorSymbol(string metamethod) => OperatorSymbols.GetValueOrDefault(metamethod, metamethod);

    /// <summary>
    /// The key under which <see cref="CodegenPass"/> finds the extensions a file uses, so it can
    /// bind the ones its imports bring in.
    /// </summary>
    public static string UsedExtensionsKey(string filename) => "used_extensions:" + Path.GetFullPath(filename);

    /// <summary>
    /// Registers the members of an <c>extend</c> block on the type it extends, each with its
    /// signature, the name of its Lua function and where it may be used from. Runs before bodies
    /// are resolved so a use may precede its <c>extend</c> block.
    /// </summary>
    private void RegisterExtensionSignatures(PassContext pc, ExtendDecl ed, DeclareModuleDecl? module)
    {
        if (!_registeredExtendDecls.Add(ed.ID)) return;
        var target = ResolveExtendTarget(pc, ed);
        if (target == null) return;

        if (!pc.Types.ExtendedTypes.Contains(target)) pc.Types.ExtendedTypes.Add(target);
        var scope = module?.ModuleName.Name ?? pc.File?.Filename ?? "";
        foreach (var member in ed.Methods)
        {
            member.Signature = ExtensionSignature(pc, target, member);
            member.Target = target;
            member.LuaName = UniqueExtensionName(scope, ExtensionLuaName(target, member));
            member.DeclaringFile = pc.File?.Filename;
            member.DeclaringModule = module;
            member.Side = SideOf(member, ed);
            member.IsExported = ed.IsExported || module != null;
            member.IsGlobal = ed.IsDeclare && module == null && pc.File is { IsDeclarationFile: true };

            if (member.Kind != ExtensionMemberKind.Operator && HasOwnMember(pc, target, member.Kind, member.Name.Name))
                pc.Diag.Report(member.Name.Span, target is TableMapType ? DiagnosticCode.WarnGetterIsKey : DiagnosticCode.WarnShadowedExtension, member.Name.Name, TypeName(pc, target.ID));
            if (member.Kind == ExtensionMemberKind.Getter)
                ReportAccessorParameters(pc, AccessorKind.Getter, member.Name, member.Parameters);
            if (member.Kind == ExtensionMemberKind.Operator && !IsAllowedOperator(pc, target, member)) continue;

            if (!member.Name.IsMissing && target.Extensions.Any(other => IsSameExtension(other, member) && SharesScope(other, member)))
                pc.Diag.Report(member.Name.Span, DiagnosticCode.ErrDuplicateExtension, ExtensionLabel(member), TypeName(pc, target.ID));
            else
                target.Extensions.Add(member);
        }
    }

    /// <summary>The side of <paramref name="member"/>: its own, or else that of the <c>extend</c> block <paramref name="block"/>.</summary>
    private static Side SideOf(ExtensionMethodNode member, ExtendDecl block)
    {
        var own = member.Annotations.Any(annotation => annotation.Name.Name == BuiltinAnnotations.Side);
        return BuiltinAnnotations.ExtractSide(own ? member.Annotations : block.Annotations);
    }

    /// <summary>
    /// <paramref name="name"/>, or with a number behind it when another extension member of the same
    /// module has it already: the getter <c>hour</c> and the method <c>get_hour</c> read alike.
    /// </summary>
    private string UniqueExtensionName(string scope, string name)
    {
        var unique = name;
        for (var number = 2; !_extensionNames.Add((scope, unique)); number++) unique = $"{name}_{number}";
        return unique;
    }

    /// <summary>Whether two extension members of one type are the same to a use: of one name, or an operator with the same operands.</summary>
    private static bool IsSameExtension(ExtensionMethodNode first, ExtensionMethodNode second)
    {
        return first.Name.Name == second.Name.Name
            && first.Kind == ExtensionMemberKind.Operator == (second.Kind == ExtensionMemberKind.Operator)
            && (first.Kind != ExtensionMemberKind.Operator
                || OverloadSignature.Key(first.Signature!, true) == OverloadSignature.Key(second.Signature!, true));
    }

    /// <summary>
    /// Whether two extension members are declared for the same uses, by one module or both for
    /// everyone. Those of different modules may be the same, since each only counts in its own
    /// module and those importing it.
    /// </summary>
    private static bool SharesScope(ExtensionMethodNode first, ExtensionMethodNode second)
    {
        if (first.IsGlobal || second.IsGlobal) return first.IsGlobal && second.IsGlobal;
        if (first.DeclaringModule != second.DeclaringModule) return false;
        return first.DeclaringFile == null || second.DeclaringFile == null || IsSameFile(first.DeclaringFile, second.DeclaringFile);
    }

    private static string ExtensionLabel(ExtensionMethodNode member) =>
        member.Kind == ExtensionMemberKind.Operator ? "operator " + OperatorSymbol(member.Name.Name) : member.Name.Name;

    /// <summary>Reports an operator Lua or the class itself already has for the extended type.</summary>
    private bool IsAllowedOperator(PassContext pc, Type target, ExtensionMethodNode member)
    {
        var metamethod = member.Name.Name;
        if (!member.IsGlobal && member.DeclaringModule == null)
            ReportOperatorReturns(pc, metamethod, member.ReturnType, member.Signature!.ReturnType);
        var operand = member.Signature!.ParamTypes.Count > 1 ? member.Signature.ParamTypes[1] : null;
        if (!ReplacesBuiltInOperator(target, metamethod, operand)) return true;

        pc.Diag.Report(member.Name.Span, DiagnosticCode.ErrExtensionReplacesOperator,
            TypeName(pc, target.ID), OperatorSymbol(metamethod), operand == null ? "no operand" : TypeName(pc, operand.ID));
        return false;
    }

    /// <summary>
    /// The extension member <paramref name="name"/> a value of type <paramref name="receiver"/> has
    /// in the current file: the nearest one the file declares or imports, its own first, else one it
    /// cannot use, which <see cref="UseExtension"/> reports.
    /// </summary>
    private ExtensionMethodNode? FindExtension(PassContext pc, Type receiver, ExtensionMemberKind kind, string name,
        Func<ExtensionMethodNode, bool>? fits = null)
    {
        ExtensionMethodNode? imported = null, hidden = null;
        foreach (var member in TypeExtensions.Of(receiver, pc.Types))
        {
            if (member.Kind != kind || member.Name.Name != name || (fits != null && !fits(member))) continue;
            if (imported != null && imported.Target != member.Target) break;
            var isReachable = IsReachable(pc, member.Side);
            if (isReachable && IsOwnExtension(pc, member)) return member;
            if (IsDeclaredAgain(pc, member)) continue;
            if (isReachable && IsUsableHere(pc, member)) imported ??= member;
            else hidden ??= member;
        }

        return imported ?? hidden;
    }

    /// <summary>
    /// The extension member of a value that may be <c>nil</c>, when the extended type takes
    /// <c>nil</c> and the type without it has no member of that name.
    /// </summary>
    private ExtensionMethodNode? FindNullableExtension(PassContext pc, TypID receiver, ExtensionMemberKind kind, string name)
    {
        if (pc.Types.ExtendedTypes.Count == 0 || !IsNullable(pc, receiver)) return null;
        if (!pc.Types.GetByID(receiver, out var type) || type is not UnionType) return null;
        if (pc.Types.GetByID(MemberTypeOf(pc, StripNil(pc, receiver)), out var present) && HasOwnMember(pc, present, kind, name)) return null;

        return FindExtension(pc, type, kind, name);
    }

    /// <summary>Whether the current file, or the place <paramref name="use"/> in it, has <paramref name="member"/>.</summary>
    private static bool IsUsableHere(PassContext pc, ExtensionMethodNode member, TextSpan? use = null)
    {
        if (IsOwnExtension(pc, member) || member.IsGlobal) return true;
        return member.IsExported && ImportsExtension(pc, member, use);
    }

    private static bool IsOwnExtension(PassContext pc, ExtensionMethodNode member) =>
        member.DeclaringFile == null || pc.File?.Filename == null || (member.DeclaringModule == null && IsSameFile(member.DeclaringFile, pc.File.Filename));

    /// <summary>The signature of an extension member, with the extended type as its first parameter <c>self</c>.</summary>
    private FunctionType ExtensionSignature(PassContext pc, Type target, ExtensionMethodNode member)
    {
        var returnType = member.ReturnType != null && member.ReturnType.ResolvedType != TypID.Invalid
            ? GetType(pc, member.ReturnType.ResolvedType)
            : UnannotatedReturnType(pc, member.Body, member.ReturnStmt);
        return TypeParameters(pc, member.Parameters).Returning(pc, returnType, member.TypeParams, member.IsAsync, self: target);
    }

    /// <summary>
    /// The name of the Lua function holding an extension member: <c>__ext_number_hours</c> for a
    /// method, <c>__ext_number_get_hour</c> for a getter and <c>__ext_string_shl_number</c> for an
    /// operator, which names its operand so its overloads differ.
    /// </summary>
    private static string ExtensionLuaName(Type target, ExtensionMethodNode member)
    {
        var type = new string(target.PortableKey.Select(character => char.IsLetterOrDigit(character) ? character : '_').ToArray());
        var name = member.Name.Name;
        return member.Kind switch
        {
            ExtensionMemberKind.Getter => $"__ext_{type}_get_{name}",
            ExtensionMemberKind.Operator when member.Signature!.ParamTypes.Count > 1 =>
                $"__ext_{type}_{name.TrimStart('_')}_{OverloadSignature.Suffix(member.Signature, true)}",
            ExtensionMemberKind.Operator => $"__ext_{type}_{name.TrimStart('_')}",
            _ => $"__ext_{type}_{name}",
        };
    }

    /// <summary>
    /// Whether Lua already applies <paramref name="metamethod"/> to a value of
    /// <paramref name="target"/> and an <paramref name="operand"/>, which an extension must not
    /// take over: arithmetic and bitwise operators between numbers, concatenation of strings and
    /// numbers, comparisons within numbers or strings, the length of strings and tables, indexing
    /// strings and tables, calling functions, equality everywhere, and any operator a class
    /// declares itself.
    /// </summary>
    private static bool ReplacesBuiltInOperator(Type target, string metamethod, Type? operand)
    {
        if (metamethod == "__eq") return true;

        if (target is ClassType classType)
        {
            for (var current = classType; current != null; current = current.BaseClass)
            {
                if (current.Methods.ContainsKey(metamethod)) return true;
            }

            return false;
        }

        if (target.Kind == TypeKind.PrimitiveAny) return true;
        if (target is UnionType union) return union.Types.Any(member => member.Kind != TypeKind.PrimitiveNil && ReplacesBuiltInOperator(member, metamethod, operand));

        var number = target.Kind == TypeKind.PrimitiveNumber;
        var text = target.Kind == TypeKind.PrimitiveString;
        var table = target.Kind is TypeKind.TableArray or TypeKind.TableMap or TypeKind.Struct or TypeKind.Tuple;
        var operandNumber = operand == null || operand.Kind is TypeKind.PrimitiveNumber or TypeKind.PrimitiveAny;
        var operandText = operand == null || operand.Kind is TypeKind.PrimitiveString or TypeKind.PrimitiveAny;
        return metamethod switch
        {
            "__unm" or "__bnot" => number,
            "__len" => text || table,
            "__op_index" => text || table,
            "__op_newindex" => table,
            "__op_call" => target.Kind is TypeKind.Function or TypeKind.PrimitiveFunction,
            "__concat" => (number || text) && (operandNumber || operandText),
            "__lt" or "__le" => (number && operandNumber) || (text && operandText),
            _ => number && operandNumber,
        };
    }

    /// <summary>
    /// Yields every <c>extend</c> block reachable from <paramref name="body"/> with the
    /// <c>declare module</c> holding it, if any, as a generated declaration file writes them.
    /// </summary>
    private static IEnumerable<(ExtendDecl Decl, DeclareModuleDecl? Module)> CollectExtendDecls(List<Stmt> body)
    {
        foreach (var stmt in body)
        {
            if (stmt is ExtendDecl ed)
            {
                yield return (ed, null);
            }
            else if (stmt is DeclareModuleDecl dmd)
            {
                foreach (var member in dmd.Members.OfType<ExtendDecl>())
                {
                    yield return (member, dmd);
                }
            }
        }
    }

    /// <summary>
    /// Records that the current file uses <paramref name="member"/>, reporting the use when the
    /// member is local to another module or declared by a module this file does not import.
    /// </summary>
    private void UseExtension(PassContext pc, ExtensionMethodNode member, TextSpan span, Type target)
    {
        if (pc.File?.Filename is not { } filename) return;

        if (!IsUsableHere(pc, member, span))
        {
            pc.Diag.Report(span, member.IsExported ? DiagnosticCode.ErrExtensionNotImported : DiagnosticCode.ErrExtensionNotExported,
                ExtensionLabel(member), TypeName(pc, target.ID), ModuleLabel(pc, member));
        }
        else if (!IsReachable(pc, member.Side))
        {
            pc.Diag.Report(span, DiagnosticCode.ErrSymbolWrongSide, $"{TypeName(pc, target.ID)}.{ExtensionLabel(member)}", member.Side.Format(), ResolveFileSideMask(pc).Format());
        }
        else if (!IsOwnExtension(pc, member) && !member.IsGlobal
            && member.Target!.Extensions.Find(other => other != member && IsSameExtension(other, member) && IsUsableHere(pc, other, span) && !IsDeclaredAgain(pc, other)) is { } other)
        {
            pc.Diag.Report(span, DiagnosticCode.ErrAmbiguousExtension, ExtensionLabel(member), TypeName(pc, target.ID), ModuleLabel(pc, member), ModuleLabel(pc, other));
        }

        var key = UsedExtensionsKey(filename);
        if (!pc.Cache.TryGetValue(key, out var cached) || cached is not Dictionary<ExtensionMethodNode, List<TextSpan>> used)
        {
            used = [];
            pc.Cache[key] = used;
        }

        if (!used.TryGetValue(member, out var places)) used[member] = places = [];
        places.Add(span);
    }

    private static bool IsSameFile(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.Ordinal);

    /// <summary>The path an import names the module declaring <paramref name="member"/> by, which starts at the source directory or with the name of a package.</summary>
    private static string ModuleLabel(PassContext pc, ExtensionMethodNode member)
    {
        if (member.DeclaringModule != null) return member.DeclaringModule.ModuleName.Name;

        var source = Path.GetFullPath(Path.Combine(pc.Config.ProjectRoot, pc.Config.Source));
        var file = Path.GetFullPath(member.DeclaringFile!);
        return SourcePaths.ModuleBelow(source, file) ?? new ModuleNames(pc).Of(file) ?? SourcePaths.WithoutExtension(Path.GetRelativePath(source, file)).Replace('\\', '/');
    }

    /// <summary>
    /// Whether the current file imports the module declaring <paramref name="member"/>, for
    /// <paramref name="use"/> in a place an import inside of a block reaches.
    /// </summary>
    private static bool ImportsExtension(PassContext pc, ExtensionMethodNode member, TextSpan? use)
    {
        return pc.File!.Hir.Body.OfType<ImportStmt>()
            .Concat(pc.File.Hir.NestedImports.Where(nested => use == null || nested.Reaches(use)).Select(nested => nested.Import))
            .Any(import => BringsIn(pc, import, member));
    }

    private static bool BringsIn(PassContext pc, ImportStmt import, ExtensionMethodNode member) =>
        !import.IsTypeOnly && !import.IsTypeImport
        && ExtensionComesFrom(member, import, pc.Cache.GetValueOrDefault(ImportGraph.ResolutionKey(pc.File!, import)) as ResolvedModule);

    /// <summary>
    /// Whether <paramref name="member"/> comes from an earlier input of the REPL and the same one is declared again
    /// after it, by a later input, by what the current one imports itself, or by the current one.
    /// </summary>
    private static bool IsDeclaredAgain(PassContext pc, ExtensionMethodNode member)
    {
        if (!pc.Config.ReplMode || pc.File == null || IsOwnExtension(pc, member)) return false;

        var imports = pc.File.Hir.Body.OfType<ImportStmt>().ToList();
        var position = imports.FindIndex(import => BringsIn(pc, import, member));
        if (position < 0 || !imports[position].IsEarlierInput) return false;

        var later = imports.Skip(position + 1).ToList();
        return member.Target!.Extensions.Exists(other => other != member && IsSameExtension(other, member)
            && (IsOwnExtension(pc, other) || other.IsExported && later.Exists(import => BringsIn(pc, import, other))));
    }

    /// <summary>
    /// Whether <paramref name="import"/>, resolved to <paramref name="resolved"/>, loads the module
    /// declaring <paramref name="member"/>: the source file holding it, or the <c>declare module</c>
    /// describing it.
    /// </summary>
    public static bool ExtensionComesFrom(ExtensionMethodNode member, ImportStmt import, ResolvedModule? resolved)
    {
        if (member.DeclaringModule != null)
            return import.Module.Name == member.DeclaringModule.ModuleName.Name || resolved?.DeclareModule == member.DeclaringModule;

        return resolved?.File?.Filename is { } imported && member.DeclaringFile != null && IsSameFile(imported, member.DeclaringFile);
    }

    /// <summary>
    /// Types <paramref name="dot"/> as a read of an extension getter when the object's type does
    /// not have a member of that name itself. <paramref name="written"/> is that type as it is
    /// written: the literals or the type parameter whose members are those of <paramref name="baseType"/>.
    /// </summary>
    private bool TryExtensionGetter(PassContext pc, DotAccessExpr dot, Type baseType, Type written, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        if (pc.Types.ExtendedTypes.Count == 0 || HasOwnMember(pc, baseType, ExtensionMemberKind.Getter, dot.FieldName.Name)) return false;
        if (FindExtension(pc, written, ExtensionMemberKind.Getter, dot.FieldName.Name) is not { } getter) return false;

        result = UseGetter(pc, dot, getter, baseType);
        return true;
    }

    private TypID UseGetter(PassContext pc, DotAccessExpr dot, ExtensionMethodNode getter, Type receiver)
    {
        UseExtension(pc, getter, dot.FieldName.Span, receiver);
        dot.Extension = getter;
        return GetAccessPath(dot) is { } path ? ResolveAccessPathType(pc, path) : getter.Signature!.ReturnType.ID;
    }

    /// <summary>Types <paramref name="call"/> as a call of <paramref name="extension"/>, which lowers to a plain call with the receiver first.</summary>
    private TypID InferExtensionCall(PassContext pc, MethodCallExpr call, ExtensionMethodNode extension, TypID receiver, CallArguments arguments, bool isAwaited, out CheckedCall? called)
    {
        call.Extension = extension;
        UseExtension(pc, extension, call.MethodName.Span, GetType(pc, receiver));
        return CompleteCall(pc, extension.Signature!, arguments.WithReceiver(receiver), isAwaited, out called);
    }

    /// <summary>
    /// Whether <paramref name="type"/> has a member <paramref name="name"/>, which wins over an extension member of
    /// <paramref name="kind"/>. What is read from a map by a name it takes as a key is that key, while a call with
    /// <c>:</c> reaches the methods of extensions.
    /// </summary>
    private bool HasOwnMember(PassContext pc, Type type, ExtensionMemberKind kind, string name)
    {
        switch (type)
        {
            case StructType structType:
                return structType.Fields.Any(field => field.Name.Name == name);
            case TableMapType map:
                return kind == ExtensionMemberKind.Getter && IsTypeAssignable(pc, map.KeyType.ID, pc.Types.LiteralOf(LiteralValue.Of(name)).ID);
            case EnumType enumType:
                return enumType.Members.Any(member => member.Name == name);
            case ClassTableType { Class: var named }:
                return HasOwnMember(pc, named, kind, name);
            case ClassType classType:
                for (var current = classType; current != null; current = current.BaseClass)
                {
                    if (current.InstanceFields.ContainsKey(name) || current.Methods.ContainsKey(name)
                        || current.Getters.ContainsKey(name) || current.StaticMethods.ContainsKey(name)) return true;
                }

                return Type.ImplementedInterfaces(classType).Any(iface => iface.Fields.ContainsKey(name) || iface.Methods.ContainsKey(name));
            case InterfaceType interfaceType:
                return Type.BaseInterfacesOf(interfaceType).Prepend(interfaceType)
                    .Any(iface => iface.Fields.ContainsKey(name) || iface.Methods.ContainsKey(name));
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether a value of <paramref name="type"/> has the operator <paramref name="metamethod"/> for
    /// <paramref name="operand"/> without an extension: from Lua as a table or function, or from its
    /// class or metatable. An extension of a type it fits does not take that over.
    /// </summary>
    private bool HasOwnOperator(PassContext pc, Type type, string metamethod, Type? operand)
    {
        if (type is StructType or TableArrayType or TableMapType or FunctionType && ReplacesBuiltInOperator(type, metamethod, operand)) return true;

        var declared = OperatorsOf(pc, type.ID, metamethod)?.Overloads ?? [];
        if (MetamethodOf(pc, type.ID, metamethod) is { } held) declared = [held];
        return declared.Exists(function => operand == null || ParameterAt(function, 1) is not { } parameter || IsTypeAssignable(pc, parameter.ID, operand.ID));
    }

    /// <summary>
    /// Types <paramref name="bin"/> as a call of an extension operator of the left operand's type
    /// whose operand takes the right one. <c>a &gt; b</c> is <c>b &lt; a</c>, so there the operands
    /// change places.
    /// </summary>
    private bool TryExtensionOperator(PassContext pc, BinaryExpr bin, TypID left, TypID right, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        if (bin.Op is BinaryOp.Gt or BinaryOp.Gte) (left, right) = (right, left);
        var metamethod = BinaryOpToMetamethod(bin.Op);
        if (metamethod == null || !pc.Types.GetByID(left, out var leftType) || leftType.Kind == TypeKind.PrimitiveAny) return false;
        if (pc.Types.ExtendedTypes.Count == 0 || HasOwnOperator(pc, leftType, metamethod, GetType(pc, right))) return false;

        var extension = FindExtension(pc, leftType, ExtensionMemberKind.Operator, metamethod,
            candidate => candidate.Signature!.ParamTypes.Count == 2 && IsTypeAssignable(pc, candidate.Signature.ParamTypes[1].ID, right));
        if (extension == null) return false;

        UseExtension(pc, extension, bin.Span, leftType);
        bin.Extension = extension;
        result = bin.Op == BinaryOp.Neq ? pc.Types.PrimBool.ID : extension.Signature!.ReturnType.ID;
        return true;
    }

    /// <summary>Types <paramref name="un"/> as a call of a unary extension operator of the operand's type.</summary>
    private bool TryExtensionOperator(PassContext pc, UnaryExpr un, TypID operand, out TypID result)
    {
        result = pc.Types.PrimAny.ID;
        var metamethod = UnaryOpToMetamethod(un.Op);
        if (metamethod == null || !pc.Types.GetByID(operand, out var operandType) || operandType.Kind == TypeKind.PrimitiveAny) return false;
        if (pc.Types.ExtendedTypes.Count == 0 || HasOwnOperator(pc, operandType, metamethod, null)) return false;

        var extension = FindExtension(pc, operandType, ExtensionMemberKind.Operator, metamethod, candidate => candidate.Signature!.ParamTypes.Count == 1);
        if (extension == null) return false;

        UseExtension(pc, extension, un.Span, operandType);
        un.Extension = extension;
        result = extension.Signature!.ReturnType.ID;
        return true;
    }
}
