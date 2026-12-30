using Nebra.Compiler.Codegen;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nebra.LPS;

/// <summary>
/// Moves the selected expression into a local declared right before the statement that uses it.
/// Offered only when that cannot change what the program does: the statement evaluates the
/// expression exactly once and evaluates nothing before it that depends on it or that it depends
/// on, or the expression gives the same value everywhere.
/// </summary>
public static class ExtractVariable
{
    public static CodeAction? Offer(RefactoringContext context, Range selection)
    {
        var (start, end) = context.Trimmed(selection);
        if (start >= end) return null;

        var expression = context.Nodes.OfType<Expr>().FirstOrDefault(candidate => context.Start(candidate) == start && context.End(candidate) == end);
        if (expression is null or NameExpr or VarargExpr || IsReflectFunction(expression) || !GivesValue(context, expression)) return null;
        if (Find(context, expression) is not { } place || !CanHoist(context, place.Block[place.Index], expression)) return null;

        var statementStart = context.Start(place.Block[place.Index]);
        if (!context.CanChangeLocalsOf(place.Block) || !context.StartsLine(statementStart) || context.ContinuesStatement(statementStart)) return null;
        if (place.Block.Skip(place.Index + 1).Any(statement => statement is LabelStmt)) return null;

        var name = context.UniqueName("value");
        var line = SourceText.LineStart(context.Text, statementStart);
        var declaration = $"{context.Text[line..statementStart]}local {name} = {context.Text[start..end]}{SourceText.LineBreak(context.Text)}";
        var edit = new SourceEdit(context.Result).Insert(context.LineAbove(statementStart), declaration).Replace(start, end, name);
        if (!EditCheck.KeepsMeaning(context.Result, edit)) return null;

        return new CodeAction
        {
            Title = "Extract to a local variable",
            Kind = CodeActionKind.RefactorExtract,
            Edit = edit.ToWorkspaceEdit()
        };
    }

    /// <summary>The innermost statement of a block that holds <paramref name="expression"/>.</summary>
    private static (List<Stmt> Block, int Index)? Find(RefactoringContext context, Expr expression)
    {
        var (start, end) = (context.Start(expression), context.End(expression));
        return context.Blocks
            .Select(block => (Block: block, Index: block.FindIndex(statement => context.Start(statement) <= start && end <= context.End(statement))))
            .Where(place => place.Index >= 0)
            .OrderBy(place => context.End(place.Block[place.Index]) - context.Start(place.Block[place.Index]))
            .Select(place => ((List<Stmt>, int)?)place)
            .FirstOrDefault();
    }

    /// <summary>Whether a local can hold what the expression gives, which has to be one value.</summary>
    private static bool GivesValue(RefactoringContext context, Expr expression)
    {
        if (context.Result.Types.GetByID(expression.Type, out var type) && type.Kind is TypeKind.PrimitiveNil or TypeKind.PrimitiveNever)
            return expression is NilLiteralExpr;

        return !context.Order.MayGiveSeveralValues(expression) || !EvaluationOrder.TakesEveryValue(context.Nodes, expression);
    }

    private static bool CanHoist(RefactoringContext context, Stmt statement, Expr expression)
    {
        if ((statement is ExportStmt export ? export.Declaration : statement) is Decl and not LocalDecl) return false;
        if (statement is ExprStmt { Expression: var whole } && ReferenceEquals(whole, expression)) return false;
        if (UsesNamesOf(context, statement, expression) || IsAssigned(context, expression)) return false;
        if (context.Order.IsSettled(expression, statement)) return true;

        return context.Order.EvaluatedBefore(statement, expression) is { } before && context.Order.CanSwap(expression, before, statement);
    }

    /// <summary>Whether the expression refers to something the statement around it declares, such as the variable of a loop.</summary>
    private static bool UsesNamesOf(RefactoringContext context, Stmt statement, Expr expression)
    {
        var (start, end) = (context.Start(expression), context.End(expression));
        var used = context.NamesIn(start, end).Where(name => name.Symbol != SymID.Invalid).Select(name => name.Symbol).ToHashSet();
        return NodeTree.Index(statement).Values
            .SelectMany(VariableUsage.NamesBoundBy)
            .Any(name => used.Contains(name.Sym) && !IsBetween(context, name, start, end));
    }

    private static bool IsBetween(RefactoringContext context, NameRef name, int start, int end)
    {
        var offset = context.Start(name.Span);
        return start <= offset && offset < end;
    }

    /// <summary>Whether the expression is a function of <c>reflect</c>, some of which the compiler replaces where they are called.</summary>
    private static bool IsReflectFunction(Expr expression) => expression is DotAccessExpr { Object: NameExpr { Name.Name: "reflect" } };

    /// <summary>Whether the expression names a place that is written to rather than a value.</summary>
    private static bool IsAssigned(RefactoringContext context, Expr expression)
    {
        return context.Nodes.Any(node => node is AssignStmt assignment && assignment.Targets.Contains(expression)
            || node is IncDecExpr incDec && ReferenceEquals(incDec.Target, expression));
    }
}
