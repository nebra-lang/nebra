using Nebra.Compiler.Codegen;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Reports a statement that, when it runs, reaches a class, enum, function, import or extension
/// defined further down the same block. The definitions of a block are declared before its first
/// statement so functions can reach each other, but each one is only assigned when its
/// definition runs, so a use above it finds <c>nil</c>. Uses inside of a function, constructor or member are fine
/// unless a statement above the definition calls it.
/// </summary>
public sealed class CheckDefinitionOrderPass() : Pass(PassName, PassScope.PerBuild, noErrors: false, InferTypesPass.PassName)
{
    public const string PassName = "CheckDefinitionOrder";

    public override bool Run(PassContext context)
    {
        foreach (var package in context.Pkgs.Where(package => !package.IsLibrary))
        {
            foreach (var block in package.Scopes.Blocks) CheckBlock(context, block);
        }

        return true;
    }

    private static void CheckBlock(PassContext context, List<Stmt> body)
    {
        var definedAt = new Dictionary<object, int>();
        var kinds = new Dictionary<object, string>();
        for (var index = 0; index < body.Count; index++)
        {
            switch (body[index] is ExportStmt export ? export.Declaration : body[index])
            {
                case ClassDecl { IsDeclare: false } cd:
                    definedAt.TryAdd(cd.Name.Sym, index);
                    kinds[cd.Name.Sym] = "class";
                    break;
                case EnumDecl { IsDeclare: false } enumeration:
                    definedAt.TryAdd(enumeration.Name.Sym, index);
                    kinds[enumeration.Name.Sym] = "enum";
                    break;
                case ImportStmt { IsTypeImport: false } import:
                    foreach (var name in VariableUsage.NamesBoundBy(import))
                    {
                        definedAt.TryAdd(name.Sym, index);
                        kinds[name.Sym] = "import";
                    }
                    break;
                case LocalFunctionDecl lfd:
                    definedAt.TryAdd(lfd.Name.Sym, index);
                    kinds[lfd.Name.Sym] = "function";
                    break;
                case FunctionDecl { NamePath.Count: 1, MethodName: null } fd:
                    definedAt.TryAdd(fd.NamePath[0].Sym, index);
                    kinds[fd.NamePath[0].Sym] = "function";
                    break;
                case ExtendDecl { IsDeclare: false } ed:
                    foreach (var member in ed.Methods)
                    {
                        definedAt.TryAdd(member, index);
                        kinds[member] = "extend block";
                    }
                    break;
            }
        }

        if (definedAt.Count == 0) return;

        var code = new RunningCode(body.Select(statement => (statement as ExportStmt)?.Declaration ?? statement), context.Types);
        for (var index = 0; index < body.Count; index++)
        {
            var reported = new HashSet<TextSpan>();
            foreach (var reference in code.ReferencesOf(body[index]))
            {
                if (reference.Target is RunningCode.Call call)
                {
                    if (code.FirstMissing(call, index, IsMissing) is { } late && reported.Add(reference.Span))
                        context.Diag.Report(reference.Span, DiagnosticCode.ErrUsedBeforeDefinition, $"'{reference.Name}' uses '{late.Name}' before its {kinds[late.Target]} below has run");
                }
                else if (IsMissing(reference.Target) && reported.Add(reference.Span))
                {
                    context.Diag.Report(reference.Span, DiagnosticCode.ErrUsedBeforeDefinition, $"'{reference.Name}' is used before its {kinds[reference.Target]} below has run");
                }
            }

            bool IsMissing(object target) => definedAt.TryGetValue(target, out var defined) && defined > index;
        }
    }
}
