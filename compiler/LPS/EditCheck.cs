using Nebra.Compiler;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Nebra.Diagnostics;
using Nebra.IR;

namespace Nebra.LPS;

/// <summary>
/// Compiles a file the way an edit would leave it, so the language server offers no edit that
/// breaks the file or makes a call reach something else. Editors ask again with every move of the
/// cursor, so what came out is remembered as long as the file stays as it is.
/// </summary>
public static class EditCheck
{
    private static readonly ConditionalWeakTable<AnalysisResult, ConcurrentDictionary<(string Edit, string? Added), bool>> Verdicts = new();
    private static readonly ConditionalWeakTable<AnalysisResult, ConcurrentDictionary<string, List<Diagnostic>?>> Errors = new();

    /// <summary>
    /// The errors the file has after <paramref name="edit"/> and does not have before, or null when
    /// it cannot be compiled then.
    /// </summary>
    public static IReadOnlyList<Diagnostic>? NewErrors(AnalysisResult result, SourceEdit edit)
    {
        return Errors.GetOrCreateValue(result).GetOrAdd(edit.ToString(), _ => Compile(result, edit.Apply()) is { } edited ? NewErrors(result, edited) : null);
    }

    /// <summary>
    /// Whether the file compiles as before and every call, operator and loop still picks what it
    /// picked, which depends on the types of the operands and not on their values alone.
    /// <paramref name="added"/> names a function the edit adds, whose call is new.
    /// </summary>
    public static bool KeepsMeaning(AnalysisResult result, SourceEdit edit, string? added = null)
    {
        return Verdicts.GetOrCreateValue(result).GetOrAdd((edit.ToString(), added),
            _ => Compile(result, edit.Apply()) is { } edited && NewErrors(result, edited).Count == 0 && Choices.Of(result, null).Matches(Choices.Of(edited, added)));
    }

    private static AnalysisResult? Compile(AnalysisResult result, string text)
    {
        var path = Path.GetFullPath(result.FilePath);
        var config = result.Snapshot.Config.Clone();
        var overrides = new Dictionary<string, string>(config.SourceOverrides, SourcePaths.Comparer);
        foreach (var (file, parsed) in result.Snapshot.ParsedInstead) overrides[file] = parsed;
        overrides[path] = text;
        config.SourceOverrides = overrides;

        var snapshot = WorkspaceSnapshot.Build(0, config, [new SourceDocument(path, text, result.Uri)], new Dictionary<string, string>(), isWorkspace: false);
        return snapshot.Failure == null ? snapshot.GetResult(path) : null;
    }

    /// <summary>The errors of <paramref name="after"/> that are more than <paramref name="before"/> has of the same message, wherever they stand.</summary>
    private static List<Diagnostic> NewErrors(AnalysisResult before, AnalysisResult after)
    {
        var known = ErrorsOf(before).ToDictionary(errors => errors.Key, errors => errors.Count());
        return ErrorsOf(after).SelectMany(errors => errors.Skip(known.GetValueOrDefault(errors.Key))).ToList();
    }

    private static IEnumerable<IGrouping<(DiagnosticCode Code, string Message), Diagnostic>> ErrorsOf(AnalysisResult result)
    {
        return result.Diagnostics
            .Where(diagnostic => diagnostic.Level == DiagnosticLevel.Error)
            .GroupBy(diagnostic => (diagnostic.Code, diagnostic.Message));
    }

    /// <summary>
    /// What the types in a file decide about the code generated for it. Calls are counted, since an
    /// edit never adds or drops one; an operator may be written out more than once.
    /// </summary>
    private sealed class Choices
    {
        private readonly Dictionary<string, int> _calls = new();
        private readonly HashSet<string> _operators = [];
        private readonly DeclaredTypeNames _names;

        private Choices(DeclaredTypeNames names) => _names = names;

        public static Choices Of(AnalysisResult result, string? added)
        {
            var choices = new Choices(new DeclaredTypeNames(result.Types));
            foreach (var node in NodeTree.Index(result.Hir).Values) choices.Add(node, result, added);
            return choices;
        }

        public bool Matches(Choices other)
        {
            return _operators.SetEquals(other._operators) && _calls.Count == other._calls.Count
                && _calls.All(call => other._calls.GetValueOrDefault(call.Key) == call.Value);
        }

        private void Add(Node node, AnalysisResult result, string? added)
        {
            switch (node)
            {
                case FunctionCallExpr { Callee: NameExpr callee } when callee.Name.Name == added:
                    break;
                case FunctionCallExpr call:
                    AddCall($"({ParametersOf(call.Callee, result)}) {call.Extension?.LuaName} {call.OverloadName} {call.CallbackPosition}");
                    break;
                case MethodCallExpr call:
                    AddCall($":{call.MethodName.Name} {call.OverloadName} {call.Extension?.LuaName} {call.CallbackPosition}");
                    break;
                case NewExpr creation:
                    AddCall($"new {creation.ClassName.Name} {creation.OverloadName}");
                    break;
                case SuperCallExpr call:
                    AddCall($"super {call.OverloadName}");
                    break;
                case AwaitExpr awaited:
                    AddCall($"await {awaited.CallbackPosition}");
                    break;
                case BinaryExpr { Extension: not null } or BinaryExpr { IsRange: true } or BinaryExpr { JoinsText: true } or BinaryExpr { OverloadName: not null }:
                    var binary = (BinaryExpr)node;
                    _operators.Add($"{binary.Op} {binary.Extension?.LuaName} {binary.IsRange} {binary.JoinsText} {binary.OverloadName}");
                    break;
                case UnaryExpr { Extension: { } extension } unary:
                    _operators.Add($"{unary.Op} {extension.LuaName}");
                    break;
                case DotAccessExpr access when access.Extension != null || access.OverloadName != null:
                    _operators.Add($".{access.FieldName.Name} {access.Extension?.LuaName} {access.OverloadName}");
                    break;
                case IndexAccessExpr access when access.Extension != null || access.UsesIndexOperator:
                    _operators.Add($"[] {access.Extension?.LuaName} {access.Setter?.LuaName} {access.OverloadName} {access.SetterOverloadName}");
                    break;
                case IncDecExpr { OverloadName: { } stepped }:
                    _operators.Add($"++ {stepped}");
                    break;
                case NameExpr { OverloadName: { } overload } method:
                    _operators.Add($"{method.Name.Name} {overload}");
                    break;
                case NameExpr { EnumMember: { } member } name:
                    _operators.Add($"{name.Enum?.Name}.{member.Name}");
                    break;
                case GenericForStmt loop:
                    AddCall($"for {loop.CallsIteratorMethod} {loop.ChecksIteratorAtRuntime} {loop.RunsOverRange}");
                    break;
            }
        }

        private void AddCall(string call) => _calls[call] = _calls.GetValueOrDefault(call) + 1;

        /// <summary>The parameter types that tell the overload a call picks from the others of its name.</summary>
        private string ParametersOf(Expr callee, AnalysisResult result)
        {
            var called = callee is NameExpr { CallsResolvedOverload: true } name && result.Syms.GetByID(name.Name.Sym, out var overload) ? overload.Type : callee.Type;
            return result.Types.GetByID(called, out var type) && type is FunctionType function ? OverloadSignature.Key(function, false, _names.Of) : "";
        }
    }
}
