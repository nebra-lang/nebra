using System.Text;
using Nebra.Compiler.Codegen;
using Nebra.IR;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace Nebra.LPS;

/// <summary>
/// Moves the selected statements into a new local function placed before the top-level
/// statement that contains them. Variables from around the selection become parameters, and a
/// local declared in it and still needed afterwards is returned. Offered only when the move keeps
/// what the program does: the selection is a run of whole statements that have their lines to
/// themselves, control neither leaves nor enters it, nothing in it ends together with its block or
/// its function, and no variable it would receive as a copy is assigned while both exist.
/// </summary>
public static class ExtractFunction
{
    public static CodeAction? Offer(RefactoringContext context, Range selection)
    {
        if (Selected(context, selection) is not { } selected || !IsSelfContained(context, selected)) return null;

        var top = context.Blocks[0];
        if (!context.CanChangeLocalsOf(top)) return null;

        var insertion = top.FindIndex(statement => context.Start(statement) <= selected.Start && selected.End <= context.End(statement));
        var isTopLevel = top.Contains(selected.Statements[0]);
        if (isTopLevel) insertion = top.IndexOf(selected.Statements[0]);
        if (insertion < 0 || top.Skip(insertion).Any(statement => statement is LabelStmt)) return null;

        var insertionOffset = isTopLevel ? selected.FirstLine : context.LineAbove(context.Start(top[insertion]));
        if (!isTopLevel && !context.StartsLine(context.Start(top[insertion]))) return null;
        if (Parameters(context, selected, insertionOffset) is not { } parameters || Outputs(context, selected) is not { } outputs) return null;

        var name = context.UniqueName("extracted");
        var call = $"{name}({string.Join(", ", parameters.Select(parameter => parameter.Name))})";
        var firstStatement = context.Start(selected.Statements[0]);
        var indent = context.Text[SourceText.LineStart(context.Text, firstStatement)..firstStatement];
        var callLine = outputs is [var output] ? $"{indent}local {(output.IsMutable ? "mut " : "")}{output.Name}{output.Attribute} = {call}" : indent + call;

        var function = FunctionText(context, selected, isTopLevel ? indent : "", name, parameters, outputs);
        var edit = new SourceEdit(context.Result);
        if (isTopLevel) edit.Replace(selected.FirstLine, selected.LastLineEnd, function + callLine);
        else edit.Insert(insertionOffset, function).Replace(selected.FirstLine, selected.LastLineEnd, callLine);
        if (!EditCheck.KeepsMeaning(context.Result, edit, name)) return null;

        return new CodeAction
        {
            Title = "Extract to a local function",
            Kind = CodeActionKind.RefactorExtract,
            Edit = edit.ToWorkspaceEdit()
        };
    }

    /// <summary>The selected statements, the offsets they cover and those of the lines they are on.</summary>
    private sealed record Selection(List<Stmt> Statements, int Start, int End, int FirstLine, int LastLineEnd);

    private sealed record Variable(string Name, string Type, bool IsMutable = false, string Attribute = "");

    /// <summary>
    /// The run of whole statements of one block that the selection covers, comments around them
    /// allowed, or null when it covers something else or shares a line with other code.
    /// </summary>
    private static Selection? Selected(RefactoringContext context, Range selection)
    {
        var (start, end) = context.Trimmed(selection);
        var tokens = context.Tokens.Where(token => token.Start >= start && token.End <= end).ToList();
        var code = tokens.Where(token => !token.IsComment && token.Type != NebraLexer.SEMI).ToList();
        if (code.Count == 0 || tokens[0].Start != start || tokens[^1].End != end) return null;

        foreach (var block in context.Blocks)
        {
            var first = block.FindIndex(statement => context.Start(statement) == code[0].Start);
            var last = block.FindIndex(statement => context.End(statement) == code[^1].End);
            if (first < 0 || last < first) continue;

            var lines = (Start: SourceText.LineStart(context.Text, start), End: SourceText.LineEnd(context.Text, end));
            var others = context.Tokens.Where(token => token.End > lines.Start && token.Start < lines.End && !token.IsComment && token.Type != NebraLexer.SEMI);
            var ownsLines = others.All(token => token.Start >= code[0].Start && token.End <= code[^1].End);
            return ownsLines ? new Selection(block.GetRange(first, last - first + 1), code[0].Start, code[^1].End, lines.Start, lines.End) : null;
        }

        return null;
    }

    /// <summary>Whether the statements can run as a function of their own without changing where control goes and when things end.</summary>
    private static bool IsSelfContained(RefactoringContext context, Selection selected)
    {
        if (context.ContinuesStatement(selected.LastLineEnd)) return false;
        if (selected.Statements.Any(statement => statement is ImportStmt or ExportStmt or Decl and not (LocalDecl or LocalFunctionDecl))) return false;
        if (selected.Statements.OfType<LocalDecl>().Any(local => local.Variables.Any(variable => variable.IsClosed))) return false;
        if (SplitsOverloads(context, selected)) return false;
        if (context.NamesIn(selected.Start, selected.End).Any(name => name.Name is "self" or "super" or "debug" or "getfenv" or "setfenv")) return false;
        if (context.Tokens.Any(token => token.Type == NebraLexer.SUPER && token.Start >= selected.Start && token.End <= selected.End)) return false;
        return selected.Statements.All(statement => StaysInside(statement, 0));
    }

    /// <summary>Whether a function of the selection has overloads that would stay behind, which only find each other in one block.</summary>
    private static bool SplitsOverloads(RefactoringContext context, Selection selected)
    {
        var moved = selected.Statements.OfType<LocalFunctionDecl>().Select(function => function.Name.Name).ToHashSet();
        var block = context.Blocks.First(block => block.Contains(selected.Statements[0]));
        return block.Except(selected.Statements)
            .Select(statement => statement is ExportStmt export ? export.Declaration : statement)
            .OfType<LocalFunctionDecl>()
            .Any(function => moved.Contains(function.Name.Name));
    }

    /// <summary>Whether nothing in the statement refers to the function around it or to one of the loops around the <paramref name="loops"/> it is in.</summary>
    private static bool StaysInside(Node node, int loops)
    {
        switch (node)
        {
            case ReturnStmt or GuardStmt or DeferStmt or GotoStmt or LabelStmt or VarargExpr or AwaitExpr:
            case FunctionCallExpr { Callee: NameExpr { Name.Name: "error" }, Arguments.Count: > 1 }:
                return false;
            case BreakStmt leave:
                return leave.Depth <= loops;
            case ContinueStmt:
                return loops > 0;
        }

        if (VariableUsage.IsFunction(node)) return true;

        var inner = node is WhileStmt or RepeatStmt or NumericForStmt or GenericForStmt ? loops + 1 : loops;
        return NodeTree.Children(node).All(child => StaysInside(child, inner));
    }

    /// <summary>
    /// The variables the statements need passed in: those declared between the place of the new
    /// function and the selection. Null when one of them cannot be a parameter.
    /// </summary>
    private static List<Variable>? Parameters(RefactoringContext context, Selection selected, int insertion)
    {
        var bindings = Bindings(context);
        var parameters = new List<Variable>();
        var known = new HashSet<SymID>();

        foreach (var name in context.NamesIn(selected.Start, selected.End))
        {
            if (name.Symbol == SymID.Invalid || !known.Add(name.Symbol)) continue;
            if (!context.Result.Syms.GetByID(name.Symbol, out var symbol)) return null;

            if (!bindings.TryGetValue(name.Symbol, out var binding))
            {
                if (symbol.Kind == IR.SymbolKind.TypeParam && !IsDeclaredIn(context, symbol, selected)) return null;
                continue;
            }

            if (binding.Offset < insertion || binding.Offset >= selected.Start && binding.Offset < selected.End || IsTopLevel(context, binding.Node)) continue;
            if (binding.Offset >= selected.End || binding.Node is LocalFunctionDecl or FunctionDecl or ClassDecl or EnumDecl or ImportStmt) return null;
            if (!CanCopy(context, selected, binding.Name) || TypeIn(context, selected, name.Symbol, symbol.Type) is not { } type) return null;

            parameters.Add(new Variable(symbol.Name, type));
        }

        return parameters;
    }

    /// <summary>
    /// The variables declared in the selection that the code after it reads, at most one. Null when
    /// there are more or when it cannot be handed out.
    /// </summary>
    private static List<Variable>? Outputs(RefactoringContext context, Selection selected)
    {
        var after = context.NamesIn(selected.End, context.Text.Length).Select(name => name.Symbol).ToHashSet();
        var outputs = Bindings(context).Values
            .Where(binding => binding.Offset >= selected.Start && binding.Offset < selected.End && after.Contains(binding.Name.Sym))
            .ToList();
        if (outputs.Count == 0) return [];
        if (outputs is not [{ Node: LocalDecl local, Name: var name }] || !selected.Statements.Contains(local)) return null;

        var isCaptured = NamesInFunctions(selected.Statements).Any(captured => captured.Sym == name.Sym);
        if (isCaptured && !context.Usage.IsConstant(name)) return null;
        if (!context.Result.Syms.GetByID(name.Sym, out var symbol) || !context.Result.Types.GetByID(symbol.Type, out var type)) return null;

        var attribute = local.Variables.First(variable => variable.Name == name).Attribute;
        return TypeSyntax.Of(type) is { } written ? [new Variable(name.Name, written, local.IsMutable, attribute == null ? "" : $" <{attribute}>")] : null;
    }

    /// <summary>Every variable the file declares, with the node declaring it and where its name stands.</summary>
    private static Dictionary<SymID, (NameRef Name, Node Node, int Offset)> Bindings(RefactoringContext context)
    {
        return context.Nodes
            .SelectMany(node => VariableUsage.NamesBoundBy(node).Select(name => (Name: name, Node: node, Offset: context.Start(name.Span))))
            .Where(binding => binding.Name.Sym != SymID.Invalid)
            .DistinctBy(binding => binding.Name.Sym)
            .ToDictionary(binding => binding.Name.Sym);
    }

    private static bool IsTopLevel(RefactoringContext context, Node node)
    {
        return node is Decl or ImportStmt && context.Blocks[0].Any(statement => ReferenceEquals(statement is ExportStmt export ? export.Declaration : statement, node));
    }

    private static bool IsDeclaredIn(RefactoringContext context, Symbol symbol, Selection selected)
    {
        return context.NamesIn(selected.Start, selected.End).Any(name => name.Role == NameRole.TypeParameter && name.Name == symbol.Name);
    }

    /// <summary>
    /// Whether a parameter holding the value <paramref name="variable"/> has when the function is
    /// called stands in for the variable itself: nothing assigns it while the function runs, and
    /// no function created there keeps looking at it later.
    /// </summary>
    private static bool CanCopy(RefactoringContext context, Selection selected, NameRef variable)
    {
        if (context.Usage.IsConstant(variable)) return true;

        var isAssigned = selected.Statements.SelectMany(statement => NodeTree.Index(statement).Values).SelectMany(AssignedBy).Any(name => name.Sym == variable.Sym);
        return !isAssigned && !NamesInFunctions(selected.Statements).Any(name => name.Sym == variable.Sym) && !context.Usage.IsShared(variable);
    }

    private static IEnumerable<NameRef> AssignedBy(Node node) => node switch
    {
        AssignStmt assignment => assignment.Targets.OfType<NameExpr>().Select(target => target.Name),
        IncDecExpr { Target: NameExpr target } => [target.Name],
        FunctionDecl { NamePath: [var name] } => [name],
        _ => []
    };

    /// <summary>The names read or assigned in the functions the statements create.</summary>
    private static IEnumerable<NameRef> NamesInFunctions(List<Stmt> statements)
    {
        return statements
            .SelectMany(VariableUsage.OwnNodes)
            .Where(VariableUsage.IsFunction)
            .SelectMany(function => NodeTree.Index(function).Values)
            .OfType<NameExpr>()
            .Select(name => name.Name);
    }

    /// <summary>
    /// The type a variable has in the selection as written in source: what a check around the
    /// selection narrowed it to when every use there agrees, otherwise the type it is declared with.
    /// </summary>
    private static string? TypeIn(RefactoringContext context, Selection selected, SymID symbol, TypID declared)
    {
        var used = selected.Statements
            .SelectMany(statement => NodeTree.Index(statement).Values)
            .OfType<NameExpr>()
            .Where(name => name.Name.Sym == symbol)
            .Select(name => name.Type)
            .Distinct()
            .ToList();
        return context.Result.Types.GetByID(used is [var narrowed] ? narrowed : declared, out var type) ? TypeSyntax.Of(type) : null;
    }

    private static string FunctionText(RefactoringContext context, Selection selected, string indent, string name, List<Variable> parameters, List<Variable> outputs)
    {
        var lineBreak = SourceText.LineBreak(context.Text);
        var inner = indent + SourceText.IndentUnit(context.Text);
        var signature = string.Join(", ", parameters.Select(parameter => $"{parameter.Name}: {parameter.Type}"));

        var text = new StringBuilder();
        text.Append($"{indent}local function {name}({signature}){(outputs is [var output] ? ": " + output.Type : "")}{lineBreak}");
        text.Append(Reindented(context, selected, inner)).Append(lineBreak);
        if (outputs.Count > 0) text.Append($"{inner}return {outputs[0].Name}{lineBreak}");
        return text.Append($"{indent}end{lineBreak}{lineBreak}").ToString();
    }

    /// <summary>
    /// The lines of the selection with their common indentation replaced by <paramref name="indent"/>.
    /// A line that starts inside of a string is part of its text and stays as it is.
    /// </summary>
    private static string Reindented(RefactoringContext context, Selection selected, string indent)
    {
        var strings = context.Tokens.Where(token => !token.IsComment && token.Text.Contains('\n')).ToList();
        var lines = new List<(string Text, bool IsText)>();
        for (var start = selected.FirstLine; start < selected.LastLineEnd; start = SourceText.NextLine(context.Text, start))
        {
            var end = Math.Min(SourceText.NextLine(context.Text, start), selected.LastLineEnd);
            lines.Add((context.Text[start..end], strings.Any(token => token.Start < start && start < token.End)));
        }

        var common = lines
            .Where(line => !line.IsText && line.Text.Trim().Length > 0)
            .Min(line => line.Text.Length - line.Text.TrimStart(' ', '\t').Length);
        return string.Concat(lines.Select(line => line.IsText || line.Text.Trim().Length == 0 ? line.Text : indent + line.Text[common..]));
    }
}
