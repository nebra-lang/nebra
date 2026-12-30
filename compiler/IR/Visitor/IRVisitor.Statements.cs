namespace Nebra.IR;

internal partial class IRVisitor
{
    #region Delegating stmt alternatives

    public override Node VisitEmptyStat(NebraParser.EmptyStatContext context) => null!;

    public override Node VisitAssignStat(NebraParser.AssignStatContext context)
    {
        var targets = context.varList().var().Select(v => ExpressionOf(v)).ToList();
        var values = context.exprList().expr().Select(e => ExpressionOf(e)).ToList();
        return new AssignStmt(NewNodeID, SpanFromCtx(context), targets, values);
    }

    public override Node VisitFunctionCallStat(NebraParser.FunctionCallStatContext context)
        => new ExprStmt(NewNodeID, SpanFromCtx(context), ExpressionOf(context.functionCall()));

    public override Node VisitAwaitStat(NebraParser.AwaitStatContext context)
    {
        var span = SpanFromCtx(context);
        return new ExprStmt(NewNodeID, span, new AwaitExpr(NewNodeID, span, ExpressionOf(context.expr())));
    }

    public override Node VisitNewStat(NebraParser.NewStatContext context)
    {
        var className = NameRefFromTerm(context.NAME());
        var args = context.exprList()?.expr().Select(e => ExpressionOf(e)).ToList() ?? [];
        var span = SpanFromCtx(context);
        return new ExprStmt(NewNodeID, span,
            new NewExpr(NewNodeID, span, className, args));
    }

    public override Node VisitIncDecStat_(NebraParser.IncDecStat_Context context) => Visit(context.incDecStat());

    public override Node VisitPostIncStat(NebraParser.PostIncStatContext context)
        => new ExprStmt(NewNodeID, SpanFromCtx(context),
            new IncDecExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.var()), isPre: false, isIncrement: true));

    public override Node VisitPostDecStat(NebraParser.PostDecStatContext context)
        => new ExprStmt(NewNodeID, SpanFromCtx(context),
            new IncDecExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.var()), isPre: false, isIncrement: false));

    public override Node VisitPreIncStat(NebraParser.PreIncStatContext context)
        => new ExprStmt(NewNodeID, SpanFromCtx(context),
            new IncDecExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.var()), isPre: true, isIncrement: true));

    public override Node VisitPreDecStat(NebraParser.PreDecStatContext context)
        => new ExprStmt(NewNodeID, SpanFromCtx(context),
            new IncDecExpr(NewNodeID, SpanFromCtx(context), ExpressionOf(context.var()), isPre: true, isIncrement: false));

    public override Node VisitLabelStat(NebraParser.LabelStatContext context) => Visit(context.label());
    public override Node VisitBreakStat(NebraParser.BreakStatContext context)
    {
        var depth = 1;
        if (context.INT() != null && int.TryParse(context.INT().GetText(), out var d)) depth = d;
        return new BreakStmt(NewNodeID, SpanFromCtx(context), depth);
    }

    public override Node VisitContinueStat(NebraParser.ContinueStatContext context)
        => new ContinueStmt(NewNodeID, SpanFromCtx(context));

    public override Node VisitDeferStat_(NebraParser.DeferStat_Context context) => Visit(context.deferStat());

    public override Node VisitDeferCallStat(NebraParser.DeferCallStatContext context)
        => new DeferStmt(NewNodeID, SpanFromCtx(context), ExpressionOf(context.functionCall()), null);

    public override Node VisitDeferBlockStat(NebraParser.DeferBlockStatContext context)
    {
        var body = VisitBranchBlock(context.doBlock().block());
        return new DeferStmt(NewNodeID, SpanFromCtx(context), null, body);
    }

    public override Node VisitGuardStat_(NebraParser.GuardStat_Context context) => Visit(context.guardStat());

    public override Node VisitGuardStat(NebraParser.GuardStatContext context)
    {
        var exprs = context.expr();
        var condition = ExpressionOf(exprs.ElementAtOrDefault(0));
        Expr? elseExpr = exprs.Length > 1 ? ExpressionOf(exprs[1]) : null;
        return new GuardStmt(NewNodeID, SpanFromCtx(context), condition, elseExpr);
    }
    public override Node VisitTryStat_(NebraParser.TryStat_Context context) => Visit(context.tryStat());

    public override Node VisitTryStat(NebraParser.TryStatContext context)
    {
        var blocks = context.block();
        var body = VisitBranchBlock(blocks[0]);
        var next = 1;

        CatchClause? catchClause = null;
        if (context.CATCH() != null)
        {
            var name = context.NAME() != null ? NameRefFromTerm(context.NAME()) : null;
            var catchBlock = blocks[next++];
            catchClause = new CatchClause(NewNodeID, SpanFromCtx(catchBlock), name, VisitBranchBlock(catchBlock));
        }

        var finallyBody = context.FINALLY() != null ? VisitBranchBlock(blocks[next]) : null;
        return new TryStmt(NewNodeID, SpanFromCtx(context), body, catchClause, finallyBody);
    }

    public override Node VisitGotoStat(NebraParser.GotoStatContext context) => new GotoStmt(NewNodeID, SpanFromCtx(context), NameRefFromTerm(context.NAME()));
    public override Node VisitDoStat(NebraParser.DoStatContext context) => Visit(context.doBlock());
    public override Node VisitWhileStat(NebraParser.WhileStatContext context) => Visit(context.whileLoop());
    public override Node VisitRepeatStat(NebraParser.RepeatStatContext context) => Visit(context.repeatLoop());
    public override Node VisitIfStat_(NebraParser.IfStat_Context context) => Visit(context.ifStat());
    public override Node VisitNumericForStat(NebraParser.NumericForStatContext context) => Visit(context.numericFor());
    public override Node VisitGenericForStat(NebraParser.GenericForStatContext context) => Visit(context.genericFor());
    public override Node VisitFunctionDeclStat(NebraParser.FunctionDeclStatContext context) => Visit(context.functionDecl());
    public override Node VisitLocalFunctionDeclStat(NebraParser.LocalFunctionDeclStatContext context) => Visit(context.localFunctionDecl());
    public override Node VisitLocalDeclStat(NebraParser.LocalDeclStatContext context) => Visit(context.localDecl());

    public override Node VisitEnumDeclStat(NebraParser.EnumDeclStatContext context) => Visit(context.enumDecl());
    public override Node VisitImportStat_(NebraParser.ImportStat_Context context) => Visit(context.importStat());
    public override Node VisitExportStat_(NebraParser.ExportStat_Context context) => Visit(context.exportStat());
    public override Node VisitDeclareStat_(NebraParser.DeclareStat_Context context) => Visit(context.declareStat());
    public override Node VisitMatchStat_(NebraParser.MatchStat_Context context) => Visit(context.matchStat());
    public override Node VisitClassDeclStat(NebraParser.ClassDeclStatContext context) => Visit(context.classDecl());

    public override Node VisitSuperCallStat(NebraParser.SuperCallStatContext context)
    {
        var args = context.exprList()?.expr().Select(e => ExpressionOf(e)).ToList() ?? [];
        return new ExprStmt(NewNodeID, SpanFromCtx(context), new SuperCallExpr(NewNodeID, SpanFromCtx(context), args));
    }
    public override Node VisitInterfaceDeclStat(NebraParser.InterfaceDeclStatContext context) => Visit(context.interfaceDecl());

    public override Node VisitExtendDeclStat(NebraParser.ExtendDeclStatContext context) => Visit(context.extendDecl());

    public override Node VisitMatchStat(NebraParser.MatchStatContext context)
    {
        var scrutinee = ExpressionOf(context.expr());
        var arms = context.matchArm().Select(VisitMatchArmNode).ToList();
        return new MatchStmt(NewNodeID, SpanFromCtx(context), scrutinee, arms);
    }

    public override Node VisitMatchExprExpr(NebraParser.MatchExprExprContext context) => Visit(context.matchExpr());

    public override Node VisitMatchExpr(NebraParser.MatchExprContext context)
    {
        var scrutinee = ExpressionOf(context.expr());
        var arms = context.matchExprArm().Select(VisitMatchExprArmNode).ToList();
        return new MatchExpr(NewNodeID, SpanFromCtx(context), scrutinee, arms);
    }

    private MatchArm VisitMatchArmNode(NebraParser.MatchArmContext ctx)
    {
        var pattern = VisitMatchPatternNode(ctx.matchPattern());
        var guard = ctx.WHEN() != null ? ExpressionOf(ctx.expr()) : null;
        var (body, ret) = VisitBlockContent(ctx.block());
        if (ret != null) body.Add(ret);
        return new MatchArm(pattern, guard, body, SpanFromCtx(ctx));
    }


    private MatchExprArm VisitMatchExprArmNode(NebraParser.MatchExprArmContext ctx)
    {
        var pattern = VisitMatchPatternNode(ctx.matchPattern());
        var exprs = ctx.expr();
        Expr? guard = null;
        if (ctx.WHEN() != null)
        {
            guard = ExpressionOf(exprs.ElementAtOrDefault(0));
        }
        var value = exprs.Length > (guard != null ? 1 : 0)
            ? ExpressionOf(exprs[^1])
            : new NilLiteralExpr(NewNodeID, SpanFromCtx(ctx));
        return new MatchExprArm(pattern, guard, value, SpanFromCtx(ctx));
    }

    private MatchPattern VisitMatchPatternNode(NebraParser.MatchPatternContext ctx)
    {
        if (ctx is NebraParser.BindingPatternContext bp)
        {
            var name = NameRefFromTerm(bp.NAME());
            var typeRef = TypeOf(bp.typeAnnotation()?.typeExpr());
            return new MatchPattern(MatchPatternKind.TypeBinding, null, typeRef, name, SpanFromCtx(ctx));
        }

        if (ctx is not NebraParser.ValuePatternContext vp)
            return new MatchPattern(MatchPatternKind.Value, null, null, null, SpanFromCtx(ctx));

        var expr = ExpressionOf(vp.expr());
        if (expr is NameExpr ne && ne.Name.Name == "_")
            return new MatchPattern(MatchPatternKind.Wildcard, null, null, null, SpanFromCtx(ctx));

        return new MatchPattern(MatchPatternKind.Value, expr, null, null, SpanFromCtx(ctx));
    }

    #endregion

    public override Node VisitDoBlock(NebraParser.DoBlockContext context)
    {
        var body = VisitBranchBlock(context.block());
        return new DoBlockStmt(NewNodeID, SpanFromCtx(context), body);
    }

    public override Node VisitWhileLoop(NebraParser.WhileLoopContext context)
    {
        var condition = ExpressionOf(context.expr());
        var body = VisitBranchBlock(context.block());
        return new WhileStmt(NewNodeID, SpanFromCtx(context), condition, body);
    }

    public override Node VisitRepeatLoop(NebraParser.RepeatLoopContext context)
    {
        var body = VisitBranchBlock(context.block());
        var condition = ExpressionOf(context.expr());
        return new RepeatStmt(NewNodeID, SpanFromCtx(context), body, condition);
    }

    public override Node VisitIfStat(NebraParser.IfStatContext context)
    {
        var condition = ExpressionOf(context.expr());
        var body = VisitBranchBlock(context.block());

        var elseIfs = context.elseIfClause().Select(eic =>
        {
            var eifCond = ExpressionOf(eic.expr());
            var eifBody = VisitBranchBlock(eic.block());
            return new ElseIfClause(eifCond, eifBody, SpanFromCtx(eic));
        }).ToList();

        List<Stmt>? elseBody = null;
        if (context.elseClause() != null)
        {
            elseBody = VisitBranchBlock(context.elseClause().block());
        }

        return new IfStmt(NewNodeID, SpanFromCtx(context), condition, body, elseIfs, elseBody);
    }

    /// <summary>
    /// Walks a block context the way control-flow branches need it: the
    /// trailing <c>return</c> (which Lua's grammar treats as block-terminator)
    /// is folded into the regular statement list so it survives codegen. Bare
    /// <see cref="VisitBlockContent"/> drops it because top-level scripts and
    /// function bodies model the return separately.
    /// </summary>
    private List<Stmt> VisitBranchBlock(NebraParser.BlockContext ctx)
    {
        var (body, ret) = VisitBlockContent(ctx);
        if (ret != null) body.Add(ret);
        return body;
    }

    public override Node VisitNumericFor(NebraParser.NumericForContext context)
    {
        var exprs = context.expr();
        var start = ExpressionOf(exprs.ElementAtOrDefault(0));
        var limit = ExpressionOf(exprs.ElementAtOrDefault(1));
        Expr? step = exprs.Length > 2 ? ExpressionOf(exprs[2]) : null;
        var body = VisitBranchBlock(context.block());
        return new NumericForStmt(NewNodeID, SpanFromCtx(context), NameRefFromTerm(context.NAME()), start, limit, step, body);
    }

    public override Node VisitGenericFor(NebraParser.GenericForContext context)
    {
        var varNames = context.nameList().NAME().Select(NameRefFromTerm).ToList();
        var iterators = context.exprList().expr().Select(e => ExpressionOf(e)).ToList();
        var body = VisitBranchBlock(context.block());
        return new GenericForStmt(NewNodeID, SpanFromCtx(context), varNames, iterators, body);
    }

    public override Node VisitLabel(NebraParser.LabelContext context)
        => new LabelStmt(NewNodeID, SpanFromCtx(context), NameRefFromTerm(context.NAME()));

    public override Node VisitReturnStat(NebraParser.ReturnStatContext context)
    {
        var values = context.exprList()?.expr().Select(e => ExpressionOf(e)).ToList() ?? [];
        return new ReturnStmt(NewNodeID, SpanFromCtx(context), values);
    }
    
    /// <summary>
    /// Reports an import or re-export whose <c>from</c> is misspelled. <c>from</c> is a contextual
    /// keyword, so the grammar accepts any identifier in its place.
    /// </summary>
    private void CheckFromKeyword(NebraParser.FromKeywordContext? keyword, NebraParser.StrContext? module)
    {
        if (keyword?.NAME() == null || module?.exception != null || TextOf(keyword.NAME()) is "from" or "") return;

        diag.Report(SpanFromTerm(keyword.NAME()), Diagnostics.DiagnosticCode.ErrUnexpectedToken,
            $"unexpected `{keyword.NAME().GetText()}`; the module is named after `from`");
    }

    /// <summary>
    /// Whether an import is written <c>import type</c>. <c>type</c> is a contextual keyword, so the
    /// grammar accepts any identifier in its place and anything else is reported here.
    /// </summary>
    private bool IsTypeImportModifier(NebraParser.ImportModifierContext? modifier, NebraParser.StrContext? module)
    {
        if (modifier == null || module == null || module.exception != null) return false;
        if (modifier.NAME().GetText() == "type") return true;

        diag.Report(SpanFromTerm(modifier.NAME()), Diagnostics.DiagnosticCode.ErrUnexpectedToken,
            $"unexpected `{modifier.NAME().GetText()}`; a type-only import is written `import type`");
        return false;
    }

    public override Node VisitImportFrom(NebraParser.ImportFromContext context)
    {
        CheckFromKeyword(context.fromKeyword(), context.str());
        var module = NameRefFromString(context.str());
        var body = context.importBody();

        var import = body switch
        {
            NebraParser.NamedImportContext named => new ImportStmt(NewNodeID, SpanFromCtx(context), ImportKind.Named,
                module)
            {
                Specifiers = named.importName().Select(name =>
                {
                    RejectKeywordAsVariable(name);
                    return Specifier(name);
                }).ToList()
            },
            NebraParser.DefaultImportContext def => new ImportStmt(NewNodeID, SpanFromCtx(context),
                ImportKind.Default, module)
            {
                Alias = NameRefFromTerm(def.NAME())
            },
            NebraParser.NamespaceImportContext ns => new ImportStmt(NewNodeID, SpanFromCtx(context),
                ImportKind.Namespace, module)
            {
                Alias = NameRefFromTerm(ns.NAME())
            },
            _ => throw new InvalidOperationException($"Unknown import body type: {body.GetType().Name}")
        };

        import.IsTypeImport = IsTypeImportModifier(context.importModifier(), context.str());
        return import;
    }

    public override Node VisitImportSideEffect(NebraParser.ImportSideEffectContext context)
        => new ImportStmt(NewNodeID, SpanFromCtx(context), ImportKind.SideEffect, NameRefFromString(context.str()));
    
    /// <summary>
    /// Merges the annotations written before an <c>export</c> onto the declaration it exports.
    /// Every other declaration form carries its annotations itself, so both orders are accepted
    /// and end up in the same place; the ones written after <c>export</c> keep their position at
    /// the front of the list.
    /// </summary>
    private void ApplyLeadingAnnotations(Decl decl, NebraParser.AnnotationListContext? annotationList)
    {
        if (annotationList == null) return;

        var leading = VisitAnnotationListContent(annotationList);
        if (leading.Count == 0) return;

        switch (decl)
        {
            case FunctionDecl fd: fd.Annotations.AddRange(leading); break;
            case LocalFunctionDecl lfd: lfd.Annotations.AddRange(leading); break;
            case LocalDecl ld: ld.Annotations.AddRange(leading); break;
            case EnumDecl ed: ed.Annotations.AddRange(leading); break;
            case ClassDecl cd: cd.Annotations.AddRange(leading); break;
            case InterfaceDecl id: id.Annotations.AddRange(leading); break;
            case DeclareFunctionDecl df: df.Annotations.AddRange(leading); break;
            case DeclareVariableDecl dv: dv.Annotations.AddRange(leading); break;
        }
    }

    public override Node VisitExportFunction(NebraParser.ExportFunctionContext context)
    {
        var decl = (Decl)Visit(context.functionDecl());
        ApplyLeadingAnnotations(decl, context.annotationList());
        return new ExportStmt(NewNodeID, SpanFromCtx(context), decl);
    }

    public override Node VisitExportLocalFunction(NebraParser.ExportLocalFunctionContext context)
    {
        var decl = (Decl)Visit(context.localFunctionDecl());
        ApplyLeadingAnnotations(decl, context.annotationList());
        return new ExportStmt(NewNodeID, SpanFromCtx(context), decl);
    }

    /// <summary>
    /// <c>export declare</c> says what the Lua module beside a declaration file provides. Code
    /// exports what it holds itself.
    /// </summary>
    public override Node VisitExportDeclare(NebraParser.ExportDeclareContext context)
    {
        var isDeclarationFile = PreparsedFile.IsDeclarationPath(filename);
        if (Visit(context.declareStat()) is not Decl decl) return null!;

        if (!isDeclarationFile || decl is DeclareModuleDecl)
        {
            var (message, help) = isDeclarationFile
                ? ("a `declare module` is not exported", "everything in it is what importing the module gives")
                : ("`export declare` belongs in a declaration file", "export the function, variable or class itself");
            diag.ReportWithHelp(SpanFromTerm(context.EXPORT()), Diagnostics.DiagnosticCode.ErrUnexpectedToken, help, null, message);
            return decl;
        }

        ApplyLeadingAnnotations(decl, context.annotationList());
        return new ExportStmt(NewNodeID, SpanFromCtx(context), decl);
    }

    public override Node VisitExportFrom(NebraParser.ExportFromContext context) => Visit(context.exportFromStat());

    public override Node VisitExportFromStat(NebraParser.ExportFromStatContext context)
    {
        CheckFromKeyword(context.fromKeyword(), context.str());
        return new ImportStmt(NewNodeID, SpanFromCtx(context), ImportKind.Named, NameRefFromString(context.str()))
        {
            IsReExport = true,
            Specifiers = context.importName().Select(Specifier).ToList()
        };
    }

    private ImportSpecifier Specifier(NebraParser.ImportNameContext name)
    {
        var alias = name.memberName(1);
        return new ImportSpecifier(NewNodeID, NameRefFromMember(name.memberName(0)), alias != null ? NameRefFromMember(alias) : null, SpanFromCtx(name));
    }

    /// <summary>Reports an import that would declare a variable named like a keyword, which a member of a module may be.</summary>
    private void RejectKeywordAsVariable(NebraParser.ImportNameContext name)
    {
        if (name.memberName().LastOrDefault() is not { } variable || variable.NAME() != null || variable.exception != null) return;

        var keyword = variable.GetText();
        diag.ReportWithHelp(SpanFromCtx(variable), Diagnostics.DiagnosticCode.ErrUnexpectedToken,
            $"`{keyword}` is a keyword and cannot be the name of a variable; import it under another one: `{name.memberName(0).GetText()} as other`", null, $"unexpected `{keyword}`");
    }

    public override Node VisitExportLocal(NebraParser.ExportLocalContext context)
    {
        var decl = (Decl)Visit(context.localDecl());
        ApplyLeadingAnnotations(decl, context.annotationList());
        return new ExportStmt(NewNodeID, SpanFromCtx(context), decl);
    }

    public override Node VisitExportEnum(NebraParser.ExportEnumContext context)
    {
        var decl = (Decl)Visit(context.enumDecl());
        ApplyLeadingAnnotations(decl, context.annotationList());
        return new ExportStmt(NewNodeID, SpanFromCtx(context), decl);
    }

    public override Node VisitExportClass(NebraParser.ExportClassContext context)
    {
        var decl = (Decl)Visit(context.classDecl());
        ApplyLeadingAnnotations(decl, context.annotationList());
        return new ExportStmt(NewNodeID, SpanFromCtx(context), decl);
    }

    public override Node VisitExportExtend(NebraParser.ExportExtendContext context)
    {
        var decl = (ExtendDecl)Visit(context.extendDecl());
        decl.Annotations.InsertRange(0, VisitAnnotationListContent(context.annotationList()));
        decl.IsExported = true;
        return decl;
    }

    public override Node VisitExportInterface(NebraParser.ExportInterfaceContext context)
    {
        var decl = (Decl)Visit(context.interfaceDecl());
        ApplyLeadingAnnotations(decl, context.annotationList());
        return new ExportStmt(NewNodeID, SpanFromCtx(context), decl);
    }
}
