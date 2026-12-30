using Nebra.Compiler.Codegen;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nebra.LPS;

/// <summary>
/// Replaces every use of a local with its initializer and removes the declaration. Offered only
/// when that cannot change what the program does. A value that is the same everywhere may go to
/// any use. Anything else has to have a single use, evaluated exactly once in the same block, and
/// nothing evaluated between the declaration and that use may depend on it or change it.
/// </summary>
public static class InlineVariable
{
    public static CodeAction? Offer(RefactoringContext context, Position position)
    {
        if (Find(context, context.Offset(position)) is not { } place || !context.CanChangeLocalsOf(place.Block)) return null;

        var local = (LocalDecl)place.Block[place.Index];
        if (local.Variables[0].IsClosed || local.Annotations.Count > 0 || !context.Usage.IsConstant(local.Variables[0].Name)) return null;

        var (start, end) = (context.Start(local), context.End(local));
        if (!context.OwnsLines(start, end) || context.LineAbove(start) != SourceText.LineStart(context.Text, start)) return null;
        if (context.ContinuesStatement(end)) return null;

        var uses = UsesOf(context, local);
        if (uses == null || !CanMove(context, place.Block, place.Index, uses)) return null;

        var edit = new SourceEdit(context.Result).Remove(SourceText.LineStart(context.Text, start), SourceText.NextLine(context.Text, end));
        foreach (var use in uses)
        {
            if (Replacement(context, local.Values[0], use) is not { } replacement) return null;
            edit.Replace(context.Start(use), context.End(use), replacement);
        }

        if (!EditCheck.KeepsMeaning(context.Result, edit)) return null;

        return new CodeAction
        {
            Title = $"Inline '{local.Variables[0].Name.Name}'",
            Kind = CodeActionKind.RefactorInline,
            Edit = edit.ToWorkspaceEdit()
        };
    }

    /// <summary>The declaration of the single local the name at <paramref name="offset"/> stands for, and the block it is in.</summary>
    private static (List<Stmt> Block, int Index)? Find(RefactoringContext context, int offset)
    {
        var name = context.Names.FirstOrDefault(name => name.Symbol != SymID.Invalid && name.Token.Start <= offset && offset <= name.Token.End);
        if (name == null) return null;

        foreach (var block in context.Blocks)
        {
            var index = block.FindIndex(statement => statement is LocalDecl { Variables: [var variable], Values.Count: 1 } && variable.Name.Sym == name.Symbol);
            if (index >= 0) return (block, index);
        }

        return null;
    }

    /// <summary>The expressions reading the local, or null when it has none or is named somewhere else as well.</summary>
    private static List<NameExpr>? UsesOf(RefactoringContext context, LocalDecl local)
    {
        var variable = local.Variables[0].Name;
        var uses = context.Nodes.OfType<NameExpr>().Where(name => name.Name.Sym == variable.Sym).ToList();
        var written = context.NamesIn(context.End(local), context.Text.Length)
            .Count(name => name.Symbol == variable.Sym || name.Name == variable.Name && name.Role == NameRole.Unknown);
        return uses.Count > 0 && uses.Count == written ? uses : null;
    }

    /// <summary>Whether the initializer gives the same value at every use as it does at the declaration.</summary>
    private static bool CanMove(RefactoringContext context, List<Stmt> block, int index, List<NameExpr> uses)
    {
        var initializer = ((LocalDecl)block[index]).Values[0];
        if (!KeepsItsNames(context, block, index, uses)) return false;
        if (context.Order.IsSettled(initializer)) return true;
        if (uses is not [var use]) return false;

        var between = new List<Expr>();
        foreach (var statement in block.Skip(index + 1))
        {
            if (context.Order.EvaluatedBefore(statement, use) is { } before)
                return context.Order.CanSwap(initializer, [.. between, .. before]);
            if (EvaluationOrder.Evaluated(statement) is not { } evaluated) return false;
            between.AddRange(evaluated);
        }

        return false;
    }

    /// <summary>
    /// Whether the names in the initializer mean the same at the uses: none of them is declared
    /// again in the rest of the block, and <c>self</c> does not move into another function.
    /// </summary>
    private static bool KeepsItsNames(RefactoringContext context, List<Stmt> block, int index, List<NameExpr> uses)
    {
        var initializer = ((LocalDecl)block[index]).Values[0];
        var names = context.NamesIn(context.Start(initializer), context.End(initializer)).Where(name => name.IsReference).ToList();
        var following = context.NamesIn(context.End(block[index]), context.End(block[^1])).ToList();
        if (names.Any(name => following.Any(other => other.Name == name.Name && other.Symbol != name.Symbol && (other.IsReference || other.Role == NameRole.TypeParameter)))) return false;

        return names.All(name => name.Name != "self") || block.Skip(index + 1).SelectMany(VariableUsage.OwnNodes).Intersect(uses).Count() == uses.Count;
    }

    /// <summary>The text that takes the place of <paramref name="use"/>, or null when the initializer cannot be written there.</summary>
    private static string? Replacement(RefactoringContext context, Expr initializer, NameExpr use)
    {
        var text = context.Text[context.Start(initializer)..context.End(initializer)];
        var takesEveryValue = EvaluationOrder.TakesEveryValue(context.Nodes, use) && context.Order.MayGiveSeveralValues(initializer);
        if (takesEveryValue || NeedsParentheses(initializer, IsPrefix(context.Nodes, use))) text = $"({text})";

        var start = context.Start(use);
        if (text.StartsWith('(') && context.Blocks.SelectMany(block => block).Any(statement => context.Start(statement) == start)) return null;

        var isInText = context.Tokens.Any(token => token.Type == NebraLexer.INTERP_STRING && token.Start < start && start < token.End);
        return isInText && text.AsSpan().IndexOfAny("{}`\\\n") >= 0 ? null : text;
    }

    /// <summary>
    /// Whether the initializer has to be parenthesised at a use: operators always, so precedence
    /// stays as written, and a literal or table where Lua only accepts a prefix expression.
    /// </summary>
    private static bool NeedsParentheses(Expr initializer, bool isPrefix)
    {
        return initializer switch
        {
            NameExpr or FunctionCallExpr or MethodCallExpr or DotAccessExpr or IndexAccessExpr or ParenExpr => false,
            NumberLiteralExpr or StringLiteralExpr or BoolLiteralExpr or NilLiteralExpr or TableConstructorExpr or InterpolatedStringExpr => isPrefix,
            _ => true
        };
    }

    private static bool IsPrefix(IEnumerable<Node> nodes, NameExpr use)
    {
        return nodes.Any(node => node switch
        {
            DotAccessExpr access => ReferenceEquals(access.Object, use),
            MethodCallExpr call => ReferenceEquals(call.Object, use),
            IndexAccessExpr access => ReferenceEquals(access.Object, use),
            FunctionCallExpr call => ReferenceEquals(call.Callee, use),
            NonNilAssertExpr assertion => ReferenceEquals(assertion.Inner, use),
            _ => false
        });
    }
}
