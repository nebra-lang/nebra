using System.Text.RegularExpressions;
using Nebra.Compiler.Codegen;
using Nebra.Configuration;
using Nebra.IR;

namespace Nebra.Compiler.Passes;

/// <summary>
/// Gives the variables <c>[mangle]</c> covers short names: <c>a</c>, <c>b</c>, <c>c</c> and so on in
/// the order they are declared, so two builds of the same sources give the same names. A name that
/// code outside of the package may use stays as it is.
/// </summary>
public sealed partial class ManglePass() : Pass(PassName, PassScope.PerFile, true)
{
    public const string PassName = "Mangle";

    private const string Letters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>The words Lua keeps for itself that are made of letters alone and short enough to come up.</summary>
    private static readonly HashSet<string> Keywords = ["and", "do", "end", "for", "if", "in", "nil", "not", "or"];

    public override bool Run(PassContext context)
    {
        var settings = context.Config.Mangle;
        if (!settings.Enabled || context.Pkg is not { IsLibrary: false } package || package.Files.FirstOrDefault() != context.File) return true;

        var fileScopes = package.Files.Select(file => file.BindingScopeOverride ?? package.Root).ToHashSet();
        var taken = package.Files.SelectMany(file => Identifier().Matches(file.Content)).Select(match => match.Value)
            .Concat(context.Pkgs.SelectMany(other => other.Syms.ByID.Values).Where(IsFixed).Select(symbol => symbol.Name))
            .ToHashSet(StringComparer.Ordinal);
        var features = LuaFeatureSet.For(context.Config.Target);
        var ofHost = package.Files.SelectMany(file => file.Hir.Body.OfType<ImportStmt>()).Where(import => import is { IsAutomatic: true, IsTypeOnly: true, Alias: not null })
            .Select(import => import.Alias!.Sym).ToHashSet();
        var number = 0;
        foreach (var symbol in package.Syms.ByID.Values.Where(symbol => !LuaEnvironment.IsVariable(symbol.Name, features) && !ofHost.Contains(symbol.ID) && IsMangled(symbol, fileScopes.Contains(symbol.Owner), settings)).OrderBy(symbol => symbol.ID.Value))
        {
            string name;
            do name = NameOf(number++);
            while (Keywords.Contains(name) || taken.Contains(name));

            context.Names.Add(symbol.ID, name);
        }

        return true;
    }

    private static bool IsMangled(Symbol symbol, bool isTopLevel, MangleSection settings)
    {
        if (IsFixed(symbol) || symbol.Name == "self" || symbol.Kind is SymbolKind.Interface or SymbolKind.TypeParam) return false;
        if (symbol.Kind == SymbolKind.Function && settings.KeepFunctionNames) return false;
        if (isTopLevel) return settings.MangleTopLevel;

        var isParameter = symbol.Flags.HasFlag(SymbolFlags.Parameter) && !symbol.Flags.HasFlag(SymbolFlags.Local);
        return isParameter ? settings.MangleParams : settings.MangleLocals;
    }

    /// <summary>Whether something else than a variable of the package goes by the name: a declared one, a global function or a field of a class.</summary>
    private static bool IsFixed(Symbol symbol) => (symbol.Flags & (SymbolFlags.External | SymbolFlags.Global | SymbolFlags.Static)) != 0;

    private static string NameOf(int number)
    {
        var name = Letters[number % Letters.Length].ToString();
        for (number /= Letters.Length; number > 0; number = (number - 1) / Letters.Length) name = Letters[(number - 1) % Letters.Length] + name;
        return name;
    }

    [GeneratedRegex("[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Identifier();
}
