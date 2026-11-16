using System.Text;
using GpuCs.Text;

namespace GpuCs.Tests;

// Markdown in and out of the rich text model, and Markdown formatted as it is typed.
public class MarkdownTests
{
    private static RichTextState Doc(string html) => RichTextState.FromHtml(html);
    private static string Html(string md) => RichTextState.FromMarkdown(md).ToHtml();

    private static void Type(RichTextState s, string text)
    {
        foreach (char c in text) s.Insert([c]);
    }

    [Test]
    public async Task TheWriterWritesEachBlockAndMark()
    {
        var s = Doc("<p><b>Bold</b>, <i>italic</i>, <s>struck</s>, <u>under</u>, <code>a`b</code> and <a href=\"https://a.test/x\">a link</a>.</p>"
            + "<ul><li>one<ul><li>nested</li></ul></li><li>two</li></ul><ol><li>first<ol><li>inner</li></ol></li><li>second</li></ol>"
            + "<blockquote><p>said</p><p>again</p></blockquote><pre>x = 1\n```\ny</pre><p>a<br>b</p>");
        await Assert.That(s.ToMarkdown()).IsEqualTo(
            "**Bold**, *italic*, ~~struck~~, <u>under</u>, ``a`b`` and [a link](https://a.test/x).\n\n"
            + "- one\n  - nested\n- two\n1. first\n   1. inner\n2. second\n\n"
            + "> said\n>\n> again\n\n"
            + "````\nx = 1\n```\ny\n````\n\n"
            + "a\\\nb");
    }

    [Test]
    public async Task TheWriterEscapesWhatWouldReadAsMarkdown()
    {
        var s = Doc("<p># not a heading</p><p>1. not a list, 2020. a year</p><p>- nor this</p><p>&gt; nor a quote</p>"
            + "<p>*stars* _under_ snake_case [brackets] &lt;tag&gt; ~tilde~ back\\slash a`tick &amp;amp; ![img]</p>");
        string md = s.ToMarkdown();
        await Assert.That(md).IsEqualTo(
            "\\# not a heading\n\n1\\. not a list, 2020. a year\n\n\\- nor this\n\n\\> nor a quote\n\n"
            + "\\*stars\\* \\_under\\_ snake_case \\[brackets\\] \\<tag> \\~tilde\\~ back\\\\slash a\\`tick \\&amp; \\!\\[img\\]");
        await Assert.That(Html(md)).IsEqualTo(s.ToHtml());
    }

    [Test]
    [Arguments("<p>plain</p>")]
    [Arguments("<p><b>bold</b> <i>italic</i> <u>under</u> <s>struck</s> <code>code</code></p>")]
    [Arguments("<p><a href=\"https://a.test/?q=(1)&amp;r=2 3\"><b>both</b></a></p>")]
    [Arguments("<p>a<br>b</p><p>c &amp; &lt;d&gt;  e</p><p>&nbsp;&nbsp;f&nbsp;</p>")]
    [Arguments("<ul><li>a<ul><li>b<ol><li>c</li></ol></li></ul></li><li>d</li></ul>")]
    [Arguments("<ol><li>a</li><li>b<ul><li>c</li></ul></li><li>d</li></ol><ul><li>e</li></ul>")]
    [Arguments("<blockquote><p>one<br>two</p><p>three</p></blockquote><pre>x = 1\n    y</pre><pre></pre>")]
    [Arguments("<p><b>b<i>bi</i></b><i>i</i> <b>(paren)</b>x <i>a</i><b>b</b></p>")]
    [Arguments("<ul><li></li><li>after<br></li></ul><p>x<br></p>")]
    [Arguments("<h1>Title <i>here</i></h1><p>body</p><h2>Part</h2><h3>Sub</h3><ul><li>a</li></ul><h2># hash</h2>")]
    public async Task MarkdownRoundTrips(string html)
    {
        var s = Doc(html);
        string md = s.ToMarkdown();
        await Assert.That(Html(md)).IsEqualTo(s.ToHtml());
        await Assert.That(RichTextState.FromMarkdown(md).ToMarkdown()).IsEqualTo(md);
    }

    [Test]
    public async Task RandomDocumentsRoundTrip()
    {
        // Words of letters and the characters Markdown reads, with marks and links, in every kind of block.
        var rng = new Random(28);
        string[] pieces = ["a", "word", "*", "_", "**", "~", "`", "[", "]", "(", ")", "<", ">", "#", "-", "+", "1.", "\\", "&amp;", "!", "|", "=", "x_y", "2*3", "http://a.test"];
        string[] open = ["<b>", "<i>", "<u>", "<s>", "<code>"];
        string[] close = ["</b>", "</i>", "</u>", "</s>", "</code>"];
        int failures = 0;
        string first = "";
        for (int doc = 0; doc < 400; doc++)
        {
            // Paragraphs first, then each block's kind: list levels go at most one deeper than the item above.
            int count = rng.Next(1, 6);
            var kinds = new RichBlockKind[count];
            var sb = new StringBuilder();
            for (int b = 0; b < count; b++)
            {
                kinds[b] = (RichBlockKind)rng.Next(8);
                bool code = kinds[b] == RichBlockKind.Code, heading = kinds[b] >= RichBlockKind.Heading1;
                sb.Append("<p>");
                for (int w = 0, words = rng.Next(1, 7); w < words; w++)
                {
                    if (w > 0) sb.Append(rng.Next(8) == 0 && !heading ? "<br>" : " "); // a Markdown heading is one line
                    string piece = pieces[rng.Next(pieces.Length)];
                    piece = piece switch { "<" => "&lt;", ">" => "&gt;", _ => piece };
                    if (code || rng.Next(3) == 0) { sb.Append(piece); continue; }
                    int m = rng.Next(5);
                    bool link = rng.Next(4) == 0;
                    if (link) sb.Append("<a href=\"https://l.test/").Append(rng.Next(3)).Append("\">");
                    sb.Append(open[m]).Append(piece).Append(close[m]);
                    if (link) sb.Append("</a>");
                }
                sb.Append("</p>");
            }
            var s = Doc(sb.ToString());
            int level = -1, at = 0;
            for (int b = 0; b < count; b++)
            {
                bool list = kinds[b] is RichBlockKind.Bullet or RichBlockKind.Numbered;
                level = list ? rng.Next(0, level + 2) : -1;
                s.MoveTo(at);
                s.SetBlock(new RichBlock(kinds[b], Math.Max(level, 0)));
                int next = s.Text[at..].IndexOf('\n');
                at = next < 0 ? s.Length : at + next + 1;
            }
            string md = s.ToMarkdown();
            if (Html(md) != s.ToHtml())
            {
                if (failures++ == 0) first = $"{s.ToHtml()}\n{md}\n{Html(md)}";
            }
        }
        await Assert.That(first).IsEqualTo("");
    }

    [Test]
    public async Task TheReaderReadsCommonMarkdown()
    {
        string md = """
            # Release notes

            Version 2
            ---

            * Faster *startup* and __less__ memory
                continued on a lazy line
            * Links: [docs](https://a.test/docs "The docs"), <https://a.test/raw>, https://a.test/bare. and www.a.test
              1) first
              2) second
            * ![logo](https://a.test/logo.png)

            > Quoted
            text that carries on

            ```csharp
            var x = 1;··
            ```

                indented code

            ***

            Line one··
            line two\
            line three <u>under</u> &copy; 2*3*4 snake_case_name
            """.Replace("··", "  "); // two spaces at a line's end break it
        await Assert.That(Html(md)).IsEqualTo(
            "<h1>Release notes</h1><h2>Version 2</h2>"
            + "<ul><li>Faster <i>startup</i> and <b>less</b> memory continued on a lazy line</li>"
            + "<li>Links: <a href=\"https://a.test/docs\">docs</a>, <a href=\"https://a.test/raw\">https://a.test/raw</a>, "
            + "<a href=\"https://a.test/bare\">https://a.test/bare</a>. and <a href=\"http://www.a.test\">www.a.test</a>"
            + "<ol><li>first</li><li>second</li></ol></li>"
            + "<li><a href=\"https://a.test/logo.png\">logo</a></li></ul>"
            + "<blockquote><p>Quoted text that carries on</p></blockquote>"
            + "<pre>var x = 1;  </pre><pre>indented code</pre>"
            + "<p>Line one<br>line two<br>line three <u>under</u> © 2<i>3</i>4 snake_case_name</p>");
    }

    [Test]
    public async Task PasteMarkdownKeepsItsBlocks()
    {
        var s = new RichTextState();
        s.PasteMarkdown("- one\n- **two**");
        await Assert.That(s.ToHtml()).IsEqualTo("<ul><li>one</li><li><b>two</b></li></ul>");
        s.Undo();
        await Assert.That(s.ToHtml()).IsEqualTo("<p><br></p>");
    }

    [Test]
    public async Task TypingAMarkerAtAParagraphsStartMakesItsBlock()
    {
        var s = new RichTextState { MarkdownShortcuts = true };
        Type(s, "- one");
        await Assert.That(s.ToHtml()).IsEqualTo("<ul><li>one</li></ul>");
        s.SplitBlock();
        s.SplitBlock(); // out of the list
        Type(s, "12. two");
        await Assert.That(s.ToHtml()).IsEqualTo("<ul><li>one</li></ul><ol><li>two</li></ol>");
        s.SplitBlock();
        s.SplitBlock();
        Type(s, "> said");
        s.SplitBlock();
        s.SplitBlock();
        Type(s, "```x");
        await Assert.That(s.ToHtml()).IsEqualTo("<ul><li>one</li></ul><ol><li>two</li></ol><blockquote><p>said</p></blockquote><pre>x</pre>");
        // Undo puts back what was typed, the marker included.
        s.Undo();
        s.Undo();
        await Assert.That(s.ToHtml()).EndsWith("<p>```</p>");
        // Not in a list item, not mid-paragraph, and not with the shortcuts off.
        s = new RichTextState { MarkdownShortcuts = true };
        Type(s, "a - b");
        await Assert.That(s.ToHtml()).IsEqualTo("<p>a - b</p>");
        // "# " to "### " make headings; Enter at a heading's end goes on in a paragraph.
        s = new RichTextState { MarkdownShortcuts = true };
        Type(s, "# Title");
        s.SplitBlock();
        Type(s, "body");
        s.SplitBlock();
        Type(s, "### Small");
        await Assert.That(s.ToHtml()).IsEqualTo("<h1>Title</h1><p>body</p><h3>Small</h3>");
        await Assert.That(s.ToMarkdown()).IsEqualTo("# Title\n\nbody\n\n### Small");
        s.MoveTo(3);
        s.SplitBlock(); // in the middle, both halves stay headings
        await Assert.That(s.ToHtml()).IsEqualTo("<h1>Tit</h1><h1>le</h1><p>body</p><h3>Small</h3>");
        s = new RichTextState();
        Type(s, "- a");
        await Assert.That(s.ToHtml()).IsEqualTo("<p>- a</p>");
    }

    [Test]
    public async Task TypingAClosingDelimiterMarksTheSpan()
    {
        var s = new RichTextState { MarkdownShortcuts = true };
        Type(s, "a **bold** *it* _also_ ~~gone~~ `x*y*z` then");
        await Assert.That(s.ToHtml()).IsEqualTo("<p>a <b>bold</b> <i>it</i> <i>also</i> <s>gone</s> <code>x*y*z</code> then</p>");
        // What follows a closed span isn't marked; Undo gives the delimiters back.
        s = new RichTextState { MarkdownShortcuts = true };
        Type(s, "**b**");
        Type(s, "c");
        await Assert.That(s.ToHtml()).IsEqualTo("<p><b>b</b>c</p>");
        s.Undo();
        s.Undo();
        await Assert.That(s.ToHtml()).IsEqualTo("<p>**b**</p>");
        // Inside words and around spaces nothing changes.
        s = new RichTextState { MarkdownShortcuts = true };
        Type(s, "2*3*4 snake_case_name * a * ** b**");
        await Assert.That(s.ToHtml()).IsEqualTo("<p>2*3*4 snake_case_name * a * ** b**</p>");
    }
}
