using Nebra.Doc;

namespace Nebra.LPS.Tests.Tooling;

public sealed class MarkdownHtmlTests
{
    [Theory]
    [InlineData("text", "<p>text</p>")]
    [InlineData("one\ntwo\n\nthree", "<p>one\ntwo</p>\n<p>three</p>")]
    [InlineData("## Title ##", "<h2>Title</h2>")]
    [InlineData("#hash", "<p>#hash</p>")]
    [InlineData("---", "<hr>")]
    [InlineData("> quoted\n> text", "<blockquote>\n<p>quoted\ntext</p>\n</blockquote>")]
    [InlineData("- one\n- two", "<ul>\n<li>one</li>\n<li>two</li>\n</ul>")]
    [InlineData("text:\n- one", "<p>text:</p>\n<ul>\n<li>one</li>\n</ul>")]
    [InlineData("2. two\n3. three", "<ol start=\"2\">\n<li>two</li>\n<li>three</li>\n</ol>")]
    [InlineData("- one\n\n  more\n- two", "<ul>\n<li><p>one</p>\n<p>more</p></li>\n<li><p>two</p></li>\n</ul>")]
    [InlineData("- one\n  - inner\n- two", "<ul>\n<li>one\n<ul>\n<li>inner</li>\n</ul></li>\n<li>two</li>\n</ul>")]
    [InlineData("```lua\na < b\n\n# c\n```\nend", "<pre><code class=\"language-lua\">a &lt; b\n\n# c</code></pre>\n<p>end</p>")]
    [InlineData("```\nopen", "<pre><code>open</code></pre>")]
    [InlineData("| a | b |\n|---|:-:|\n| 1 | x \\| y |", "<table>\n<thead>\n<tr><th>a</th><th>b</th></tr>\n</thead>\n<tbody>\n<tr><td>1</td><td>x | y</td></tr>\n</tbody>\n</table>")]
    public void BlocksAreRendered(string markdown, string html) => Assert.Equal(html, MarkdownHtml.Render(markdown));

    [Theory]
    [InlineData("**bold** and *italic*", "<strong>bold</strong> and <em>italic</em>")]
    [InlineData("__bold__ and _italic_", "<strong>bold</strong> and <em>italic</em>")]
    [InlineData("***both***", "<strong><em>both</em></strong>")]
    [InlineData("some_snake_case and 2 * 3 * 4", "some_snake_case and 2 * 3 * 4")]
    [InlineData("`a < b` and ``x ` y``", "<code>a &lt; b</code> and <code>x ` y</code>")]
    [InlineData("`**a**`", "<code>**a**</code>")]
    [InlineData("~~old~~", "<del>old</del>")]
    [InlineData("\\*text\\*", "*text*")]
    [InlineData("[the *docs*](https://example.com/a_(b) \"title\")", "<a href=\"https://example.com/a_(b)\">the <em>docs</em></a>")]
    [InlineData("![image](a.png)", "<img src=\"a.png\" alt=\"image\">")]
    [InlineData("see https://example.com/a?b=1&c=2.", "see <a href=\"https://example.com/a?b=1&amp;c=2\">https://example.com/a?b=1&amp;c=2</a>.")]
    [InlineData("[x](javascript:alert)", "[x](javascript:alert)")]
    [InlineData("<script>alert(1)</script>", "&lt;script&gt;alert(1)&lt;/script&gt;")]
    public void TextIsRendered(string markdown, string html) => Assert.Equal(html, MarkdownHtml.RenderInline(markdown));
}
