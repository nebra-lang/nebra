using System.Text.RegularExpressions;

namespace Nebra.Compiler.Codegen;

/// <summary>The Lua a setting such as <c>import_statement</c> holds, which the output repeats among code of its own.</summary>
internal static partial class LuaTemplate
{
    /// <summary><paramref name="template"/> reading each of its globals by what <paramref name="global"/> gives for the name.</summary>
    public static string WithGlobals(string template, Func<string, string> global) =>
        Token().Replace(template, token => token.Groups["global"].Success && LuaLimits.IsName(token.Value) ? global(token.Value) : token.Value);

    [GeneratedRegex("""
        "(?:\\.|[^"\\])*" | '(?:\\.|[^'\\])*' | \[\[.*?\]\] | %\w+ | \.\.\.? | [.:]\s*\w+ | \d\w* | \w+(?=\s*=(?!=)) | (?<global>[A-Za-z_]\w*)
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Token();
}
