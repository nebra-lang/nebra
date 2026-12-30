using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Per-file pass that enforces <c>@side</c> visibility against the per-file
/// side mask resolved from <c>[sides]</c> globs in <c>nebra.toml</c>. Walks every
/// resolved <see cref="NameRef"/> reachable from the file's body and emits
/// <see cref="DiagnosticCode.ErrSymbolWrongSide"/> when the referenced
/// symbol's side mask doesn't cover the file's mask. Files outside any
/// configured glob (default mask = <see cref="Side.All"/>) and unannotated
/// symbols (also <see cref="Side.All"/>) are permissive - this means
/// projects without <c>[sides]</c> or without any <c>@side</c> annotations
/// behave exactly as before.
/// </summary>
public sealed class CheckSidesPass()
    : Pass(PassName, PassScope.PerFile, noErrors: false, ResolveTypeRefsPass.PassName)
{
    public const string PassName = "CheckSides";

    public override bool Run(PassContext context)
    {
        if (context.Pkg == null || context.File == null) return true;
        if (context.Config.Sides.Count == 0) return true;

        var fileMask = SidesResolver.ResolveFileSide(
            context.Config.Sides,
            context.File.Filename ?? "",
            context.Config.ProjectRoot);
        if (fileMask == Side.All) return true;

        foreach (var node in NodeTree.Index(context.File.Hir).Values) Check(context, node, fileMask);
        return true;
    }

    /// <summary>Checks the symbols <paramref name="node"/> names itself, without those of the nodes beneath it.</summary>
    private static void Check(PassContext ctx, Node node, Side fileMask)
    {
        switch (node)
        {
            case ImportStmt import: CheckImport(ctx, import, fileMask); break;
            case NameExpr name when IsReachable(OverloadsOf(ctx.Pkg!, name), fileMask): break;
            case NameExpr name: CheckNameRef(ctx, name.Name, fileMask); break;
            case DotAccessExpr member when IsReachable(ClassReference.OverloadsOfExport(ctx.Pkg!, member), fileMask): break;
            case DotAccessExpr member when ClassReference.MemberOfModule(ctx.Pkg!, member) is { } exported: CheckSide(ctx, exported, member.FieldName, fileMask); break;
            case NewExpr creation: CheckNameRef(ctx, creation.ClassName, fileMask); break;
            case TypeCheckExpr check: VisitTypeRef(ctx, check.TargetType, fileMask); break;
            case TypeCastExpr cast: VisitTypeRef(ctx, cast.TargetType, fileMask); break;
            case InstanceOfExpr { TargetType: { } target }: VisitTypeRef(ctx, target, fileMask); break;
            case InstanceOfExpr check: CheckNameRef(ctx, check.ClassName, fileMask); break;
            case MatchStmt match:
                foreach (var arm in match.Arms) VisitTypeRef(ctx, arm.Pattern.TypeRef, fileMask);
                break;
            case MatchExpr match:
                foreach (var arm in match.Arms) VisitTypeRef(ctx, arm.Pattern.TypeRef, fileMask);
                break;
            case Parameter parameter: VisitTypeRef(ctx, parameter.TypeAnnotation, fileMask); break;
            case LocalDecl local:
                foreach (var variable in local.Variables) VisitTypeRef(ctx, variable.TypeAnnotation, fileMask);
                break;
            case FunctionDecl function: CheckSignature(ctx, function.TypeParams, function.ReturnType, fileMask); break;
            case LocalFunctionDecl function: CheckSignature(ctx, function.TypeParams, function.ReturnType, fileMask); break;
            case FunctionDefExpr function: CheckSignature(ctx, function.TypeParams, function.ReturnType, fileMask); break;
            case ClassDecl declaration: CheckClass(ctx, declaration, fileMask); break;
            case InterfaceDecl declaration: CheckInterface(ctx, declaration, fileMask); break;
            case ExtendDecl declaration:
                VisitTypeRef(ctx, declaration.TargetType, fileMask);
                foreach (var method in declaration.Methods) CheckSignature(ctx, method.TypeParams, method.ReturnType, fileMask);
                break;
        }
    }

    /// <summary>
    /// Whether the file reaches one of several functions of the same name. <see cref="InferTypesPass"/> knows which of
    /// them a call takes and reports one of another side.
    /// </summary>
    private static bool IsReachable(List<Symbol> overloads, Side fileMask) =>
        overloads.Count > 1 && overloads.Exists(overload => overload.Side.IsAccessibleFrom(fileMask));

    private static List<Symbol> OverloadsOf(PackageContext package, NameExpr name) =>
        (name.Name.Overloads ?? []).Select(overload => package.Syms.GetByID(overload, out var symbol) ? symbol : null).OfType<Symbol>().ToList();

    private static void CheckClass(PassContext ctx, ClassDecl declaration, Side fileMask)
    {
        CheckTypeParams(ctx, declaration.TypeParams, fileMask);
        if (declaration.BaseClass != null) CheckNameRef(ctx, declaration.BaseClass, fileMask);
        CheckTypeArgs(ctx, declaration.BaseClassTypeArgs, fileMask);
        foreach (var contract in declaration.Interfaces) CheckNameRef(ctx, contract, fileMask);
        foreach (var arguments in declaration.InterfaceTypeArgs) CheckTypeArgs(ctx, arguments, fileMask);

        foreach (var field in declaration.Fields) VisitTypeRef(ctx, field.TypeAnnotation, fileMask);
        foreach (var method in declaration.Methods) CheckSignature(ctx, method.TypeParams, method.ReturnType, fileMask);
        foreach (var accessor in declaration.Accessors) VisitTypeRef(ctx, accessor.ReturnType, fileMask);
    }

    private static void CheckInterface(PassContext ctx, InterfaceDecl declaration, Side fileMask)
    {
        CheckTypeParams(ctx, declaration.TypeParams, fileMask);
        foreach (var contract in declaration.BaseInterfaces) CheckNameRef(ctx, contract, fileMask);
        foreach (var arguments in declaration.BaseInterfaceTypeArgs) CheckTypeArgs(ctx, arguments, fileMask);
        foreach (var field in declaration.Fields) VisitTypeRef(ctx, field.TypeAnnotation, fileMask);
        foreach (var method in declaration.Methods) CheckSignature(ctx, method.TypeParams, method.ReturnType, fileMask);
    }

    private static void CheckSignature(PassContext ctx, List<TypeParamDef> typeParams, TypeRef? returnType, Side fileMask)
    {
        CheckTypeParams(ctx, typeParams, fileMask);
        VisitTypeRef(ctx, returnType, fileMask);
    }

    private static void CheckTypeParams(PassContext ctx, List<TypeParamDef> typeParams, Side fileMask)
    {
        foreach (var typeParam in typeParams)
        {
            VisitTypeRef(ctx, typeParam.ExtendsBound, fileMask);
            foreach (var bound in typeParam.ImplementsBounds) VisitTypeRef(ctx, bound, fileMask);
        }
    }

    private static void CheckTypeArgs(PassContext ctx, List<TypeArgRef> arguments, Side fileMask)
    {
        foreach (var argument in arguments)
        {
            if (argument is ConcreteTypeArgRef concrete) VisitTypeRef(ctx, concrete.Type, fileMask);
            else if (argument is WildcardTypeArgRef { Bound: { } bound }) VisitTypeRef(ctx, bound, fileMask);
        }
    }

    private static void VisitTypeRef(PassContext ctx, TypeRef? tref, Side fileMask)
    {
        if (tref == null) return;
        switch (tref)
        {
            case NamedTypeRef ntr: CheckNameRef(ctx, ntr.Name, fileMask); break;
            case GenericTypeRef gtr:
                CheckNameRef(ctx, gtr.Name, fileMask);
                CheckTypeArgs(ctx, gtr.Arguments, fileMask);
                break;
            case ArrayTypeRef ar: VisitTypeRef(ctx, ar.ElementType, fileMask); break;
            case KeyOfTypeRef keyOf: VisitTypeRef(ctx, keyOf.Target, fileMask); break;
            case IndexedAccessTypeRef indexed:
                VisitTypeRef(ctx, indexed.Target, fileMask);
                VisitTypeRef(ctx, indexed.Index, fileMask);
                break;
            case NullableTypeRef nr: VisitTypeRef(ctx, nr.InnerType, fileMask); break;
            case UnionTypeRef ur:
                foreach (var t in ur.Types) VisitTypeRef(ctx, t, fileMask);
                break;
            case FunctionTypeRef fnr:
                foreach (var p in fnr.ParamTypes) VisitTypeRef(ctx, p, fileMask);
                VisitTypeRef(ctx, fnr.ReturnType, fileMask);
                break;
            case MapTypeRef mr:
                VisitTypeRef(ctx, mr.KeyType, fileMask);
                VisitTypeRef(ctx, mr.ValueType, fileMask);
                break;
            case StructTypeRef sr:
                foreach (var f in sr.Fields) VisitTypeRef(ctx, f.Type, fileMask);
                break;
            case TupleTypeRef tr:
                foreach (var e in tr.ElementTypes) VisitTypeRef(ctx, e, fileMask);
                break;
        }
    }

    /// <summary>
    /// Reports an import of a module whose file does not run on every side this file runs on, which
    /// fails at runtime on the other one. <c>import type</c> loads nothing, so it may cross sides.
    /// </summary>
    private static void CheckImport(PassContext ctx, ImportStmt import, Side fileMask)
    {
        if (import.IsTypeImport || import.IsTypeOnly) return;
        if (!ctx.Cache.TryGetValue(ImportGraph.ResolutionKey(ctx.File!, import), out var cached)) return;
        if (cached is not ResolvedModule { FilePath: { } path }) return;

        var moduleMask = SidesResolver.ResolveFileSide(ctx.Config.Sides, path, ctx.Config.ProjectRoot);
        if (moduleMask.IsLoadableFrom(fileMask)) return;

        ctx.Diag.Report(import.Module.Span, DiagnosticCode.ErrImportWrongSide, import.Module.Name, moduleMask.Format(), fileMask.Format());
    }

    /// <summary>
    /// Looks up the symbol bound to the name ref (if resolved) and reports
    /// <see cref="DiagnosticCode.ErrSymbolWrongSide"/> when the symbol's
    /// side mask does not cover the file's mask. Skips type-parameter
    /// symbols and ambient/unresolved references - those don't carry
    /// meaningful sides.
    /// </summary>
    private static void CheckNameRef(PassContext ctx, NameRef name, Side fileMask)
    {
        if (name.Sym == SymID.Invalid) return;
        var pkg = ctx.Pkg!;
        if (pkg.Syms.GetByID(name.Sym, out var sym)) CheckSide(ctx, sym, name, fileMask);
    }

    private static void CheckSide(PassContext ctx, Symbol sym, NameRef name, Side fileMask)
    {
        if (sym.Kind == SymbolKind.TypeParam) return;
        if (sym.Side.IsAccessibleFrom(fileMask)) return;
        ctx.Diag.Report(name.Span, DiagnosticCode.ErrSymbolWrongSide,
            sym.Name, sym.Side.Format(), fileMask.Format());
    }
}
