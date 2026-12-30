using Antlr4.Runtime;
using Antlr4.Runtime.Misc;
using Antlr4.Runtime.Tree;
using Nebra.Diagnostics;
using Nebra.Syntax;

namespace Nebra.IR;

internal partial class IRVisitor
{
    private NodeID NewNodeID => nodeAlloc.Next();

    private TextSpan SpanFromCtx(ParserRuleContext ctx)
    {
        return TextSpan.Between(ctx.Start, ctx.Stop ?? ctx.Start, filename);
    }

    /// <summary>
    /// The expression written at <paramref name="context"/>. Where error recovery left it out or
    /// could not read it, a <see cref="MissingExpr"/> takes its place, so every node is complete.
    /// </summary>
    private Expr ExpressionOf(ParserRuleContext? context)
    {
        return (context == null ? null : Visit(context)) as Expr ?? new MissingExpr(NewNodeID, SpanOfMissing(context));
    }

    /// <summary>The type written at <paramref name="context"/>, or <c>any</c> where a syntax error left none.</summary>
    private TypeRef TypeOf(ParserRuleContext? context)
    {
        return (context == null ? null : Visit(context)) as TypeRef ?? new PrimitiveTypeRef(NewNodeID, SpanOfMissing(context), TypeKind.PrimitiveAny);
    }

    private TextSpan SpanOfMissing(ParserRuleContext? context)
    {
        return context?.Start == null ? new TextSpan(filename, 1, 1, 1, 1) : SpanFromCtx(context);
    }

    private TextSpan SpanFromTok(IToken tok) => TextSpan.Of(tok, filename);

    private TextSpan SpanFromTerm(ITerminalNode term) => TextSpan.Of(term, filename);

    /// <summary>
    /// The value of the string <paramref name="context"/>. Error recovery can leave the string out,
    /// such as the module of an unfinished import; the syntax error is reported already, so it is empty.
    /// </summary>
    private string ParseStringValue(NebraParser.StrContext? context)
    {
        if (context == null) return "";

        var text = context.GetText();
        switch (context)
        {
            case NebraParser.DoubleQuotedStrContext or NebraParser.SingleQuotedStrContext:
                TextScanner.EndOfString(text, 1, text[0], out var isClosed);
                return DecodeText(text, 1, isClosed ? text.Length - 1 : text.Length, false, context.Start);
            case NebraParser.LongStrContext:
                return StringEscapes.DecodeLong(text);
            default:
                return text;
        }
    }

    /// <summary>
    /// Decodes a range of the string <paramref name="text"/>, which is written at
    /// <paramref name="token"/>, and reports each invalid escape where it stands.
    /// </summary>
    private string DecodeText(string text, int start, int end, bool isInterpolated, IToken token)
    {
        return StringEscapes.Decode(text[start..end], isInterpolated, escape =>
        {
            var (line, column) = TextScanner.PositionOf(text, start + escape.Start, token.Line, token.Column);
            var span = new TextSpan(filename, line, column + 1, line, column + 1 + escape.End - escape.Start);
            diag.Report(span, DiagnosticCode.ErrInvalidEscape, escape.Message);
        });
    }

    /// <summary>Warns about each brace of the interpolated string <paramref name="text"/> that opens code nothing closes.</summary>
    private void ReportUnclosedInterpolations(string text, IToken token)
    {
        foreach (var brace in InterpolatedText.UnclosedBraces(text))
        {
            var (line, column) = TextScanner.PositionOf(text, brace, token.Line, token.Column);
            diag.Report(new TextSpan(filename, line, column + 1, line, column + 2), DiagnosticCode.WrnUnclosedInterpolation);
        }
    }

    private (string, TextSpan) ParseStringValueWithSpan(NebraParser.StrContext? ctx)
    {
        var value = ParseStringValue(ctx);
        var span = ctx != null ? SpanFromCtx(ctx) : TextSpan.Empty;
        return (value, span);
    }

    private NameRef NameRefFromString(NebraParser.StrContext? ctx)
    {
        var (value, span) = ParseStringValueWithSpan(ctx);
        return new NameRef(value, span);
    }
    
    private TypeRef? VisitTypeAnnotationOpt(NebraParser.TypeAnnotationContext? ctx)
    {
        if (ctx == null) return null;
        return TypeOf(ctx.typeExpr());
    }

    private (List<Stmt> body, ReturnStmt? ret) VisitBlockContent(NebraParser.BlockContext ctx)
    {
        var stmts = new List<Stmt>();
        if (ctx == null) return (stmts, null);
        var stmtCtxs = ctx.stmt();
        if (stmtCtxs == null) return (stmts, null);
        foreach (var stmt in stmtCtxs)
        {
            if (stmt == null) continue;
            if (VisitRecovered(stmt) is Stmt s) stmts.Add(s);
        }

        var ret = ctx.returnStat() is { } returned ? VisitRecovered(returned) as ReturnStmt : null;
        if (ctx.Parent is not NebraParser.ScriptContext) RecordImports(ctx, stmts);
        return (stmts, ret);
    }

    private void RecordImports(NebraParser.BlockContext block, List<Stmt> statements)
    {
        foreach (var import in statements.OfType<ImportStmt>().Where(import => !import.IsReExport))
            _nestedImports.Add(new NestedImport(import, statements, SpanFromCtx(block), _functionDepth > 0));
    }

    /// <summary>
    /// The node of a statement, or null when a syntax error, which is reported already, left out a
    /// part it cannot do without. The statements around it are kept.
    /// </summary>
    private Node? VisitRecovered(ParserRuleContext statement)
    {
        var depth = _depth;
        try
        {
            return Visit(statement);
        }
        catch (Exception exception) when (diag.HasErrors && exception is not NestingException)
        {
            _depth = depth;
            return null;
        }
    }

    private (List<Parameter> parameters, TypeRef? returnType, List<Stmt> body, ReturnStmt? ret) VisitFuncBodyContent(
        NebraParser.FuncBodyContext ctx)
    {
        var parameters = VisitParamListContent(ctx.paramList());
        var returnType = VisitFuncReturnOpt(ctx.funcReturn());
        _functionDepth++;
        var (body, ret) = VisitBlockContent(ctx.block());
        _functionDepth--;
        return (parameters, returnType, body, ret);
    }

    private (List<Parameter> parameters, TypeRef? returnType) VisitFuncSignatureContent(
        NebraParser.FuncSignatureContext ctx)
    {
        var parameters = VisitSignatureParamListContent(ctx.signatureParamList());
        var returnType = VisitFuncReturnOpt(ctx.funcReturn());
        return (parameters, returnType);
    }

    /// <summary>
    /// A function return is either a plain type or a type predicate <c>param is Type</c>
    /// (produces a <see cref="TypePredicateRef"/>).
    /// </summary>
    private TypeRef? VisitFuncReturnOpt(NebraParser.FuncReturnContext? ctx)
    {
        switch (ctx)
        {
            case null:
                return null;
            case NebraParser.PredicateReturnContext pr:
                return new TypePredicateRef(NewNodeID, SpanFromCtx(pr),
                    NameRefFromTerm(pr.NAME()), TypeOf(pr.typeExpr()));
            case NebraParser.PlainReturnContext pl:
                return TypeOf(pl.typeExpr());
            default:
                return null;
        }
    }

    private List<Parameter> VisitParamListContent(NebraParser.ParamListContext? ctx)
    {
        if (ctx == null) return [];

        switch (ctx)
        {
            case NebraParser.ParamListWithNamesContext withNames:
            {
                var result = withNames.param()
                    .Select(p => NamedParameter(p, NameRefFromTerm(p.NAME()), p.typeAnnotation(), p.expr(), p.annotationList())).ToList();
                if (withNames.varargParam() is { } rest) result.Add(VarargParameter(rest));
                return result;
            }
            case NebraParser.ParamListVarargContext vararg:
                return [VarargParameter(vararg.varargParam())];
            default:
                return [];
        }
    }

    private List<Parameter> VisitSignatureParamListContent(NebraParser.SignatureParamListContext? ctx)
    {
        if (ctx == null) return [];

        var result = ctx.signatureParam()
            .Select(p => NamedParameter(p, NameRefFromMember(p.memberName()), p.typeAnnotation(), p.expr(), p.annotationList())).ToList();
        if (ctx.varargParam() is { } rest) result.Add(VarargParameter(rest));
        return result;
    }

    private Parameter NamedParameter(ParserRuleContext ctx, NameRef name, NebraParser.TypeAnnotationContext? type,
        NebraParser.ExprContext? defaultValue, NebraParser.AnnotationListContext annotations)
    {
        return new Parameter(NewNodeID, name, VisitTypeAnnotationOpt(type), false, defaultValue != null ? ExpressionOf(defaultValue) : null, SpanFromCtx(ctx))
        {
            Annotations = VisitAnnotationListContent(annotations)
        };
    }

    private Parameter VarargParameter(NebraParser.VarargParamContext ctx)
    {
        var span = SpanFromCtx(ctx);
        var name = ctx.NAME() != null ? NameRefFromTerm(ctx.NAME()) : NameRefFromText("...", span);
        return new Parameter(NewNodeID, name, VisitTypeAnnotationOpt(ctx.typeAnnotation()), true, null, span);
    }

    private (List<NameRef> namePath, NameRef? methodName) VisitFuncNameContent(NebraParser.FuncNameContext ctx)
    {
        return SplitFuncName([NameRefFromTerm(ctx.NAME()), ..ctx.memberName().Select(NameRefFromMember)], ctx.COLON() != null);
    }

    /// <summary>
    /// The path of the function and the name behind the <c>:</c>. While the name is being typed any
    /// of them may be missing; the path has an empty name then, so it is never without one.
    /// </summary>
    private static (List<NameRef> namePath, NameRef? methodName) SplitFuncName(List<NameRef> names, bool isMethod)
    {
        if (names.Count == 0) return ([new NameRef("", TextSpan.Empty)], null);
        return isMethod && names.Count > 1 ? (names[..^1], names[^1]) : (names, null);
    }

    private List<AttribVar> VisitAttribNameListContent(NebraParser.AttribNameListContext ctx)
    {
        foreach (var attribute in ctx.attribName().Select(name => name.attrib()?.NAME()).OfType<ITerminalNode>().Where(name => TextOf(name) is not ("const" or "close" or "")))
            diag.Report(SpanFromTerm(attribute), DiagnosticCode.ErrUnknownAttribute, attribute.GetText());
        if (ctx.attribName().Where(name => name.attrib()?.NAME()?.GetText() == "close").Skip(1).FirstOrDefault() is { } second)
            diag.Report(SpanFromCtx(second), DiagnosticCode.ErrSeveralClosed, second.NAME().GetText());

        return ctx.attribName().Select(a => new AttribVar(
            NameRefFromTerm(a.NAME()),
            a.attrib()?.NAME()?.GetText(),
            VisitTypeAnnotationOpt(a.typeAnnotation()),
            SpanFromCtx(a)
        )).ToList();
    }

    /// <summary>
    /// Visits an <c>annotationList</c> grammar node and produces a list of <see cref="Annotation"/>
    /// IR nodes. Returns an empty list if the context is null or contains no annotations.
    /// </summary>
    private List<Annotation> VisitAnnotationListContent(NebraParser.AnnotationListContext? ctx)
    {
        if (ctx == null) return [];
        var result = new List<Annotation>();
        foreach (var a in ctx.annotation())
        {
            var name = NameRefFromTerm(a.NAME());
            var args = new List<AnnotationArg>();
            var argList = a.annotationArgList();
            if (argList != null)
            {
                foreach (var argCtx in argList.annotationArg())
                {
                    switch (argCtx)
                    {
                        case NebraParser.NamedAnnotationArgContext named:
                            args.Add(new AnnotationArg(
                                named.memberName().GetText(),
                                ExpressionOf(named.expr()),
                                SpanFromCtx(named)));
                            break;
                        case NebraParser.PositionalAnnotationArgContext positional:
                            args.Add(new AnnotationArg(
                                null,
                                ExpressionOf(positional.expr()),
                                SpanFromCtx(positional)));
                            break;
                    }
                }
            }
            result.Add(new Annotation(NewNodeID, SpanFromCtx(a), name, args));
        }
        return result;
    }

    private List<Expr> VisitArgsContent(NebraParser.ArgsContext ctx)
    {
        if (ctx is NebraParser.ParenArgsContext { Parent: NebraParser.CallSuffixContext } call)
            ReportCallOnNextLine(call);

        return ctx switch
        {
            NebraParser.ParenArgsContext paren =>
                paren.exprList()?.expr().Select(e => ExpressionOf(e)).ToList() ?? [],
            NebraParser.TableArgsContext table =>
                [ExpressionOf(table.tableConstructor())],
            NebraParser.StringArgsContext str =>
                [ExpressionOf(str.str())],
            _ => []
        };
    }

    /// <summary>Warns about a `(` that starts a line and so continues the statement above it, which Lua 5.1 rejects.</summary>
    private void ReportCallOnNextLine(NebraParser.ParenArgsContext call)
    {
        RuleContext node = call;
        while (node.Parent is ParserRuleContext parent && parent.GetChild(0) == node) node = parent;
        if (node.Parent is not ParserRuleContext owner) return;

        var before = owner.children[owner.children.IndexOf(node) - 1];
        var last = before is ParserRuleContext rule ? rule.Stop : ((ITerminalNode)before).Symbol;
        if (last.Line + last.Text.Count(character => character == '\n') < call.LPAREN().Symbol.Line)
            diag.Report(SpanFromTerm(call.LPAREN()), DiagnosticCode.WrnCallOnNextLine);
    }

    /// <summary>
    /// The chain of accesses and calls that starts with <paramref name="receiver"/>. A number literal,
    /// such as in <c>1.hour</c>, is kept in parentheses, the only form in which Lua lets a number be
    /// indexed or called on.
    /// </summary>
    private Expr BuildSuffixChain(ParserRuleContext receiver, ParserRuleContext[] suffixes)
    {
        Descend(suffixes.Length, receiver);
        var start = ExpressionOf(receiver);
        if (receiver is NebraParser.NumberContext) start = new ParenExpr(NewNodeID, start.Span, start);
        var result = suffixes.Aggregate(start, WrapWithSuffix);
        _depth -= suffixes.Length;
        return result;
    }

    private static ParserRuleContext[] SuffixesIn(NebraParser.SuffixContext[] suffixes)
        => [.. suffixes.Select(suffix => suffix.access() ?? (ParserRuleContext?)suffix.invocation()).OfType<ParserRuleContext>()];

    private static ParserRuleContext[] SuffixesBehind(ParserRuleContext receiver)
        => [.. ((ParserRuleContext)receiver.Parent).children.OfType<ParserRuleContext>().Where(child => child != receiver)];

    private Expr WrapWithSuffix(Expr obj, ParserRuleContext suffix)
    {
        TextSpan Span(ParserRuleContext ctx) => TextSpan.Combine(obj.Span, SpanFromCtx(ctx));

        return suffix switch
        {
            NebraParser.DotSuffixContext dot =>
                new DotAccessExpr(NewNodeID, Span(dot), obj, NameRefFromMember(dot.memberName())),
            NebraParser.OptDotSuffixContext odot =>
                new DotAccessExpr(NewNodeID, Span(odot), obj, NameRefFromMember(odot.memberName()), isOptional: true),
            NebraParser.IndexSuffixContext idx =>
                new IndexAccessExpr(NewNodeID, Span(idx), obj, ExpressionOf(idx.expr())),
            NebraParser.MethodCallSuffixContext call =>
                WrapWithSuffix(obj, call.methodCall()),
            NebraParser.MethodCallContext mc =>
                new MethodCallExpr(NewNodeID, Span(mc), obj, NameRefFromMember(mc.memberName()), VisitArgsContent(mc.args())),
            NebraParser.CallSuffixContext called =>
                new FunctionCallExpr(NewNodeID, Span(called), obj, VisitArgsContent(called.args())),
            NebraParser.OptCallSuffixContext optCall =>
                new FunctionCallExpr(NewNodeID, Span(optCall), obj, VisitArgsContent(optCall.args()), isOptional: true),
            NebraParser.NonNilSuffixContext nonNil =>
                new NonNilAssertExpr(NewNodeID, Span(nonNil), obj),
            _ => throw new InvalidOperationException($"Unknown suffix type: {suffix.GetType().Name}")
        };
    }

    /// <summary>
    /// The name a token spells. Error recovery can leave the token out, such as the name of a
    /// method written as a keyword; the syntax error is reported already, so the name is empty.
    /// </summary>
    private NameRef NameRefFromTerm(ITerminalNode? node)
    {
        return node == null ? new NameRef("", TextSpan.Empty) : new NameRef(TextOf(node), SpanFromTerm(node));
    }

    /// <summary>What the author wrote for <paramref name="context"/>, on one line, or <c>null</c> where a syntax error is reported in it.</summary>
    private static string? WrittenText(ParserRuleContext? context)
    {
        if (context?.Start is not { } first || context.Stop is not { } last || last.StopIndex < first.StartIndex || HasMissing(context)) return null;
        return string.Join(' ', first.InputStream.GetText(new Interval(first.StartIndex, last.StopIndex)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        static bool HasMissing(IParseTree tree) => tree is IErrorNode or ParserRuleContext { exception: not null } || Enumerable.Range(0, tree.ChildCount).Any(index => HasMissing(tree.GetChild(index)));
    }

    /// <summary>The text of <paramref name="node"/>, which is empty for a token the parser made up to go on behind a missing one.</summary>
    private static string TextOf(ITerminalNode node) => node.Symbol.TokenIndex < 0 ? "" : node.GetText();
    
    private NameRef NameRefFromMember(ParserRuleContext? member)
    {
        return member == null ? new NameRef("", TextSpan.Empty) : new NameRef(member.GetChild(0) is ITerminalNode written ? TextOf(written) : member.GetText(), SpanFromCtx(member));
    }

    /// <summary>
    /// The name of an interface or struct field, written as a name or as a string such as
    /// <c>"user:login"</c> for a key that is not one.
    /// </summary>
    private NameRef NameRefFromField(NebraParser.FieldNameContext field)
    {
        if (field.memberName() is { } member) return NameRefFromMember(member);
        if (Visit(field.str()) is StringLiteralExpr literal) return new NameRef(literal.Value, SpanFromCtx(field));

        diag.Report(SpanFromCtx(field), DiagnosticCode.ErrInterpolatedLiteralType);
        return new NameRef(field.GetText(), SpanFromCtx(field));
    }

    private NameRef NameRefFromText(string name, TextSpan? span = null)
    {
        return new NameRef(name, span ?? TextSpan.Empty);
    }

    /// <summary>
    /// Maps a Nebra operator symbol (written after the <c>operator</c> keyword in a class)
    /// to its corresponding Lua metamethod name. Arity is used to disambiguate
    /// <c>-</c> (binary <c>__sub</c> vs. unary <c>__unm</c>). The index and call operators get
    /// names of their own, <c>__op_index</c>, <c>__op_newindex</c> and <c>__op_call</c>: the class
    /// table's <c>__index</c> is what finds its methods, so codegen generates the metamethods that
    /// reach these.
    /// </summary>
    private static string? OperatorSymbolToMetamethod(string sym, int paramCount, out string? diagMessage)
    {
        diagMessage = null;
        switch (sym)
        {
            case "+": return paramCount == 1 ? "__add" : Err(out diagMessage, "binary '+' operator must take exactly one parameter");
            case "-":
                if (paramCount == 0) return "__unm";
                if (paramCount == 1) return "__sub";
                return Err(out diagMessage, "'-' operator must take zero (unary) or one (binary) parameter");
            case "*": return paramCount == 1 ? "__mul" : Err(out diagMessage, "binary '*' operator must take exactly one parameter");
            case "/": return paramCount == 1 ? "__div" : Err(out diagMessage, "binary '/' operator must take exactly one parameter");
            case "//": return paramCount == 1 ? "__idiv" : Err(out diagMessage, "binary '//' operator must take exactly one parameter");
            case "%": return paramCount == 1 ? "__mod" : Err(out diagMessage, "binary '%' operator must take exactly one parameter");
            case "^": return paramCount == 1 ? "__pow" : Err(out diagMessage, "binary '^' operator must take exactly one parameter");
            case "..": return paramCount == 1 ? "__concat" : Err(out diagMessage, "binary '..' operator must take exactly one parameter");
            case "==": return paramCount == 1 ? "__eq" : Err(out diagMessage, "binary '==' operator must take exactly one parameter");
            case "<": return paramCount == 1 ? "__lt" : Err(out diagMessage, "binary '<' operator must take exactly one parameter");
            case "<=": return paramCount == 1 ? "__le" : Err(out diagMessage, "binary '<=' operator must take exactly one parameter");
            case "#": return paramCount == 0 ? "__len" : Err(out diagMessage, "unary '#' operator must take no parameters");
            case "&": return paramCount == 1 ? "__band" : Err(out diagMessage, "binary '&' operator must take exactly one parameter");
            case "|": return paramCount == 1 ? "__bor" : Err(out diagMessage, "binary '|' operator must take exactly one parameter");
            case "~":
                if (paramCount == 0) return "__bnot";
                if (paramCount == 1) return "__bxor";
                return Err(out diagMessage, "'~' operator must take zero (unary) or one (binary) parameter");
            case "<<": return paramCount == 1 ? "__shl" : Err(out diagMessage, "binary '<<' operator must take exactly one parameter");
            case ">>": return paramCount == 1 ? "__shr" : Err(out diagMessage, "binary '>>' operator must take exactly one parameter");
            case "[]": return paramCount == 1 ? "__op_index" : Err(out diagMessage, "index operator '[]' must take exactly one parameter, the key");
            case "[]=": return paramCount == 2 ? "__op_newindex" : Err(out diagMessage, "index assignment operator '[]=' must take exactly two parameters, the key and the value");
            case "()": return "__op_call";
            default: diagMessage = sym; return null;
        }

        static string? Err(out string? msg, string m) { msg = m; return null; }
    }

    /// <summary>
    /// Visits a <c>typeParamList</c> grammar node and produces a list of <see cref="TypeParamDef"/> IR nodes.
    /// Returns an empty list if the context is null.
    /// </summary>
    private List<TypeParamDef> VisitTypeParamListContent(NebraParser.TypeParamListContext? ctx)
    {
        if (ctx == null) return [];
        var result = new List<TypeParamDef>();
        foreach (var tp in ctx.typeParam())
        {
            var name = NameRefFromTerm(tp.NAME());
            TypeRef? extendsBound = null;
            var implementsBounds = new List<TypeRef>();
            var typeExprs = tp.typeExpr();
            var idx = 0;
            if (tp.EXTENDS() != null && typeExprs.Length > idx)
            {
                extendsBound = TypeOf(typeExprs[idx]);
                idx++;
            }
            if (tp.IMPLEMENTS() != null)
            {
                for (; idx < typeExprs.Length; idx++)
                    implementsBounds.Add(TypeOf(typeExprs[idx]));
            }
            result.Add(new TypeParamDef(NewNodeID, SpanFromCtx(tp), name, extendsBound, implementsBounds));
        }
        return result;
    }

    /// <summary>
    /// Visits a <c>typeArgList</c> grammar node and produces a list of <see cref="TypeArgRef"/> IR nodes.
    /// Returns an empty list if the context is null.
    /// </summary>
    private List<TypeArgRef> VisitTypeArgListContent(NebraParser.TypeArgListContext? ctx)
    {
        if (ctx == null) return [];
        var result = new List<TypeArgRef>();
        foreach (var arg in ctx.typeArg())
        {
            switch (arg)
            {
                case NebraParser.ConcreteTypeArgContext cta:
                    result.Add(new ConcreteTypeArgRef(NewNodeID, SpanFromCtx(cta), TypeOf(cta.typeExpr())));
                    break;
                case NebraParser.WildcardTypeArgContext wta:
                {
                    var kind = WildcardKind.Unbounded;
                    TypeRef? bound = null;
                    if (wta.EXTENDS() != null)
                    {
                        kind = WildcardKind.Extends;
                        bound = TypeOf(wta.typeExpr());
                    }
                    else if (wta.SUPER() != null)
                    {
                        kind = WildcardKind.Super;
                        bound = TypeOf(wta.typeExpr());
                    }
                    result.Add(new WildcardTypeArgRef(NewNodeID, SpanFromCtx(wta), kind, bound));
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Extracts the head <see cref="NameRef"/> from a <c>classRef</c> grammar node and returns the
    /// accompanying type arguments (empty list if none).
    /// </summary>
    private (NameRef name, List<TypeArgRef> typeArgs) VisitClassRefContent(NebraParser.ClassRefContext ctx)
    {
        var name = NameRefFromTerm(ctx.NAME());
        var typeArgs = VisitTypeArgListContent(ctx.typeArgList());
        return (name, typeArgs);
    }
}
