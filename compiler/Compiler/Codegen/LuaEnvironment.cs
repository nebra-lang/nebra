using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>
/// What a file does with the table its globals are looked up in. Since Lua 5.2 that is whatever the
/// variable <c>_ENV</c> holds, so a variable of this name keeps it. Lua 5.1 and LuaJIT give a
/// function another table with <c>setfenv</c>. Either way the globals in code the compiler writes,
/// such as <c>type</c>, may be missing where they are used.
/// </summary>
internal sealed class LuaEnvironment
{
    public const string Variable = "_ENV";

    private const string Setter = "setfenv";

    public LuaEnvironment(PackageContext package, PreparsedFile file, LuaFeatureSet features)
    {
        if (!file.Content.Contains(features.HasEnvironmentVariable ? Variable : Setter, StringComparison.Ordinal)) return;

        var nodes = NodeTree.Index(file.Hir).Values;
        if (!features.HasEnvironmentVariable)
        {
            IsReplaced = nodes.Any(node => node is NameExpr { Name.Name: Setter } or DotAccessExpr { FieldName.Name: Setter });
            return;
        }

        IsAssigned = nodes.OfType<AssignStmt>().SelectMany(assignment => assignment.Targets).OfType<NameExpr>().Any(target => IsOfChunk(target.Name));
        IsReplaced = IsAssigned || nodes.SelectMany(VariableUsage.NamesBoundBy).Any(name => name.Name == Variable);

        bool IsOfChunk(NameRef name) => name.Name == Variable && package.Syms.GetByID(name.Sym, out var symbol) && symbol.Flags.HasFlag(SymbolFlags.External);
    }

    /// <summary>Whether code of the file may run with other globals than those the file starts with.</summary>
    public bool IsReplaced { get; }

    /// <summary>Whether the file assigns the <c>_ENV</c> it starts with, which the functions at its top share.</summary>
    public bool IsAssigned { get; }

    /// <summary>Whether a variable called <paramref name="name"/> is the one Lua looks globals up in.</summary>
    public static bool IsVariable(string name, LuaFeatureSet features) => features.HasEnvironmentVariable && name == Variable;
}
