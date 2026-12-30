using System.Text.RegularExpressions;
using Nebra.Compiler.Passes;
using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// The functions of the standard library that the program itself assigns, among those the compiler
/// writes something else for. What the program puts in their place has to be what its code calls, as
/// in Lua, so nothing stands in for them any more.
/// </summary>
internal sealed partial class ReplacedFunctions
{
    public const string Unpack = "unpack";
    public const string TableUnpack = "table.unpack";
    public const string Pairs = "pairs";

    private const string CacheKey = "replaced_functions";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal) { Unpack, TableUnpack, Pairs };

    private readonly Dictionary<PreparsedFile, HashSet<string>> _byFile = [];

    /// <summary>The functions any file of the program assigns.</summary>
    private readonly HashSet<string> _all = new(StringComparer.Ordinal);

    private ReplacedFunctions(PassContext context)
    {
        foreach (var package in context.Pkgs)
        {
            foreach (var file in package.Files.Where(file => !file.IsDeclarationFile && MayAssign(file.Content)))
            {
                var assigned = NodeTree.Index(file.Hir).Values.SelectMany(node => AssignedBy(node, package)).OfType<string>().Where(Known.Contains).ToHashSet(StringComparer.Ordinal);
                if (assigned.Count == 0) continue;

                _byFile[file] = assigned;
                _all.UnionWith(assigned);
            }
        }
    }

    /// <summary>The replaced functions of the running build, which are looked for once.</summary>
    public static ReplacedFunctions Of(PassContext context)
    {
        if (context.Cache.TryGetValue(CacheKey, out var cached) && cached is ReplacedFunctions replaced) return replaced;

        replaced = new ReplacedFunctions(context);
        context.Cache[CacheKey] = replaced;
        return replaced;
    }

    /// <summary>Whether any file of the program assigns <paramref name="function"/>.</summary>
    public bool Contains(string function) => _all.Contains(function);

    /// <summary>Whether <paramref name="file"/> itself assigns <paramref name="function"/>.</summary>
    public bool IsAssignedIn(PreparsedFile file, string function) => _byFile.TryGetValue(file, out var assigned) && assigned.Contains(function);

    /// <summary>Whether <paramref name="source"/> may assign one of the functions, which most files only call.</summary>
    private static bool MayAssign(string source) => Mention().IsMatch(source);

    [GeneratedRegex(@"\b(?:unpack|pairs)\b(?!\s*\()|\bfunction\s+(?:\w+\s*\.\s*)*(?:unpack|pairs)\b")]
    private static partial Regex Mention();

    private static IEnumerable<string?> AssignedBy(Node node, PackageContext package) => node switch
    {
        AssignStmt assignment => assignment.Targets.Select(target => PathOf(target, package)),
        FunctionDecl { MethodName: null } function when !IsLocal(function.NamePath[0], package) => [string.Join('.', function.NamePath.Select(name => name.Name))],
        FunctionCallExpr { Callee: NameExpr { Name: { Name: "rawset" } rawset }, Arguments: [var table, StringLiteralExpr key, ..] } when !IsLocal(rawset, package) =>
            [Member(PathOf(table, package), key.Value)],
        _ => [],
    };

    /// <summary>The name <paramref name="place"/> has in the standard library, such as <c>table.unpack</c> for <c>_G.table["unpack"]</c>, or <c>null</c> for any other place.</summary>
    private static string? PathOf(Expr place, PackageContext package) => place switch
    {
        ParenExpr parenthesized => PathOf(parenthesized.Inner, package),
        TypeCastExpr cast => PathOf(cast.Inner, package),
        NameExpr { Name: var name } when !IsLocal(name, package) => name.Name,
        DotAccessExpr access => Member(PathOf(access.Object, package), access.FieldName.Name),
        IndexAccessExpr { Index: StringLiteralExpr key } access => Member(PathOf(access.Object, package), key.Value),
        _ => null,
    };

    private static string? Member(string? owner, string name) => owner switch
    {
        null => null,
        "_G" or "_ENV" => name,
        _ => $"{owner}.{name}",
    };

    /// <summary>Whether <paramref name="name"/> is a variable of the program that hides the global of this name.</summary>
    private static bool IsLocal(NameRef name, PackageContext package) =>
        package.Syms.GetByID(name.Sym, out var symbol) && (symbol.Flags & (SymbolFlags.External | SymbolFlags.Global)) == 0;
}
