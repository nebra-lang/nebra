using System.Text;
using Nebra.Doc;

namespace Nebra.Compiler.Declarations;

/// <summary>
/// Writes a parsed <see cref="DocComment"/> back as LuaCATS <c>---</c> lines, so a generated
/// declaration keeps the documentation of what it declares.
/// </summary>
internal static class DocCommentWriter
{
    /// <summary>Writes the lines of <paramref name="doc"/>, or nothing without a comment.</summary>
    public static void Write(StringBuilder text, string indent, DocComment? doc)
    {
        if (doc == null || doc.IsEmpty) return;

        void Line(string content) => text.Append(indent).Append("---").Append(content).Append('\n');
        void Text(string content) => Line(content.Length > 0 ? " " + content : "");

        if (!string.IsNullOrEmpty(doc.Summary)) Text(doc.Summary);
        foreach (var paragraph in LinesOf(doc.Remarks).Select(paragraph => paragraph.Trim()).Where(paragraph => paragraph.Length > 0))
        {
            Line("");
            Text(paragraph);
        }

        foreach (var parameter in doc.Params)
            Line($"@param {parameter.Name}{(parameter.Optional ? "?" : "")}{Part(" ", parameter.TypeText)}{Part(" - ", parameter.Description)}");
        foreach (var result in doc.Returns)
            Line($"@return{Part(" ", result.TypeText)}{Part(" ", result.Name)}{Part(" #", result.Description)}");
        foreach (var generic in doc.Generics) Line($"@generic {generic.Name}{Part(": ", generic.Bound)}");
        foreach (var overload in doc.Overloads) Line("@overload " + overload.Raw);
        foreach (var example in doc.Examples)
        {
            Line("@example");
            foreach (var line in LinesOf(example)) Text(line);
        }

        foreach (var reference in doc.See) Line("@see " + reference);

        if (doc.Async) Line("@async");
        if (doc.NoDiscard) Line("@nodiscard");
        if (!string.IsNullOrEmpty(doc.Since)) Line("@since " + doc.Since);
        if (doc.Deprecated) Line("@deprecated" + Part(" ", doc.DeprecatedReason));
        if (doc.Visibility != DocVisibility.Default) Line("@" + doc.Visibility.ToString().ToLowerInvariant());
        foreach (var (tag, values) in doc.Custom)
        {
            foreach (var value in values) Line($"@{tag}{Part(" ", value)}");
        }
    }

    private static IEnumerable<string> LinesOf(string content) =>
        content.Length == 0 ? [] : content.Split('\n').Select(line => line.TrimEnd('\r'));

    private static string Part(string separator, string? value) => string.IsNullOrEmpty(value) ? "" : separator + value;
}
