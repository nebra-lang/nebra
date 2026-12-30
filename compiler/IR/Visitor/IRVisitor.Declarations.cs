using Antlr4.Runtime;
using Nebra.Diagnostics;

namespace Nebra.IR;

internal partial class IRVisitor
{
    /// <summary>
    /// Maps an accessor keyword to its kind. The grammar accepts any identifier in that position,
    /// so anything other than <c>get</c> or <c>set</c> is reported rather than silently treated as
    /// a setter, which is what a mistyped <c>get</c> used to become. For <c>override operator +</c>
    /// the syntax error says what is wrong. A mistaken word counts as the kind that takes
    /// <paramref name="parameters"/>, so nothing else is reported for the member.
    /// </summary>
    private AccessorKind ResolveAccessorKind(string kindName, Antlr4.Runtime.Tree.ITerminalNode token, List<Parameter> parameters)
    {
        if (kindName == "get") return AccessorKind.Getter;
        if (kindName == "set") return AccessorKind.Setter;

        if (kindName == "operator")
        {
            if (!HasSyntaxError((Antlr4.Runtime.ParserRuleContext)token.Parent))
                diag.ReportWithHelp(SpanFromTerm(token), Diagnostics.DiagnosticCode.ErrUnexpectedToken, Syntax.SyntaxMistake.OperatorHelp, null, "`operator` is followed by a symbol, not by a name");
        }
        else
        {
            diag.ReportWithHelp(SpanFromTerm(token), Diagnostics.DiagnosticCode.ErrInvalidAccessor,
                Syntax.SyntaxMistake.HelpForMethod(kindName), null, kindName);
        }

        return parameters.Count == 0 ? AccessorKind.Getter : AccessorKind.Setter;
    }

    private static bool HasSyntaxError(Antlr4.Runtime.ParserRuleContext context)
    {
        return context.exception != null
            || context.children?.Any(child => child is Antlr4.Runtime.Tree.IErrorNode || child is Antlr4.Runtime.ParserRuleContext inner && HasSyntaxError(inner)) == true;
    }

    /// <summary>
    /// The name of a class method, which may be one of Nebra's keywords like a member name of an
    /// interface.
    /// </summary>
    private NameRef MethodName(NebraParser.MemberNameContext? member) => NameInClass(NameRefFromMember(member), "method");

    /// <summary>Reports a member called <c>new</c>, which is the name of the class's constructor in Lua.</summary>
    private NameRef NameInClass(NameRef name, string kind)
    {
        if (name.Name == "new")
            diag.Report(name.Span, Diagnostics.DiagnosticCode.ErrUnexpectedToken, $"a {kind} cannot be named `new`: that is the name of the class's constructor");
        return name;
    }

    /// <summary>
    /// Reports a type parameter list on <paramref name="what"/>, a member that is never called
    /// with type arguments, so its type parameters could not be filled in. They are returned for
    /// the types that name them.
    /// </summary>
    private List<TypeParamDef> RejectTypeParams(NebraParser.TypeParamListContext? typeParams, string what)
    {
        if (typeParams is { Parent.Parent: Antlr4.Runtime.ParserRuleContext member } && !HasSyntaxError(member))
            diag.Report(SpanFromCtx(typeParams), Diagnostics.DiagnosticCode.ErrTypeParamsNotAllowed, what);
        return VisitTypeParamListContent(typeParams);
    }

    private static bool IsContractKeyword(NebraParser.InterfaceKeywordContext keyword)
    {
        return keyword.NAME() != null;
    }

    /// <summary>
    /// Whether a class carries the <c>sealed</c> modifier. Any other word before <c>class</c> is
    /// reported, since <c>sealed</c> is the only modifier there.
    /// </summary>
    private bool IsSealedModifier(NebraParser.ClassModifierContext? modifier)
    {
        if (modifier == null) return false;
        if (modifier.NAME().GetText() == "sealed") return true;

        diag.Report(SpanFromTerm(modifier.NAME()), Diagnostics.DiagnosticCode.ErrUnexpectedToken,
            $"unexpected `{modifier.NAME().GetText()}`; the only modifier before `class` is `sealed`");
        return false;
    }

    /// <summary>
    /// Tells whether a class member is declared with <c>operator</c> and one of the operators a
    /// class can have. <c>operator</c> is a contextual keyword, so the grammar accepts any
    /// identifier in its place and anything else is reported here.
    /// </summary>
    private bool IsOperator(NebraParser.OperatorKeywordContext keyword, NebraParser.OperatorSymbolContext symbol)
    {
        if (HasSyntaxError(symbol)) return false;
        if (keyword.NAME().GetText() == "operator") return true;
        if (HasSyntaxError((Antlr4.Runtime.ParserRuleContext)keyword.Parent)) return false;

        diag.Report(SpanFromTerm(keyword.NAME()), Diagnostics.DiagnosticCode.ErrUnexpectedToken,
            $"unexpected `{keyword.NAME().GetText()}`; an operator is declared with `operator`");
        return false;
    }

    /// <summary>
    /// Tells whether an interface member is declared with <c>method</c> rather than
    /// <c>function</c>. <c>method</c> is a contextual keyword, so the grammar accepts any
    /// identifier in its place and anything else is reported here.
    /// </summary>
    private bool IsMethodKind(NebraParser.InterfaceMemberKindContext kind)
    {
        if (kind.FUNCTION() != null) return false;
        if (kind.NAME().GetText() == "method") return true;
        if (HasSyntaxError((Antlr4.Runtime.ParserRuleContext)kind.Parent)) return false;

        diag.Report(SpanFromTerm(kind.NAME()), Diagnostics.DiagnosticCode.ErrInvalidInterfaceMemberKind, kind.NAME().GetText());
        return false;
    }

    public override Node VisitFunctionDecl(NebraParser.FunctionDeclContext context)
    {
        var (namePath, methodName) = VisitFuncNameContent(context.funcName());
        var (parameters, returnType, body, ret) = VisitFuncBodyContent(context.funcBody());
        var isAsync = context.ASYNC() != null;
        var typeParams = VisitTypeParamListContent(context.funcBody().typeParamList());
        var decl = new FunctionDecl(NewNodeID, SpanFromCtx(context), namePath, methodName, parameters, returnType, body, ret, isAsync);
        decl.TypeParams = typeParams;
        decl.Annotations = VisitAnnotationListContent(context.annotationList());
        return decl;
    }

    public override Node VisitLocalFunctionDecl(NebraParser.LocalFunctionDeclContext context)
    {
        var (parameters, returnType, body, ret) = VisitFuncBodyContent(context.funcBody());
        var isAsync = context.ASYNC() != null;
        var typeParams = VisitTypeParamListContent(context.funcBody().typeParamList());
        var decl = new LocalFunctionDecl(NewNodeID, SpanFromCtx(context), NameRefFromTerm(context.NAME()), parameters, returnType, body, ret, isAsync);
        decl.TypeParams = typeParams;
        decl.Annotations = VisitAnnotationListContent(context.annotationList());
        return decl;
    }

    public override Node VisitLocalDecl(NebraParser.LocalDeclContext context)
    {
        var vars = VisitAttribNameListContent(context.attribNameList());
        var values = context.exprList()?.expr().Select(e => ExpressionOf(e)).ToList() ?? [];
        var isMutable = context.MUT() != null;
        var decl = new LocalDecl(NewNodeID, SpanFromCtx(context), vars, values, isMutable);
        decl.Annotations = VisitAnnotationListContent(context.annotationList());
        return decl;
    }

    public override Node VisitDeclareStat(NebraParser.DeclareStatContext context)
    {
        var annotations = VisitAnnotationListContent(context.annotationList());
        if (Visit(context.declareBody()) is not Decl body) return null!;
        if (annotations.Count > 0) AttachAnnotations(body, annotations);
        return body;
    }

    /// <summary>
    /// Routes annotations parsed on a <c>declare ...</c> statement onto the
    /// concrete decl node. <c>declareBody</c> alternatives produce different
    /// concrete types (function / variable / module / class / interface /
    /// enum) and we want the annotations to live on whichever one came back.
    /// </summary>
    private static void AttachAnnotations(Decl decl, List<Annotation> annotations)
    {
        switch (decl)
        {
            case DeclareFunctionDecl df: df.Annotations = annotations; break;
            case DeclareVariableDecl dv: dv.Annotations = annotations; break;
            case DeclareModuleDecl dm: dm.Annotations = annotations; break;
            case ClassDecl cd: cd.Annotations = annotations; break;
            case InterfaceDecl id: id.Annotations = annotations; break;
            case EnumDecl ed: ed.Annotations = annotations; break;
        }
    }

    /// <summary>
    /// Reports a declared function written with a dotted name. What a table holds is part of the
    /// type of its variable, so such a declaration would belong to nothing.
    /// </summary>
    private bool RejectDottedName(List<NameRef> namePath, NameRef? methodName)
    {
        if (namePath.Count == 1 && methodName == null) return false;

        var last = methodName ?? namePath[^1];
        diag.ReportWithHelp(TextSpan.Combine(namePath[0].Span, last.Span), DiagnosticCode.ErrUnexpectedToken,
            $"give `{namePath[0].Name}` a type that has `{last.Name}`, such as an interface or `{{ {last.Name}: (...) -> ... }}`", null,
            "a declared function has a single name");
        return true;
    }

    public override Node VisitDeclareExtend(NebraParser.DeclareExtendContext context)
    {
        diag.ReportWithHelp(SpanFromTerm(context.EXTEND()), DiagnosticCode.ErrUnexpectedToken,
            "write `extend` inside the `declare module` of the module that has its functions", null, "an extension is declared as part of a module");
        return null!;
    }

    public override Node VisitDeclareFunction(NebraParser.DeclareFunctionContext context)
    {
        var (namePath, methodName) = VisitFuncNameContent(context.funcName());
        if (RejectDottedName(namePath, methodName)) return null!;
        var (parameters, returnType) = VisitFuncSignatureContent(context.funcSignature());
        var isAsync = context.ASYNC() != null;
        var typeParams = VisitTypeParamListContent(context.funcSignature().typeParamList());
        var decl = new DeclareFunctionDecl(NewNodeID, SpanFromCtx(context), namePath, methodName, parameters, returnType, isAsync);
        decl.TypeParams = typeParams;
        return decl;
    }

    public override Node VisitDeclareVariable(NebraParser.DeclareVariableContext context)
    {
        var typeRef = TypeOf(context.typeAnnotation()?.typeExpr());
        return new DeclareVariableDecl(NewNodeID, SpanFromCtx(context), NameRefFromTerm(context.NAME()), typeRef);
    }

    public override Node VisitDeclareModule(NebraParser.DeclareModuleContext context)
    {
        var moduleName = NameRefFromString(context.str());
        var members = new List<Decl>();
        var imports = new List<ImportStmt>();
        var hidden = new HashSet<Decl>();

        foreach (var member in context.declareModuleBlock().declareModuleMember())
        {
            switch (Visit(member))
            {
                case Decl declaration:
                    members.Add(declaration);
                    if (member.GetToken(NebraParser.LOCAL, 0) != null) hidden.Add(declaration);
                    break;
                case ImportStmt import:
                    imports.Add(import);
                    break;
            }
        }

        return new DeclareModuleDecl(NewNodeID, SpanFromCtx(context), moduleName, members) { Imports = imports, Hidden = hidden };
    }

    public override Node VisitModuleDeclareImport(NebraParser.ModuleDeclareImportContext context) => Visit(context.importStat());

    public override Node VisitModuleDeclareExportFrom(NebraParser.ModuleDeclareExportFromContext context) => Visit(context.exportFromStat());

    public override Node VisitModuleDeclareFunction(NebraParser.ModuleDeclareFunctionContext context)
    {
        var name = context.declareFuncName();
        var (namePath, methodName) = SplitFuncName(name.memberName().Select(NameRefFromMember).ToList(), name.COLON() != null);
        if (RejectDottedName(namePath, methodName)) return null!;
        var (parameters, returnType) = VisitFuncSignatureContent(context.funcSignature());
        var isAsync = context.ASYNC() != null;
        var typeParams = VisitTypeParamListContent(context.funcSignature().typeParamList());
        var decl = new DeclareFunctionDecl(NewNodeID, SpanFromCtx(context), namePath, methodName, parameters, returnType, isAsync);
        decl.TypeParams = typeParams;
        decl.Annotations = VisitAnnotationListContent(context.annotationList());
        return decl;
    }

    public override Node VisitModuleDeclareVariable(NebraParser.ModuleDeclareVariableContext context)
    {
        var typeRef = TypeOf(context.typeAnnotation()?.typeExpr());
        var decl = new DeclareVariableDecl(NewNodeID, SpanFromCtx(context), NameRefFromMember(context.memberName()), typeRef);
        decl.Annotations = VisitAnnotationListContent(context.annotationList());
        return decl;
    }

    private (NameRef Name, TypeRef? Type) DeclaredField(NebraParser.DeclareFieldNameContext field)
    {
        return (field.memberName() is { } member ? NameRefFromMember(member) : NameRefFromTerm(field.NAME()), VisitTypeAnnotationOpt(field.typeAnnotation()));
    }

    /// <summary>
    /// A member of a declared enum. It may carry the value it has at runtime; without one the
    /// value is not known.
    /// </summary>
    private EnumMember DeclaredEnumMember(NebraParser.DeclareEnumMemberContext member)
    {
        var value = member.constant() != null ? ExpressionOf(member.constant()) : null;
        return new EnumMember(NameRefFromMember(member.memberName()), value, VisitTypeAnnotationOpt(member.typeAnnotation()), SpanFromCtx(member))
        {
            Annotations = VisitAnnotationListContent(member.annotationList())
        };
    }

    public override Node VisitEnumDecl(NebraParser.EnumDeclContext context)
    {
        var name = NameRefFromTerm(context.NAME());
        var members = new List<EnumMember>();
        foreach (var memberCtx in context.enumMember())
        {
            var memberName = NameRefFromMember(memberCtx.nameAfterValue());
            Expr? value = memberCtx.expr() != null ? ExpressionOf(memberCtx.expr()) : null;
            var member = new EnumMember(memberName, value, null, SpanFromCtx(memberCtx));
            member.Annotations = VisitAnnotationListContent(memberCtx.annotationList());
            members.Add(member);
        }
        var enumDecl = new EnumDecl(NewNodeID, SpanFromCtx(context), name, members, isDeclare: false);
        enumDecl.Annotations = VisitAnnotationListContent(context.annotationList());
        return enumDecl;
    }

    public override Node VisitDeclareEnum(NebraParser.DeclareEnumContext context)
    {
        var name = NameRefFromTerm(context.NAME());
        var members = context.declareEnumMember().Select(DeclaredEnumMember).ToList();
        return new EnumDecl(NewNodeID, SpanFromCtx(context), name, members, isDeclare: true);
    }

    public override Node VisitModuleDeclareEnum(NebraParser.ModuleDeclareEnumContext context)
    {
        var name = NameRefFromTerm(context.NAME());
        var members = context.declareEnumMember().Select(DeclaredEnumMember).ToList();
        var ed = new EnumDecl(NewNodeID, SpanFromCtx(context), name, members, isDeclare: true);
        ed.Annotations = VisitAnnotationListContent(context.annotationList());
        return ed;
    }

    public override Node VisitDeclareClass(NebraParser.DeclareClassContext context)
    {
        var name = NameRefFromTerm(context.NAME());
        var classRefs = context.classRef();

        NameRef? baseClass = null;
        var baseClassTypeArgs = new List<TypeArgRef>();
        var interfaces = new List<NameRef>();
        var interfaceTypeArgs = new List<List<TypeArgRef>>();

        var refIdx = 0;
        if (context.EXTENDS() != null && classRefs.Length > refIdx)
        {
            var (bcName, bcArgs) = VisitClassRefContent(classRefs[refIdx]);
            baseClass = bcName;
            baseClassTypeArgs = bcArgs;
            refIdx++;
        }

        if (context.IMPLEMENTS() != null)
        {
            for (var i = refIdx; i < classRefs.Length; i++)
            {
                var (iName, iArgs) = VisitClassRefContent(classRefs[i]);
                interfaces.Add(iName);
                interfaceTypeArgs.Add(iArgs);
            }
        }

        var typeParams = VisitTypeParamListContent(context.typeParamList());

        var fields = new List<ClassFieldNode>();
        var methods = new List<ClassMethodNode>();
        var constructors = new List<ClassConstructorNode>();
        var accessors = new List<ClassAccessorNode>();

        foreach (var member in context.declareClassMember())
        {
            switch (member)
            {
                case NebraParser.DeclareClassFieldMemberContext field when IsModifierOfOtherLanguage(field, context.declareClassMember()):
                    break;
                case NebraParser.DeclareClassFieldMemberContext field:
                {
                    var isLocal = field.LOCAL() != null;
                    var isStatic = field.STATIC() != null;
                    var isProtected = field.PROTECTED() != null;
                    var (fieldName, typeAnn) = DeclaredField(field.declareFieldName());
                    var fnode = new ClassFieldNode(fieldName, typeAnn, null, isLocal, isStatic, isProtected, SpanFromCtx(field));
                    fnode.Annotations = VisitAnnotationListContent(field.annotationList());
                    fields.Add(fnode);
                    break;
                }
                case NebraParser.DeclareClassMethodMemberContext method:
                {
                    var isLocal = method.LOCAL() != null;
                    var isStatic = method.STATIC() != null;
                    var isAsync = method.ASYNC() != null;
                    var isProtected = method.PROTECTED() != null;
                    var isOverride = method.OVERRIDE() != null;
                    var isAbstract = method.ABSTRACT() != null;
                    var methodName = MethodName(method.memberName());
                    var (parameters, returnType) = VisitFuncSignatureContent(method.funcSignature());
                    var methodTypeParams = VisitTypeParamListContent(method.funcSignature().typeParamList());
                    var cmNode = new ClassMethodNode(methodName, parameters, returnType, [], null, isLocal, isStatic, isAsync, isProtected, isOverride, isAbstract, SpanFromCtx(method));
                    cmNode.TypeParams = methodTypeParams;
                    cmNode.Annotations = VisitAnnotationListContent(method.annotationList());
                    methods.Add(cmNode);
                    break;
                }
                case NebraParser.DeclareClassConstructorMemberContext ctor:
                {
                    var (parameters, _) = VisitFuncSignatureContent(ctor.funcSignature());
                    var rejected = RejectTypeParams(ctor.funcSignature().typeParamList(), "a constructor");
                    var constructor = new ClassConstructorNode(new NameRef("constructor", SpanFromTerm(ctor.CONSTRUCTOR())), parameters, [], null, SpanFromCtx(ctor)) { IsLocal = ctor.LOCAL() != null, TypeParams = rejected };
                    constructor.Annotations = VisitAnnotationListContent(ctor.annotationList());
                    constructors.Add(constructor);
                    break;
                }
                case NebraParser.DeclareClassOperatorMemberContext opMember:
                {
                    var (parameters, returnType) = VisitFuncSignatureContent(opMember.funcSignature());
                    if (!IsOperator(opMember.operatorKeyword(), opMember.operatorSymbol())) break;
                    var rejected = RejectTypeParams(opMember.funcSignature().typeParamList(), "an operator");
                    var symText = opMember.operatorSymbol().GetText();
                    var metaName = OperatorSymbolToMetamethod(symText, parameters.Count, out var diagMsg);
                    if (metaName == null)
                    {
                        diag.Report(SpanFromCtx(opMember.operatorSymbol()), Diagnostics.DiagnosticCode.ErrInvalidOperator, diagMsg ?? symText);
                        break;
                    }
                    var opNameRef = NameRefFromText(metaName, SpanFromCtx(opMember.operatorSymbol()));
                    var opMethodNode = new ClassMethodNode(
                        opNameRef, parameters, returnType, [], null,
                        isLocal: false, isStatic: false, isAsync: false,
                        isProtected: false, isOverride: false, isAbstract: false,
                        SpanFromCtx(opMember), isOperator: true, operatorSymbol: symText) { TypeParams = rejected };
                    opMethodNode.Annotations = VisitAnnotationListContent(opMember.annotationList());
                    methods.Add(opMethodNode);
                    break;
                }
                case NebraParser.DeclareClassAccessorMemberContext accessor:
                {
                    var kindName = accessor.NAME().GetText();
                    var propName = NameRefFromMember(accessor.memberName());
                    var (parameters, returnType) = VisitFuncSignatureContent(accessor.funcSignature());
                    var kind = ResolveAccessorKind(kindName, accessor.NAME(), parameters);
                    var rejected = RejectTypeParams(accessor.funcSignature().typeParamList(), "a getter or setter");
                    var anode = new ClassAccessorNode(kind, propName, parameters, returnType, [], null, accessor.OVERRIDE() != null, SpanFromCtx(accessor)) { TypeParams = rejected };
                    anode.Annotations = VisitAnnotationListContent(accessor.annotationList());
                    accessors.Add(anode);
                    break;
                }
            }
        }

        var isClassAbstract = context.ABSTRACT() != null;
        var decl = new ClassDecl(NewNodeID, SpanFromCtx(context), name, baseClass, interfaces, fields, methods, constructors, accessors, isDeclare: true, isAbstract: isClassAbstract);
        decl.TypeParams = typeParams;
        decl.IsSealed = IsSealedModifier(context.classModifier());
        decl.BaseClassTypeArgs = baseClassTypeArgs;
        decl.InterfaceTypeArgs = interfaceTypeArgs;
        return decl;
    }

    public override Node VisitDeclareInterface(NebraParser.DeclareInterfaceContext context)
    {
        var name = NameRefFromTerm(context.NAME());
        var classRefs = context.classRef();

        var baseInterfaces = new List<NameRef>();
        var baseInterfaceTypeArgs = new List<List<TypeArgRef>>();
        if (context.EXTENDS() != null)
        {
            foreach (var cr in classRefs)
            {
                var (iName, iArgs) = VisitClassRefContent(cr);
                baseInterfaces.Add(iName);
                baseInterfaceTypeArgs.Add(iArgs);
            }
        }

        var typeParams = VisitTypeParamListContent(context.typeParamList());

        var (fields, methods) = VisitDeclareInterfaceMembers(context.declareInterfaceMember());

        var ifaceDecl = new InterfaceDecl(NewNodeID, SpanFromCtx(context), name, baseInterfaces, fields, methods, isDeclare: true) { IsContract = IsContractKeyword(context.interfaceKeyword()) };
        ifaceDecl.TypeParams = typeParams;
        ifaceDecl.BaseInterfaceTypeArgs = baseInterfaceTypeArgs;
        return ifaceDecl;
    }

    public override Node VisitDeclareIntrinsicType(NebraParser.DeclareIntrinsicTypeContext context)
    {
        var keyword = context.NAME(0);
        var isType = keyword.GetText() == "type";
        if (!isType)
            diag.Report(SpanFromTerm(keyword), DiagnosticCode.ErrUnexpectedToken, $"unexpected `{keyword.GetText()}`; a built-in type is declared with `declare type`");

        var declaration = new InterfaceDecl(NewNodeID, SpanFromCtx(context), NameRefFromTerm(context.NAME(1)), [], [], [], isDeclare: true);
        declaration.TypeParams = VisitTypeParamListContent(context.typeParamList());
        declaration.IsIntrinsic = isType;
        return declaration;
    }

    public override Node VisitModuleDeclareClass(NebraParser.ModuleDeclareClassContext context)
    {
        var name = NameRefFromTerm(context.NAME());
        var classRefs = context.classRef();

        NameRef? baseClass = null;
        var baseClassTypeArgs = new List<TypeArgRef>();
        var interfaces = new List<NameRef>();
        var interfaceTypeArgs = new List<List<TypeArgRef>>();

        var refIdx = 0;
        if (context.EXTENDS() != null && classRefs.Length > refIdx)
        {
            var (bcName, bcArgs) = VisitClassRefContent(classRefs[refIdx]);
            baseClass = bcName;
            baseClassTypeArgs = bcArgs;
            refIdx++;
        }

        if (context.IMPLEMENTS() != null)
        {
            for (var i = refIdx; i < classRefs.Length; i++)
            {
                var (iName, iArgs) = VisitClassRefContent(classRefs[i]);
                interfaces.Add(iName);
                interfaceTypeArgs.Add(iArgs);
            }
        }

        var typeParams = VisitTypeParamListContent(context.typeParamList());

        var fields = new List<ClassFieldNode>();
        var methods = new List<ClassMethodNode>();
        var constructors = new List<ClassConstructorNode>();
        var accessors = new List<ClassAccessorNode>();

        foreach (var member in context.declareClassMember())
        {
            switch (member)
            {
                case NebraParser.DeclareClassFieldMemberContext field when IsModifierOfOtherLanguage(field, context.declareClassMember()):
                    break;
                case NebraParser.DeclareClassFieldMemberContext field:
                {
                    var isLocal = field.LOCAL() != null;
                    var isStatic = field.STATIC() != null;
                    var isProtected = field.PROTECTED() != null;
                    var (fieldName, typeAnn) = DeclaredField(field.declareFieldName());
                    var fnode = new ClassFieldNode(fieldName, typeAnn, null, isLocal, isStatic, isProtected, SpanFromCtx(field));
                    fnode.Annotations = VisitAnnotationListContent(field.annotationList());
                    fields.Add(fnode);
                    break;
                }
                case NebraParser.DeclareClassMethodMemberContext method:
                {
                    var isLocal = method.LOCAL() != null;
                    var isStatic = method.STATIC() != null;
                    var isAsync = method.ASYNC() != null;
                    var isProtected = method.PROTECTED() != null;
                    var isOverride = method.OVERRIDE() != null;
                    var isAbstract = method.ABSTRACT() != null;
                    var methodName = MethodName(method.memberName());
                    var (parameters, returnType) = VisitFuncSignatureContent(method.funcSignature());
                    var methodTypeParams = VisitTypeParamListContent(method.funcSignature().typeParamList());
                    var cmNode = new ClassMethodNode(methodName, parameters, returnType, [], null, isLocal, isStatic, isAsync, isProtected, isOverride, isAbstract, SpanFromCtx(method));
                    cmNode.TypeParams = methodTypeParams;
                    cmNode.Annotations = VisitAnnotationListContent(method.annotationList());
                    methods.Add(cmNode);
                    break;
                }
                case NebraParser.DeclareClassConstructorMemberContext ctor:
                {
                    var (parameters, _) = VisitFuncSignatureContent(ctor.funcSignature());
                    var rejected = RejectTypeParams(ctor.funcSignature().typeParamList(), "a constructor");
                    var constructor = new ClassConstructorNode(new NameRef("constructor", SpanFromTerm(ctor.CONSTRUCTOR())), parameters, [], null, SpanFromCtx(ctor)) { IsLocal = ctor.LOCAL() != null, TypeParams = rejected };
                    constructor.Annotations = VisitAnnotationListContent(ctor.annotationList());
                    constructors.Add(constructor);
                    break;
                }
                case NebraParser.DeclareClassOperatorMemberContext opMember:
                {
                    var (parameters, returnType) = VisitFuncSignatureContent(opMember.funcSignature());
                    if (!IsOperator(opMember.operatorKeyword(), opMember.operatorSymbol())) break;
                    var rejected = RejectTypeParams(opMember.funcSignature().typeParamList(), "an operator");
                    var symText = opMember.operatorSymbol().GetText();
                    var metaName = OperatorSymbolToMetamethod(symText, parameters.Count, out var diagMsg);
                    if (metaName == null)
                    {
                        diag.Report(SpanFromCtx(opMember.operatorSymbol()), Diagnostics.DiagnosticCode.ErrInvalidOperator, diagMsg ?? symText);
                        break;
                    }
                    var opNameRef = NameRefFromText(metaName, SpanFromCtx(opMember.operatorSymbol()));
                    var opMethodNode = new ClassMethodNode(
                        opNameRef, parameters, returnType, [], null,
                        isLocal: false, isStatic: false, isAsync: false,
                        isProtected: false, isOverride: false, isAbstract: false,
                        SpanFromCtx(opMember), isOperator: true, operatorSymbol: symText) { TypeParams = rejected };
                    opMethodNode.Annotations = VisitAnnotationListContent(opMember.annotationList());
                    methods.Add(opMethodNode);
                    break;
                }
                case NebraParser.DeclareClassAccessorMemberContext accessor:
                {
                    var kindName = accessor.NAME().GetText();
                    var propName = NameRefFromMember(accessor.memberName());
                    var (parameters, returnType) = VisitFuncSignatureContent(accessor.funcSignature());
                    var kind = ResolveAccessorKind(kindName, accessor.NAME(), parameters);
                    var rejected = RejectTypeParams(accessor.funcSignature().typeParamList(), "a getter or setter");
                    var anode = new ClassAccessorNode(kind, propName, parameters, returnType, [], null, accessor.OVERRIDE() != null, SpanFromCtx(accessor)) { TypeParams = rejected };
                    anode.Annotations = VisitAnnotationListContent(accessor.annotationList());
                    accessors.Add(anode);
                    break;
                }
            }
        }

        var isClassAbstract = context.ABSTRACT() != null;
        var declMod = new ClassDecl(NewNodeID, SpanFromCtx(context), name, baseClass, interfaces, fields, methods, constructors, accessors, isDeclare: true, isAbstract: isClassAbstract);
        declMod.TypeParams = typeParams;
        declMod.IsSealed = IsSealedModifier(context.classModifier());
        declMod.BaseClassTypeArgs = baseClassTypeArgs;
        declMod.InterfaceTypeArgs = interfaceTypeArgs;
        declMod.Annotations = VisitAnnotationListContent(context.annotationList());
        return declMod;
    }

    public override Node VisitModuleDeclareInterface(NebraParser.ModuleDeclareInterfaceContext context)
    {
        var name = NameRefFromTerm(context.NAME());
        var classRefs = context.classRef();

        var baseInterfaces = new List<NameRef>();
        var baseInterfaceTypeArgs = new List<List<TypeArgRef>>();
        if (context.EXTENDS() != null)
        {
            foreach (var cr in classRefs)
            {
                var (iName, iArgs) = VisitClassRefContent(cr);
                baseInterfaces.Add(iName);
                baseInterfaceTypeArgs.Add(iArgs);
            }
        }

        var typeParams = VisitTypeParamListContent(context.typeParamList());

        var (fields, methods) = VisitDeclareInterfaceMembers(context.declareInterfaceMember());

        var ifaceModDecl = new InterfaceDecl(NewNodeID, SpanFromCtx(context), name, baseInterfaces, fields, methods, isDeclare: true) { IsContract = IsContractKeyword(context.interfaceKeyword()) };
        ifaceModDecl.TypeParams = typeParams;
        ifaceModDecl.BaseInterfaceTypeArgs = baseInterfaceTypeArgs;
        ifaceModDecl.Annotations = VisitAnnotationListContent(context.annotationList());
        return ifaceModDecl;
    }

    /// <summary>
    /// Lowers the members of an interface in a declaration file, which are fields and method
    /// signatures only.
    /// </summary>
    private (List<InterfaceFieldNode> Fields, List<InterfaceMethodNode> Methods) VisitDeclareInterfaceMembers(
        NebraParser.DeclareInterfaceMemberContext[] members)
    {
        var fields = new List<InterfaceFieldNode>();
        var methods = new List<InterfaceMethodNode>();

        foreach (var member in members)
        {
            switch (member)
            {
                case NebraParser.DeclareInterfaceFieldMemberContext field:
                {
                    var fieldName = NameRefFromField(field.fieldName());
                    var typeAnn = TypeOf(field.typeAnnotation()?.typeExpr());
                    var fnode = new InterfaceFieldNode(fieldName, typeAnn, SpanFromCtx(field));
                    fnode.Annotations = VisitAnnotationListContent(field.annotationList());
                    fields.Add(fnode);
                    break;
                }
                case NebraParser.DeclareInterfaceMethodMemberContext method:
                {
                    var methodName = NameRefFromMember(method.memberName());
                    var (parameters, returnType) = VisitFuncSignatureContent(method.funcSignature());
                    var imNode = new InterfaceMethodNode(methodName, parameters, returnType, method.ASYNC() != null, SpanFromCtx(method))
                    {
                        IsMethod = IsMethodKind(method.interfaceMemberKind())
                    };
                    imNode.TypeParams = VisitTypeParamListContent(method.funcSignature().typeParamList());
                    imNode.Annotations = VisitAnnotationListContent(method.annotationList());
                    methods.Add(imNode);
                    break;
                }
            }
        }

        return (fields, methods);
    }

    public override Node VisitClassDecl(NebraParser.ClassDeclContext context)
    {
        var name = NameRefFromTerm(context.NAME());
        var classRefs = context.classRef();

        NameRef? baseClass = null;
        var baseClassTypeArgs = new List<TypeArgRef>();
        var interfaces = new List<NameRef>();
        var interfaceTypeArgs = new List<List<TypeArgRef>>();

        var refIdx = 0;
        if (context.EXTENDS() != null && classRefs.Length > refIdx)
        {
            var (bcName, bcArgs) = VisitClassRefContent(classRefs[refIdx]);
            baseClass = bcName;
            baseClassTypeArgs = bcArgs;
            refIdx++;
        }

        if (context.IMPLEMENTS() != null)
        {
            for (var i = refIdx; i < classRefs.Length; i++)
            {
                var (iName, iArgs) = VisitClassRefContent(classRefs[i]);
                interfaces.Add(iName);
                interfaceTypeArgs.Add(iArgs);
            }
        }

        var typeParams = VisitTypeParamListContent(context.typeParamList());

        var fields = new List<ClassFieldNode>();
        var methods = new List<ClassMethodNode>();
        var constructors = new List<ClassConstructorNode>();
        var accessors = new List<ClassAccessorNode>();

        var members = context.classMember();
        foreach (var (index, member) in members.Index())
        {
            switch (member)
            {
                case NebraParser.ClassFieldMemberContext field when IsModifierOfOtherLanguage(field, context):
                    break;
                case NebraParser.ClassFieldMemberContext field when index + 1 < members.Length && NameOfAccessorCalledConstructor(field, members[index + 1]) != null:
                    break;
                case NebraParser.ClassConstructorMemberContext named when index > 0 && NameOfAccessorCalledConstructor(members[index - 1], named) is { } keyword:
                {
                    var (parameters, returnType, body, ret) = VisitFuncBodyContent(named.funcBody());
                    var rejected = RejectTypeParams(named.funcBody().typeParamList(), "a getter or setter");
                    var kind = ResolveAccessorKind(keyword.GetText(), keyword, parameters);
                    accessors.Add(new ClassAccessorNode(kind, new NameRef("constructor", SpanFromTerm(named.CONSTRUCTOR())), parameters, returnType, body, ret, false, SpanFromCtx(named))
                    {
                        TypeParams = rejected,
                        Annotations = VisitAnnotationListContent(((NebraParser.ClassFieldMemberContext)members[index - 1]).annotationList()),
                    });
                    break;
                }
                case NebraParser.ClassFieldMemberContext field:
                {
                    var isLocal = field.LOCAL() != null;
                    var isStatic = field.STATIC() != null;
                    var isProtected = field.PROTECTED() != null;
                    var declared = field.classField();
                    var fieldName = declared.nameAfterValue() is { } fieldMember ? NameInClass(NameRefFromMember(fieldMember), "field") : NameRefFromTerm(declared.NAME());
                    var typeAnn = VisitTypeAnnotationOpt(declared.typeAnnotation());
                    var defaultValue = declared.expr() != null ? ExpressionOf(declared.expr()) : null;
                    var fieldNode = new ClassFieldNode(fieldName, typeAnn, defaultValue, isLocal, isStatic, isProtected, SpanFromCtx(field));
                    fieldNode.Annotations = VisitAnnotationListContent(field.annotationList());
                    fields.Add(fieldNode);
                    break;
                }
                case NebraParser.ClassMethodMemberContext method:
                {
                    var isLocal = method.LOCAL() != null;
                    var isStatic = method.STATIC() != null;
                    var isAsync = method.ASYNC() != null;
                    var isProtected = method.PROTECTED() != null;
                    var isOverride = method.OVERRIDE() != null;
                    var methodName = MethodName(method.memberName());
                    if (methodName.Name == "constructor" && !isOverride) diag.Report(methodName.Span, DiagnosticCode.WarnMethodCalledConstructor);
                    var (parameters, returnType, body, ret) = VisitFuncBodyContent(method.funcBody());
                    var regMethodTypeParams = VisitTypeParamListContent(method.funcBody().typeParamList());
                    var regMethodNode = new ClassMethodNode(methodName, parameters, returnType, body, ret, isLocal, isStatic, isAsync, isProtected, isOverride, false, SpanFromCtx(method));
                    regMethodNode.TypeParams = regMethodTypeParams;
                    regMethodNode.Annotations = VisitAnnotationListContent(method.annotationList());
                    methods.Add(regMethodNode);
                    break;
                }
                case NebraParser.ClassAbstractMethodMemberContext absMethod:
                {
                    var isProtected = absMethod.PROTECTED() != null;
                    var isAsync = absMethod.ASYNC() != null;
                    var methodName = MethodName(absMethod.memberName());
                    var (parameters, returnType) = VisitFuncSignatureContent(absMethod.funcSignature());
                    var absMethodTypeParams = VisitTypeParamListContent(absMethod.funcSignature().typeParamList());
                    var absMethodNode = new ClassMethodNode(methodName, parameters, returnType, [], null, false, false, isAsync, isProtected, false, true, SpanFromCtx(absMethod));
                    absMethodNode.TypeParams = absMethodTypeParams;
                    absMethodNode.Annotations = VisitAnnotationListContent(absMethod.annotationList());
                    methods.Add(absMethodNode);
                    break;
                }
                case NebraParser.ClassConstructorMemberContext ctor:
                {
                    var (parameters, _, body, ret) = VisitFuncBodyContent(ctor.funcBody());
                    var rejected = RejectTypeParams(ctor.funcBody().typeParamList(), "a constructor");
                    var constructor = new ClassConstructorNode(new NameRef("constructor", SpanFromTerm(ctor.CONSTRUCTOR())), parameters, body, ret, SpanFromCtx(ctor)) { IsLocal = ctor.LOCAL() != null, TypeParams = rejected };
                    constructor.Annotations = VisitAnnotationListContent(ctor.annotationList());
                    constructors.Add(constructor);
                    break;
                }
                case NebraParser.ClassAccessorMemberContext accessor:
                {
                    var isOverride = accessor.OVERRIDE() != null;
                    var kindName = accessor.NAME().GetText();
                    var propName = NameRefFromMember(accessor.memberName());
                    var (parameters, returnType, body, ret) = VisitFuncBodyContent(accessor.funcBody());
                    var kind = ResolveAccessorKind(kindName, accessor.NAME(), parameters);
                    var rejected = RejectTypeParams(accessor.funcBody().typeParamList(), "a getter or setter");
                    var accNode = new ClassAccessorNode(kind, propName, parameters, returnType, body, ret, isOverride, SpanFromCtx(accessor)) { TypeParams = rejected };
                    accNode.Annotations = VisitAnnotationListContent(accessor.annotationList());
                    accessors.Add(accNode);
                    break;
                }
                case NebraParser.ClassOperatorMemberContext opMember:
                {
                    var (parameters, returnType, body, ret) = VisitFuncBodyContent(opMember.funcBody());
                    if (!IsOperator(opMember.operatorKeyword(), opMember.operatorSymbol())) break;
                    var rejected = RejectTypeParams(opMember.funcBody().typeParamList(), "an operator");
                    var symText = opMember.operatorSymbol().GetText();
                    var metaName = OperatorSymbolToMetamethod(symText, parameters.Count, out var diagMsg);
                    if (metaName == null)
                    {
                        diag.Report(SpanFromCtx(opMember.operatorSymbol()), Diagnostics.DiagnosticCode.ErrInvalidOperator, diagMsg ?? symText);
                        break;
                    }
                    var opNameRef = NameRefFromText(metaName, SpanFromCtx(opMember.operatorSymbol()));
                    var opMethodNode = new ClassMethodNode(
                        opNameRef, parameters, returnType, body, ret,
                        isLocal: false, isStatic: false, isAsync: false,
                        isProtected: false, isOverride: false, isAbstract: false,
                        SpanFromCtx(opMember), isOperator: true, operatorSymbol: symText) { TypeParams = rejected };
                    opMethodNode.Annotations = VisitAnnotationListContent(opMember.annotationList());
                    methods.Add(opMethodNode);
                    break;
                }
            }
        }

        var isClassAbstract = context.ABSTRACT() != null;
        var regularDecl = new ClassDecl(NewNodeID, SpanFromCtx(context), name, baseClass, interfaces, fields, methods, constructors, accessors, isAbstract: isClassAbstract);
        regularDecl.TypeParams = typeParams;
        regularDecl.IsSealed = IsSealedModifier(context.classModifier());
        regularDecl.BaseClassTypeArgs = baseClassTypeArgs;
        regularDecl.InterfaceTypeArgs = interfaceTypeArgs;
        regularDecl.Annotations = VisitAnnotationListContent(context.annotationList());
        return regularDecl;
    }

    public override Node VisitExtendDecl(NebraParser.ExtendDeclContext context)
    {
        // typeExpr is null when the extend head failed to parse (e.g. `extend function`);
        // keep a null target and let later passes report the error without crashing.
        var target = context.typeExpr() != null ? TypeOf(context.typeExpr()) : null!;
        var members = new List<ExtensionMethodNode>();
        foreach (var member in context.extendMethod())
        {
            var node = member switch
            {
                NebraParser.ExtendFunctionMemberContext function => ExtensionFunction(function.annotationList(),
                    function.ASYNC() != null, function.memberName(), VisitFuncBodyContent(function.funcBody()), function.funcBody().typeParamList(), function),
                NebraParser.ExtendGetterMemberContext getter => ExtensionGetter(getter.annotationList(),
                    getter.NAME(), getter.memberName(), VisitFuncBodyContent(getter.funcBody()), getter.funcBody().typeParamList(), getter),
                NebraParser.ExtendOperatorMemberContext op => ExtensionOperator(op.annotationList(),
                    op.operatorKeyword(), op.operatorSymbol(), VisitFuncBodyContent(op.funcBody()), op.funcBody().typeParamList(), op),
                _ => null,
            };
            if (node != null) members.Add(node);
        }

        return new ExtendDecl(NewNodeID, SpanFromCtx(context), target, members)
        {
            Annotations = VisitAnnotationListContent(context.annotationList())
        };
    }

    public override Node VisitModuleDeclareExtend(NebraParser.ModuleDeclareExtendContext context)
    {
        var target = context.typeExpr() != null ? TypeOf(context.typeExpr()) : null!;
        var members = new List<ExtensionMethodNode>();
        foreach (var member in context.declareExtendMethod())
        {
            var node = member switch
            {
                NebraParser.DeclareExtendFunctionMemberContext function => ExtensionFunction(function.annotationList(),
                    function.ASYNC() != null, function.memberName(), Signature(function.funcSignature()), function.funcSignature().typeParamList(), function),
                NebraParser.DeclareExtendGetterMemberContext getter => ExtensionGetter(getter.annotationList(),
                    getter.NAME(), getter.memberName(), Signature(getter.funcSignature()), getter.funcSignature().typeParamList(), getter),
                NebraParser.DeclareExtendOperatorMemberContext op => ExtensionOperator(op.annotationList(),
                    op.operatorKeyword(), op.operatorSymbol(), Signature(op.funcSignature()), op.funcSignature().typeParamList(), op),
                _ => null,
            };
            if (node != null) members.Add(node);
        }

        return new ExtendDecl(NewNodeID, SpanFromCtx(context), target, members, true)
        {
            Annotations = VisitAnnotationListContent(context.annotationList())
        };
    }

    private (List<Parameter> Parameters, TypeRef? ReturnType, List<Stmt> Body, ReturnStmt? Return) Signature(NebraParser.FuncSignatureContext signature)
    {
        var (parameters, returnType) = VisitFuncSignatureContent(signature);
        return (parameters, returnType, [], null);
    }

    private ExtensionMethodNode ExtensionFunction(NebraParser.AnnotationListContext annotations, bool isAsync,
        NebraParser.MemberNameContext name, (List<Parameter> Parameters, TypeRef? ReturnType, List<Stmt> Body, ReturnStmt? Return) function,
        NebraParser.TypeParamListContext? typeParams, ParserRuleContext context)
    {
        return new ExtensionMethodNode(NameRefFromMember(name), function.Parameters, function.ReturnType, function.Body,
            function.Return, isAsync, SpanFromCtx(context))
        {
            TypeParams = VisitTypeParamListContent(typeParams),
            Annotations = VisitAnnotationListContent(annotations),
        };
    }

    private ExtensionMethodNode? ExtensionGetter(NebraParser.AnnotationListContext annotations,
        Antlr4.Runtime.Tree.ITerminalNode kind, NebraParser.MemberNameContext name,
        (List<Parameter> Parameters, TypeRef? ReturnType, List<Stmt> Body, ReturnStmt? Return) getter,
        NebraParser.TypeParamListContext? typeParams, ParserRuleContext context)
    {
        var rejected = RejectTypeParams(typeParams, "a getter");
        if (ResolveAccessorKind(kind.GetText(), kind, getter.Parameters) == AccessorKind.Setter)
        {
            diag.Report(SpanFromTerm(kind), Diagnostics.DiagnosticCode.ErrExtensionSetter, name.GetText());
            return null;
        }

        return new ExtensionMethodNode(NameRefFromMember(name), getter.Parameters, getter.ReturnType, getter.Body,
            getter.Return, false, SpanFromCtx(context))
        {
            TypeParams = rejected,
            Annotations = VisitAnnotationListContent(annotations),
            Kind = ExtensionMemberKind.Getter,
        };
    }

    private ExtensionMethodNode? ExtensionOperator(NebraParser.AnnotationListContext annotations,
        NebraParser.OperatorKeywordContext keyword, NebraParser.OperatorSymbolContext symbol,
        (List<Parameter> Parameters, TypeRef? ReturnType, List<Stmt> Body, ReturnStmt? Return) op,
        NebraParser.TypeParamListContext? typeParams, ParserRuleContext context)
    {
        if (!IsOperator(keyword, symbol)) return null;
        var rejected = RejectTypeParams(typeParams, "an operator");

        var metamethod = OperatorSymbolToMetamethod(symbol.GetText(), op.Parameters.Count, out var message);
        if (metamethod == null)
        {
            diag.Report(SpanFromCtx(symbol), Diagnostics.DiagnosticCode.ErrInvalidOperator, message ?? symbol.GetText());
            return null;
        }

        return new ExtensionMethodNode(NameRefFromText(metamethod, SpanFromCtx(symbol)), op.Parameters, op.ReturnType,
            op.Body, op.Return, false, SpanFromCtx(context))
        {
            TypeParams = rejected,
            Annotations = VisitAnnotationListContent(annotations),
            Kind = ExtensionMemberKind.Operator,
        };
    }

    public override Node VisitInterfaceDecl(NebraParser.InterfaceDeclContext context)
    {
        var name = NameRefFromTerm(context.NAME());
        var classRefs = context.classRef();

        var baseInterfaces = new List<NameRef>();
        var baseInterfaceTypeArgs = new List<List<TypeArgRef>>();
        if (context.EXTENDS() != null)
        {
            foreach (var cr in classRefs)
            {
                var (iName, iArgs) = VisitClassRefContent(cr);
                baseInterfaces.Add(iName);
                baseInterfaceTypeArgs.Add(iArgs);
            }
        }

        var typeParams = VisitTypeParamListContent(context.typeParamList());

        var fields = new List<InterfaceFieldNode>();
        var methods = new List<InterfaceMethodNode>();

        foreach (var member in context.interfaceMember())
        {
            switch (member)
            {
                case NebraParser.InterfaceFieldMemberContext field:
                {
                    var fieldName = NameRefFromField(field.fieldName());
                    var typeAnn = TypeOf(field.typeAnnotation()?.typeExpr());
                    var ifaceField = new InterfaceFieldNode(fieldName, typeAnn, SpanFromCtx(field));
                    ifaceField.Annotations = VisitAnnotationListContent(field.annotationList());
                    fields.Add(ifaceField);
                    break;
                }
                case NebraParser.InterfaceMethodMemberContext method:
                {
                    var isAsync = method.ASYNC() != null;
                    var methodName = NameRefFromMember(method.memberName());
                    var (parameters, returnType) = VisitFuncSignatureContent(method.funcSignature());
                    var imTypeParams = VisitTypeParamListContent(method.funcSignature().typeParamList());
                    var imNode = new InterfaceMethodNode(methodName, parameters, returnType, isAsync, SpanFromCtx(method))
                    {
                        IsMethod = IsMethodKind(method.interfaceMemberKind())
                    };
                    imNode.TypeParams = imTypeParams;
                    imNode.Annotations = VisitAnnotationListContent(method.annotationList());
                    methods.Add(imNode);
                    break;
                }
                case NebraParser.InterfaceDefaultMethodMemberContext method:
                {
                    var isAsync = method.ASYNC() != null;
                    var methodName = NameRefFromMember(method.memberName());
                    var (parameters, returnType, body, ret) = VisitFuncBodyContent(method.funcBody());
                    var imTypeParams = VisitTypeParamListContent(method.funcBody().typeParamList());
                    var imNode = new InterfaceMethodNode(methodName, parameters, returnType, isAsync,
                        SpanFromCtx(method), body, ret)
                    {
                        IsMethod = IsMethodKind(method.interfaceMemberKind())
                    };
                    imNode.TypeParams = imTypeParams;
                    imNode.Annotations = VisitAnnotationListContent(method.annotationList());
                    methods.Add(imNode);
                    break;
                }
            }
        }

        var ifaceRegular = new InterfaceDecl(NewNodeID, SpanFromCtx(context), name, baseInterfaces, fields, methods) { IsContract = IsContractKeyword(context.interfaceKeyword()) };
        ifaceRegular.TypeParams = typeParams;
        ifaceRegular.BaseInterfaceTypeArgs = baseInterfaceTypeArgs;
        ifaceRegular.Annotations = VisitAnnotationListContent(context.annotationList());
        return ifaceRegular;
    }
}
