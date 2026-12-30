using System.Text;

namespace Nebra.Doc;

/// <summary>
/// Renders a <see cref="DocComment"/> as Markdown for LSP <c>Hover</c>,
/// signature/completion documentation, and the doc-site generator. Sections
/// emit only when populated so the resulting blocks stay tight.
/// </summary>
public static class DocMarkdown
{
    /// <param name="doc">The comment to render.</param>
    /// <param name="includeDeprecation">Whether to begin with the notice of a deprecated declaration.</param>
    public static string Render(DocComment doc, bool includeDeprecation = true)
    {
        var markdown = new StringBuilder();
        if (doc.Deprecated && includeDeprecation)
            Paragraph(markdown, "**Deprecated**" + (doc.DeprecatedReason == null ? "" : " - " + doc.DeprecatedReason));

        Paragraph(markdown, doc.Summary);
        Paragraph(markdown, doc.Remarks);

        Section(markdown, "Type parameters", doc.Generics.Select(generic =>
            Described($"`{generic.Name}`" + (generic.Bound == null ? "" : $" extends `{generic.Bound}`"), generic.Description)));
        Section(markdown, "Fields", doc.Fields.Select(DescribedParam));
        Section(markdown, "Parameters", doc.Params.Select(DescribedParam));
        Section(markdown, "Returns", doc.Returns.Select(Returned));
        Section(markdown, "Throws", doc.Throws);
        Section(markdown, "Overloads", doc.Overloads.Select(overload => $"`{overload.Raw}`"));

        foreach (var example in doc.Examples)
            Paragraph(markdown, "**Example:**\n" + (example.Split('\n').Any(MarkdownHtml.IsFence) ? "\n" + example : $"```nebra\n{example}\n```"));

        foreach (var (tag, texts) in doc.Custom)
        {
            foreach (var text in texts)
                Paragraph(markdown, $"**@{tag}** {text}");
        }

        if (doc.Since != null) Paragraph(markdown, $"*Since: {doc.Since}*");
        if (doc.See.Count > 0) Paragraph(markdown, "**See also:** " + string.Join(", ", doc.See.Select(Reference)));

        return markdown.ToString().TrimEnd();
    }

    /// <summary>
    /// Returns just the description for a single parameter, used when
    /// populating <c>SignatureHelp</c> per-parameter docs.
    /// </summary>
    public static string? ParamDescription(DocComment? doc, string paramName)
    {
        var description = doc?.Params.FirstOrDefault(p => string.Equals(p.Name, paramName, StringComparison.Ordinal))?.Description;
        return string.IsNullOrEmpty(description) ? null : description;
    }

    private static void Paragraph(StringBuilder markdown, string text)
    {
        if (text.Length > 0) markdown.Append(text.TrimEnd()).Append("\n\n");
    }

    private static void Section(StringBuilder markdown, string title, IEnumerable<string> items)
    {
        var list = string.Join('\n', items.Select(item => "- " + item.Replace("\n", "\n  ")));
        if (list.Length > 0) Paragraph(markdown, $"**{title}:**\n{list}");
    }

    private static string DescribedParam(DocParam param) =>
        Described($"`{param.Name}{(param.Optional ? "?" : "")}`" + (param.TypeText == null ? "" : $" (`{param.TypeText}`)"), param.Description);

    private static string Returned(DocReturn returned)
    {
        var type = returned.TypeText == null ? "" : $"`{returned.TypeText}`";
        var subject = returned.Name == null ? type : $"`{returned.Name}`" + (type.Length == 0 ? "" : $" ({type})");
        return Described(subject, returned.Description);
    }

    private static string Described(string subject, string description)
    {
        if (subject.Length == 0) return description;
        return description.Length == 0 ? subject : $"{subject} - {description}";
    }

    /// <summary>A name is shown as code; a link or a sentence is Markdown already.</summary>
    private static string Reference(string text) => text.Contains("://") || text.Contains(' ') ? text : $"`{text}`";
}
