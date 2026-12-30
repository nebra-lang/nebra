using System.Text;
using System.Text.RegularExpressions;

namespace Nebra;

/// <summary>
/// Rewrites the names of the old <c>lux</c> toolchain in a text file. In a program, names of files
/// are only looked for in strings and comments, because <c>sensor.lux</c> and <c>lux:test()</c>
/// are code there. In any other text there is no such difference, so each <c>.lux</c> at the end
/// of a word counts as a file.
/// </summary>
internal static partial class MigratedText
{
    /// <summary>
    /// All names are ASCII. Latin-1 maps every byte to one character and back, so a file keeps the
    /// bytes that are not replaced, whatever its encoding is.
    /// </summary>
    private static readonly Encoding Bytes = Encoding.Latin1;

    /// <summary>Returns the new content of the file and how many names were replaced in it.</summary>
    public static (byte[] Content, int Replacements) Rewrite(byte[] content, string extension)
    {
        var replacements = 0;
        var text = Bytes.GetString(content);
        var rewritten = LiteralsOf(extension) is { } literals ? RewriteProgram(text) : RewriteText(text);
        return (Bytes.GetBytes(rewritten), replacements);

        string RewriteText(string part) => NameInText().Replace(NameAnywhere().Replace(part, Renamed), Renamed);

        string RewriteProgram(string program)
        {
            var rewrittenProgram = new StringBuilder();
            var position = 0;
            foreach (Match literal in literals.Matches(program))
            {
                rewrittenProgram.Append(NameAnywhere().Replace(program[position..literal.Index], Renamed));
                rewrittenProgram.Append(IsInterpolated(literal.Value) ? RewriteInterpolated(literal.Value) : RewriteText(literal.Value));
                position = literal.Index + literal.Length;
            }

            return rewrittenProgram.Append(NameAnywhere().Replace(program[position..], Renamed)).ToString();
        }

        string RewriteInterpolated(string literal) => string.Concat(BracedPart().Split(literal).Select((part, index) => index % 2 == 0 ? RewriteText(part) : RewriteProgram(part)));

        string Renamed(Match name)
        {
            replacements++;
            return name.Value.EndsWith(".lux", StringComparison.Ordinal)
                ? name.Value[..^"lux".Length] + "neb"
                : name.Value.Replace("lux", "nebra").Replace("LUX", "NEBRA");
        }
    }

    private static bool IsInterpolated(string literal) => literal[0] is '`' or 'f' or 'F';

    private static Regex? LiteralsOf(string extension) => extension.ToLowerInvariant() switch
    {
        ".lux" or ".neb" or ".lua" => LuaLiteral(),
        ".js" or ".mjs" or ".cjs" or ".ts" => JavaScriptLiteral(),
        ".py" => PythonLiteral(),
        _ => null,
    };

    /// <summary>
    /// Names that belong to the toolchain wherever they stand: its reserved identifiers, its
    /// environment variables, and the extension in a regular expression.
    /// </summary>
    [GeneratedRegex("""
        (?<![A-Za-z0-9_])__lux(?=_|(?![A-Za-z0-9_]))
        |(?<![A-Za-z0-9_])LUX(?=_(?:HOME|REGISTRY|VERSION|INSTALL_DIR|BIN_DIR)(?![A-Za-z0-9_]))
        |\\\.lux(?![A-Za-z0-9_])
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex NameAnywhere();

    /// <summary>Names of files, of the test module, and calls of the command line tool.</summary>
    [GeneratedRegex("""
        \.lux(?![A-Za-z0-9_])
        |(?<![A-Za-z0-9_])lux(?=_modules(?![A-Za-z0-9_])|:test(?![A-Za-z0-9_]))
        |(?<![A-Za-z0-9_.-])lux(?=\.(?:toml|lock)(?![A-Za-z0-9_]))
        |(?<![A-Za-z0-9_.-])lux(?=[ \t]+(?:build|watch|run|init|create|install|add|remove|rm|registry|pm|docs|test|compile|repl|lps|check|upgrade|version|help|migrate)(?![A-Za-z0-9_-]))
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex NameInText();

    /// <summary>The code in an interpolated string, with one level of braces inside of it.</summary>
    [GeneratedRegex("""(\{(?:[^{}]|\{[^{}]*\})*\})""")]
    private static partial Regex BracedPart();

    [GeneratedRegex("""
        --\[(?<comment>=*)\[.*?(?:\]\k<comment>\]|\z)
        |--[^\n]*
        |\[(?<string>=*)\[.*?(?:\]\k<string>\]|\z)
        |"(?:\\.|[^"\\\n])*"
        |'(?:\\.|[^'\\\n])*'
        |`(?:\\.|[^`\\])*`
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline)]
    private static partial Regex LuaLiteral();

    [GeneratedRegex("""
        //[^\n]*
        |/\*.*?(?:\*/|\z)
        |"(?:\\.|[^"\\\n])*"
        |'(?:\\.|[^'\\\n])*'
        |`(?:\\.|[^`\\])*`
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline)]
    private static partial Regex JavaScriptLiteral();

    [GeneratedRegex("""
        \#[^\n]*
        |[fF]?(?:\"{3}.*?(?:\"{3}|\z)|'{3}.*?(?:'{3}|\z))
        |[fF]?"(?:\\.|[^"\\\n])*"
        |[fF]?'(?:\\.|[^'\\\n])*'
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline)]
    private static partial Regex PythonLiteral();
}
