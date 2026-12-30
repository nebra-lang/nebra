using Nebra.Configuration;
using Nebra.IR;

namespace Nebra.Compiler.Codegen;

/// <summary>The Lua setting and reading the global a package is reachable as.</summary>
internal static class RuntimeGlobal
{
    private const string Globals = "_G";

    /// <summary>
    /// The statements storing <paramref name="value"/> in the <c>runtime_global</c> of the project, with what
    /// <paramref name="global"/> gives for the name of a global they use.
    /// </summary>
    public static IEnumerable<string> Export(Config config, string value, Func<string, string> global)
    {
        var name = config.RuntimeGlobal!;
        if (!string.IsNullOrWhiteSpace(config.RuntimeExport))
            return [Fill(LuaTemplate.WithGlobals(config.RuntimeExport, global), name, value)];
        var globals = global(Globals);
        if (!name.Contains('.')) return [$"{globals}[{LuaString.Quote(name)}] = {value}"];

        return [.. TablesAround($"{globals}.{name}").Skip(1).Select(table => $"{table} = {table} or {{}}"), $"{globals}.{name} = {value}"];
    }

    /// <summary>The <c>runtime_export</c> <paramref name="template"/> for the global <paramref name="name"/> and what it is set to.</summary>
    public static string Fill(string template, string name, string value) => template.Replace("%name", LuaString.Quote(name)).Replace("%value", value);

    /// <summary>The expression reading the global <paramref name="name"/>, which gives <c>nil</c> also when a table on the way to it is missing.</summary>
    public static string Read(string name) =>
        IsPath(name) ? string.Join(" and ", [.. TablesAround(name), name]) : $"{Globals}[{LuaString.Quote(name)}]";

    /// <summary>The variable <see cref="Read"/> starts at for the global <paramref name="name"/>.</summary>
    public static string RootOf(string name) => IsPath(name) ? name.Split('.')[0] : Globals;

    /// <summary>Whether <paramref name="name"/> is a name, or names joined by dots, that Lua reads as a variable.</summary>
    public static bool IsPath(string name) => name.Split('.').All(LuaLimits.IsName);

    /// <summary>Whether <paramref name="name"/> stands for the table of all globals, and so for no global of a package.</summary>
    public static bool IsEnvironment(string name) => name == Globals || name.Split('.')[0] == "_ENV";

    /// <summary>The tables the variable at <paramref name="path"/> lies in, from the outermost to the innermost.</summary>
    private static IEnumerable<string> TablesAround(string path)
    {
        for (var dot = path.IndexOf('.'); dot >= 0; dot = path.IndexOf('.', dot + 1)) yield return path[..dot];
    }
}
