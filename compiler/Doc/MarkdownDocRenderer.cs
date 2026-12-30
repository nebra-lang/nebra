using System.Text;

namespace Nebra.Doc;

/// <summary>
/// Renders a <see cref="DocSite"/> into a tree of Markdown files: an
/// <c>index.md</c> with the module list and one <c>&lt;module&gt;.md</c>
/// per module under <c>modules/</c>. Output is writable into any static-site
/// generator (MkDocs, Docusaurus, Hugo) without further processing.
/// </summary>
public sealed class MarkdownDocRenderer
{
    /// <summary>The words that stand for something else than themselves in YAML.</summary>
    private static readonly HashSet<string> YamlWords = new(StringComparer.OrdinalIgnoreCase) { "true", "false", "yes", "no", "on", "off", "null", "y", "n" };

    public IReadOnlyDictionary<string, string> Render(DocSite site)
    {
        var pages = new Dictionary<string, string>(StringComparer.Ordinal);
        pages["index.md"] = RenderIndex(site);
        foreach (var module in site.Modules)
            pages[$"modules/{module.Name}.md"] = RenderModule(module);
        return pages;
    }

    public void WriteTo(DocSite site, string outDir)
    {
        Directory.CreateDirectory(outDir);
        foreach (var (rel, content) in Render(site))
        {
            var full = Path.Combine(outDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }
    }

    private static string RenderIndex(DocSite site)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.Append("title: ").AppendLine(EscapeYaml(site.ProjectName));
        if (!string.IsNullOrEmpty(site.ProjectVersion))
            sb.Append("version: ").AppendLine(EscapeYaml(site.ProjectVersion));
        sb.AppendLine("---");
        sb.AppendLine();
        sb.Append("# ").AppendLine(site.ProjectName);
        if (!string.IsNullOrEmpty(site.ProjectVersion))
            sb.Append("Version `").Append(site.ProjectVersion).AppendLine("`");
        sb.AppendLine();
        sb.AppendLine("## Modules");
        sb.AppendLine();
        foreach (var module in site.Modules)
        {
            sb.Append("- [`").Append(module.Name).Append("`](modules/").Append(module.Address).Append(".md)");
            if (!string.IsNullOrEmpty(module.Doc?.Headline))
                sb.Append(" - ").Append(module.Doc.Headline);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string RenderModule(DocModule module)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.Append("title: ").AppendLine(EscapeYaml(module.Name));
        sb.AppendLine("---");
        sb.AppendLine();
        sb.Append("# Module `").Append(module.Name).AppendLine("`");
        sb.AppendLine();

        if (module.Doc != null)
        {
            var rendered = DocMarkdown.Render(module.Doc);
            if (!string.IsNullOrEmpty(rendered)) sb.AppendLine(rendered).AppendLine();
        }

        if (module.Symbols.Count == 0)
        {
            sb.AppendLine("_No exported symbols._");
            return sb.ToString();
        }

        var groups = module.Symbols.GroupBy(s => s.Kind).OrderBy(g => (int)g.Key);
        foreach (var group in groups)
        {
            sb.AppendLine().Append("## ").AppendLine(DocHeadings.Of(group.Key));
            foreach (var symbol in group.OrderBy(s => s.Name, StringComparer.Ordinal))
            {
                sb.AppendLine();
                sb.Append("### `").Append(symbol.Name).AppendLine("`");
                sb.AppendLine();
                sb.AppendLine("```nebra");
                sb.AppendLine(symbol.Signature);
                sb.AppendLine("```");

                if (symbol.BaseTypes.Count > 0)
                    sb.AppendLine().Append("Extends: ").AppendLine(string.Join(", ", symbol.BaseTypes.Select(b => $"`{b}`")));
                if (symbol.Implements.Count > 0)
                    sb.AppendLine().Append("Implements: ").AppendLine(string.Join(", ", symbol.Implements.Select(b => $"`{b}`")));

                if (symbol.Doc != null)
                {
                    var rendered = DocMarkdown.Render(symbol.Doc);
                    if (!string.IsNullOrEmpty(rendered)) sb.AppendLine().AppendLine(rendered);
                }

                if (symbol.Members.Count > 0)
                    RenderMembers(sb, symbol);
            }
        }

        return sb.ToString();
    }

    private static void RenderMembers(StringBuilder sb, DocSymbol symbol)
    {
        var byKind = symbol.Members.GroupBy(m => m.Kind).OrderBy(g => (int)g.Key);
        foreach (var group in byKind)
        {
            sb.AppendLine().Append("#### ").AppendLine(DocHeadings.Of(group.Key));
            foreach (var member in group)
            {
                sb.AppendLine();
                sb.Append("##### `").Append(member.Name).AppendLine("`");
                sb.AppendLine();
                sb.AppendLine("```nebra");
                sb.AppendLine(member.Signature);
                sb.AppendLine("```");
                if (member.Doc != null)
                {
                    var rendered = DocMarkdown.Render(member.Doc);
                    if (!string.IsNullOrEmpty(rendered)) sb.AppendLine().AppendLine(rendered);
                }
            }
        }
    }

    /// <summary>Quotes a text unless YAML reads it as one anyway, which it does not for <c>@scope/name</c> or <c>1.0</c>.</summary>
    private static string EscapeYaml(string s)
    {
        var isPlain = s.Length > 0 && !YamlWords.Contains(s) && char.IsLetter(s[0]) && s[^1] != ' ' && s.All(character => char.IsLetterOrDigit(character) || " ._/-".Contains(character));
        return isPlain ? s : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
