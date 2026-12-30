using Nebra.IR;

namespace Nebra.Compiler.Declarations;

/// <summary>
/// Tells declarations written by hand from those a build generated under the same name, which are
/// next to each other in a project with <c>output = "."</c>.
/// </summary>
internal static class HandwrittenDeclarations
{
    private const string ModuleStart = "declare module ";

    /// <summary>
    /// Whether the file at <paramref name="path"/> is certainly written by hand: it declares something,
    /// but no module, while generated declarations have one for every file with exports.
    /// </summary>
    public static bool Are(string path)
    {
        if (!PreparsedFile.IsDeclarationPath(path) || !File.Exists(path)) return false;

        try
        {
            var lines = File.ReadAllLines(path);
            return lines.Any(line => line.Trim().Length > 0) && !lines.Any(line => line.TrimStart().StartsWith(ModuleStart, StringComparison.Ordinal));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
