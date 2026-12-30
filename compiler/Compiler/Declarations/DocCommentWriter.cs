using System.Text;
using Nebra.Doc;

namespace Nebra.Compiler.Declarations;

/// <summary>
/// Repeats a <see cref="DocComment"/> as it was written, so a generated declaration keeps the
/// documentation of what it declares.
/// </summary>
internal static class DocCommentWriter
{
    /// <summary>Writes the lines of <paramref name="doc"/>, or nothing without a comment.</summary>
    public static void Write(StringBuilder text, string indent, DocComment? doc)
    {
        foreach (var line in doc?.Lines ?? [])
            text.Append(indent).Append(line.Length == 0 || line.StartsWith('@') ? "---" : "--- ").Append(line).Append('\n');
    }
}
