using Nebra.Compiler.Codegen;
using Nebra.Compiler.Passes;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Annotations;

/// <summary>
/// Runs the annotations of a file and puts what they return in place of their targets. The code
/// inside of a declaration goes first, then the declaration's own annotations, then those of its
/// members, so an annotation on a class sees its members as they are written, annotations included.
/// </summary>
internal sealed class AnnotationRewriter(PassContext context, AnnotationRegistry registry)
{
    public void Rewrite(IRScript script)
    {
        RewriteStatements(script.Body);
        if (script.Return != null) RewriteInside(script.Return);
        CollectNestedImports(script);
    }

    /// <summary>Notes the imports inside of blocks anew: a declaration an annotation returned has statements of its own.</summary>
    private static void CollectNestedImports(IRScript script)
    {
        var written = script.NestedImports.ToList();
        script.NestedImports.Clear();
        foreach (var statement in script.Body.Concat<Node?>([script.Return]).OfType<Node>()) CollectIn(statement, script.Span, isDeferred: false);

        void CollectIn(Node node, TextSpan reach, bool isDeferred)
        {
            if (!node.Span.IsEmpty) reach = node.Span;
            isDeferred |= VariableUsage.IsFunction(node);
            foreach (var child in NodeTree.Children(node)) CollectIn(child, reach, isDeferred);
            foreach (var block in BlocksOf(node))
            {
                foreach (var import in block.OfType<ImportStmt>().Where(import => !import.IsReExport))
                    script.NestedImports.Add(new NestedImport(import, block, written.Find(nested => nested.Import.Span == import.Span)?.Reach ?? reach, isDeferred));
            }
        }
    }

    private void RewriteStatements(List<Stmt> statements)
    {
        for (var index = 0; index < statements.Count; index++)
        {
            var statement = statements[index];
            RewriteInside(statement);

            var replacement = RunOnStatement(statement);
            foreach (var produced in replacement ?? [statement]) RewriteMembers(DeclarationOf(produced));
            if (replacement == null) continue;

            statements.RemoveAt(index);
            statements.InsertRange(index, replacement);
            index += replacement.Count - 1;
        }
    }

    /// <summary>Rewrites the blocks and functions nested in <paramref name="node"/>.</summary>
    private void RewriteInside(Node node)
    {
        foreach (var block in BlocksOf(node)) RewriteStatements(block);
        if (node is FunctionDefExpr function) RewriteList(function.Parameters);

        foreach (var child in NodeTree.Children(node))
        {
            if (child is not Stmt and not CatchClause || child is ReturnStmt) RewriteInside(child);
        }

        if (node is ExportStmt export) RewriteInside(export.Declaration);
    }

    private static IEnumerable<List<Stmt>> BlocksOf(Node node) => node switch
    {
        FunctionDecl function => [function.Body],
        LocalFunctionDecl function => [function.Body],
        FunctionDefExpr function => [function.Body],
        ClassDecl declaration =>
        [
            .. declaration.Constructors.Select(constructor => constructor.Body),
            .. declaration.Methods.Select(method => method.Body),
            .. declaration.Accessors.Select(accessor => accessor.Body),
        ],
        InterfaceDecl declaration => declaration.Methods.Select(method => method.Body).OfType<List<Stmt>>(),
        ExtendDecl declaration => declaration.Methods.Select(method => method.Body),
        DoBlockStmt block => [block.Body],
        TryStmt attempt => attempt.Blocks,
        WhileStmt loop => [loop.Body],
        RepeatStmt loop => [loop.Body],
        NumericForStmt loop => [loop.Body],
        GenericForStmt loop => [loop.Body],
        IfStmt { ElseBody: var alternative } branch => [branch.Body, .. branch.ElseIfs.Select(clause => clause.Body), .. alternative == null ? [] : new[] { alternative }],
        MatchStmt match => match.Arms.Select(arm => arm.Body),
        DeferStmt { Block: { } block } => [block],
        _ => [],
    };

    /// <summary>Runs the annotations of the members and parameters of <paramref name="declaration"/>.</summary>
    private void RewriteMembers(Decl? declaration)
    {
        switch (declaration)
        {
            case ClassDecl type:
                RewriteList(type.Fields);
                RewriteList(type.Methods);
                RewriteList(type.Constructors);
                RewriteList(type.Accessors);
                foreach (var method in type.Methods) RewriteList(method.Parameters);
                foreach (var constructor in type.Constructors) RewriteList(constructor.Parameters);
                foreach (var accessor in type.Accessors) RewriteList(accessor.Parameters);
                break;
            case InterfaceDecl type:
                if (!type.IsContract) RewriteList(type.Fields);
                RewriteList(type.Methods);
                foreach (var method in type.Methods) RewriteList(method.Parameters);
                break;
            case EnumDecl type:
                RewriteList(type.Members);
                break;
            case ExtendDecl extension:
                RewriteList(extension.Methods);
                foreach (var method in extension.Methods) RewriteList(method.Parameters);
                break;
            case FunctionDecl function:
                RewriteList(function.Parameters);
                break;
            case LocalFunctionDecl function:
                RewriteList(function.Parameters);
                break;
            case DeclareFunctionDecl function:
                RewriteList(function.Parameters);
                break;
            case DeclareModuleDecl module:
                RewriteList(module.Members);
                foreach (var member in module.Members) RewriteMembers(member);
                break;
        }
    }

    private void RewriteList<T>(List<T> members) where T : class
    {
        for (var index = 0; index < members.Count; index++)
        {
            if (members[index] is not IAnnotated { Annotations.Count: > 0 } member || Run<T>(member) is not { } replacement) continue;

            members.RemoveAt(index);
            members.InsertRange(index, replacement);
            index += replacement.Count - 1;
        }
    }

    /// <summary>
    /// Runs the annotations of a declaration among other statements, which it can be replaced by.
    /// An exported one stays exported.
    /// </summary>
    private List<Stmt>? RunOnStatement(Stmt statement)
    {
        if (DeclarationOf(statement) is not IAnnotated { Annotations.Count: > 0 } target || Run<Stmt>(target) is not { } produced) return null;
        if (statement is not ExportStmt) return produced;

        var kind = AnnotationTargets.KindOf(target);
        var exported = produced.FindIndex(candidate => candidate is IAnnotated declaration && AnnotationTargets.KindOf(declaration) == kind);
        if (exported >= 0) produced[exported] = new ExportStmt(context.NodeAlloc.Next(), statement.Span, (Decl)produced[exported]);
        return produced;
    }

    private static Decl? DeclarationOf(Stmt statement) => statement is ExportStmt export ? export.Declaration : statement as Decl;

    /// <summary>
    /// Runs the annotations of <paramref name="target"/> in the order they are written and returns
    /// what stands in its place, or <c>null</c> when it stays. Each one sees the others on its
    /// target and what the ones before it returned. They are gone afterwards and only recorded for
    /// reflection, while those the compiler knows itself and those an annotation added stay.
    /// </summary>
    private List<T>? Run<T>(IAnnotated target) where T : class
    {
        var kind = AnnotationTargets.KindOf(target);
        var written = target.Annotations.Where(annotation => !BuiltinAnnotations.IsBuiltin(annotation.Name.Name)).ToList();
        var applied = new List<AppliedAnnotation>();
        List<T>? produced = null;
        IAnnotated? current = target;
        for (var index = 0; index < written.Count && current != null; index++)
        {
            var annotation = written[index];
            if (ArgumentsOf(annotation, kind, out var definition) is not { } arguments) continue;
            if (Apply<T>(annotation, definition, arguments, current) is not { } result) continue;

            applied.Add(new AppliedAnnotation(annotation.Name.Name, annotation.Span, arguments));
            if (current is Decl declaration) RecordExpansion(annotation, declaration, result);
            produced = Splice(produced, current, result);
            current = result.OfType<IAnnotated>().FirstOrDefault(part => AnnotationTargets.KindOf(part) == kind);
            if (current != null || result.Count == 0 || index == written.Count - 1) continue;

            Report(annotation, DiagnosticCode.ErrAnnotationMalformedResult, $"it returned none of the {AnnotationTargets.Describe(kind)} the next annotation '@{written[index + 1].Name.Name}' runs on");
        }

        var ids = written.Select(annotation => annotation.ID).ToHashSet();
        foreach (var part in produced?.OfType<IAnnotated>() ?? [target])
        {
            part.Annotations = part.Annotations.Where(annotation => !ids.Contains(annotation.ID)).ToList();
            foreach (var annotation in part.Annotations) BuiltinAnnotations.Check(context.Diag, annotation, part);
        }

        if (current != null && applied.Count > 0) AppliedAnnotations.In(context).Record(current, applied);
        return produced;
    }

    /// <summary>The definition of an annotation and the arguments for its <c>apply</c>, or <c>null</c> after reporting why it cannot run on a target of this <paramref name="kind"/>.</summary>
    private Dictionary<string, object?>? ArgumentsOf(Annotation annotation, AnnotationTargetKind? kind, out AnnotationDefinition definition)
    {
        var name = annotation.Name.Name;
        if (!registry.TryGet(name, out definition))
        {
            if (!registry.Unusable.Contains(name)) context.Diag.Report(annotation.Span, DiagnosticCode.ErrUnknownAnnotation, name);
            return null;
        }

        if (kind is not { } known || !definition.Targets.Contains(known))
        {
            context.Diag.Report(annotation.Span, DiagnosticCode.ErrAnnotationTargetMismatch, name, AnnotationTargets.Describe(kind));
            return null;
        }

        return AnnotationArguments.Read(context.Diag, annotation, definition.Parameters);
    }

    /// <summary>Runs one annotation and returns what it answered, or <c>null</c> after reporting what went wrong.</summary>
    private List<T>? Apply<T>(Annotation annotation, AnnotationDefinition definition, Dictionary<string, object?> arguments, IAnnotated target) where T : class
    {
        var codec = new IRLuaCodec();
        var result = definition.Apply(codec.Encode(target), arguments, context.Config.ProjectRoot, out var error);
        if (error != null)
        {
            Report(annotation, DiagnosticCode.ErrAnnotationRuntimeError, error);
            return null;
        }

        try
        {
            return codec.Decode<T>(result, context.NodeAlloc, annotation.Span);
        }
        catch (AnnotationResultException mistake)
        {
            if (!context.File!.HasSyntaxErrors) Report(annotation, DiagnosticCode.ErrAnnotationMalformedResult, mistake.Message);
            return null;
        }
    }

    private void Report(Annotation annotation, DiagnosticCode code, string problem) => context.Diag.Report(annotation.Span, code, annotation.Name.Name, problem);

    /// <summary>
    /// Puts what an annotation returned in place of the part it ran on, among what the annotations
    /// before it produced, so the statements each of them adds are kept.
    /// </summary>
    private static List<T> Splice<T>(List<T>? produced, IAnnotated current, List<T> replacement) where T : class
    {
        if (produced == null) return replacement;

        var index = produced.FindIndex(part => ReferenceEquals(part, current));
        produced.RemoveAt(index);
        produced.InsertRange(index, replacement);
        return produced;
    }

    private void RecordExpansion<T>(Annotation annotation, Decl target, List<T> result)
    {
        if (!context.Cache.TryGetValue(AnnotationExpansion.CacheKey, out var existing) || existing is not List<AnnotationExpansion> expansions)
            context.Cache[AnnotationExpansion.CacheKey] = expansions = [];

        lock (expansions) expansions.Add(new AnnotationExpansion(annotation, target, result.OfType<Stmt>().ToList()));
    }
}
