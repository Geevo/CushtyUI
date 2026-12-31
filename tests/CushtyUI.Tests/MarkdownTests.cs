using System.Text;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// Markdown in and out of the rich text model, and Markdown formatted as it is typed.
public class MarkdownTests
{
    private static RichTextState Doc(string html) => RichTextState.FromHtml(html);
    private static string Html(string md) => RichTextState.FromMarkdown(md).ToHtml();

    private static void Type(RichTextState state, string text)
    {
        foreach (char character in text)
        {
            state.Insert([character]);
        }
    }

    [Test]
    public async Task TheWriterWritesEachBlockAndMark()
    {
        var state = Doc(
            "<p><b>Bold</b>, <i>italic</i>, <s>struck</s>, <u>under</u>, <code>a`b</code> and "
            + "<a href=\"https://a.test/x\">a link</a>.</p>"
            + "<ul><li>one<ul><li>nested</li></ul></li><li>two</li></ul>"
            + "<ol><li>first<ol><li>inner</li></ol></li><li>second</li></ol>"
            + "<blockquote><p>said</p><p>again</p></blockquote><pre>x = 1\n```\ny</pre><p>a<br>b</p>");
        await Assert.That(state.ToMarkdown()).IsEqualTo(
            "**Bold**, *italic*, ~~struck~~, <u>under</u>, ``a`b`` and [a link](https://a.test/x).\n\n"
            + "- one\n  - nested\n- two\n1. first\n   1. inner\n2. second\n\n"
            + "> said\n>\n> again\n\n"
            + "````\nx = 1\n```\ny\n````\n\n"
            + "a\\\nb");
    }

    [Test]
    public async Task TheWriterEscapesWhatWouldReadAsMarkdown()
    {
        var state = Doc(
            "<p># not a heading</p><p>1. not a list, 2020. a year</p><p>- nor this</p><p>&gt; nor a quote</p>"
            + "<p>*stars* _under_ snake_case [brackets] &lt;tag&gt; ~tilde~ back\\slash a`tick &amp;amp; ![img]</p>");
        string md = state.ToMarkdown();
        await Assert.That(md).IsEqualTo(
            "\\# not a heading\n\n1\\. not a list, 2020. a year\n\n\\- nor this\n\n\\> nor a quote\n\n"
            + "\\*stars\\* \\_under\\_ snake_case \\[brackets\\] \\<tag> \\~tilde\\~ back\\\\slash a\\`tick "
            + "\\&amp; \\!\\[img\\]");
        await Assert.That(Html(md)).IsEqualTo(state.ToHtml());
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
        var state = Doc(html);
        string md = state.ToMarkdown();
        await Assert.That(Html(md)).IsEqualTo(state.ToHtml());
        await Assert.That(RichTextState.FromMarkdown(md).ToMarkdown()).IsEqualTo(md);
    }

    [Test]
    public async Task RandomDocumentsRoundTrip()
    {
        // Words of letters and the characters Markdown reads, with marks and links, in every kind of block.
        var rng = new Random(28);
        string[] pieces =
        [
            "a", "word", "*", "_", "**", "~", "`", "[", "]", "(", ")", "<", ">", "#", "-", "+", "1.", "\\", "&amp;",
            "!", "|", "=", "x_y", "2*3", "http://a.test",
        ];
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
            for (int block = 0; block < count; block++)
            {
                kinds[block] = (RichBlockKind)rng.Next(8);
                bool code = kinds[block] == RichBlockKind.Code, heading = kinds[block] >= RichBlockKind.Heading1;
                sb.Append("<p>");
                for (int word = 0, words = rng.Next(1, 7); word < words; word++)
                {
                    if (word > 0)
                    {
                        sb.Append(rng.Next(8) == 0 && !heading ? "<br>" : " "); // a Markdown heading is one line
                    }

                    string piece = pieces[rng.Next(pieces.Length)];
                    piece = piece switch { "<" => "&lt;", ">" => "&gt;", _ => piece };
                    if (code || rng.Next(3) == 0)
                    {
                        sb.Append(piece);
                        continue;
                    }

                    int mark = rng.Next(5);
                    bool link = rng.Next(4) == 0;
                    if (link)
                    {
                        sb.Append("<a href=\"https://l.test/").Append(rng.Next(3)).Append("\">");
                    }

                    sb.Append(open[mark]).Append(piece).Append(close[mark]);
                    if (link)
                    {
                        sb.Append("</a>");
                    }
                }

                sb.Append("</p>");
            }

            var state = Doc(sb.ToString());
            int level = -1, at = 0;
            for (int block = 0; block < count; block++)
            {
                bool list = kinds[block] is RichBlockKind.Bullet or RichBlockKind.Numbered;
                level = list ? rng.Next(0, level + 2) : -1;
                state.MoveTo(at);
                state.SetBlock(new RichBlock(kinds[block], Math.Max(level, 0)));
                int next = state.Text[at..].IndexOf('\n');
                at = next < 0 ? state.Length : at + next + 1;
            }

            string md = state.ToMarkdown();
            if (Html(md) != state.ToHtml())
            {
                if (failures++ == 0)
                {
                    first = $"{state.ToHtml()}\n{md}\n{Html(md)}";
                }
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
            + "<li>Links: <a href=\"https://a.test/docs\">docs</a>, "
            + "<a href=\"https://a.test/raw\">https://a.test/raw</a>, "
            + "<a href=\"https://a.test/bare\">https://a.test/bare</a>. "
            + "and <a href=\"http://www.a.test\">www.a.test</a>"
            + "<ol><li>first</li><li>second</li></ol></li>"
            + "<li><a href=\"https://a.test/logo.png\">logo</a></li></ul>"
            + "<blockquote><p>Quoted text that carries on</p></blockquote>"
            + "<pre>var x = 1;  </pre><pre>indented code</pre><hr>"
            + "<p>Line one<br>line two<br>line three <u>under</u> © 2<i>3</i>4 snake_case_name</p>");
    }

    [Test]
    public async Task PasteMarkdownKeepsItsBlocks()
    {
        var state = new RichTextState();
        state.PasteMarkdown("- one\n- **two**");
        await Assert.That(state.ToHtml()).IsEqualTo("<ul><li>one</li><li><b>two</b></li></ul>");
        state.Undo();
        await Assert.That(state.ToHtml()).IsEqualTo("<p><br></p>");
    }

    [Test]
    public async Task TypingAMarkerAtAParagraphsStartMakesItsBlock()
    {
        var state = new RichTextState { MarkdownShortcuts = true };
        Type(state, "- one");
        await Assert.That(state.ToHtml()).IsEqualTo("<ul><li>one</li></ul>");
        state.SplitBlock();
        state.SplitBlock(); // out of the list
        Type(state, "12. two");
        await Assert.That(state.ToHtml()).IsEqualTo("<ul><li>one</li></ul><ol><li>two</li></ol>");
        state.SplitBlock();
        state.SplitBlock();
        Type(state, "> said");
        state.SplitBlock();
        state.SplitBlock();
        Type(state, "```x");
        await Assert.That(state.ToHtml())
            .IsEqualTo("<ul><li>one</li></ul><ol><li>two</li></ol><blockquote><p>said</p></blockquote><pre>x</pre>");
        // Undo puts back what was typed, the marker included.
        state.Undo();
        state.Undo();
        await Assert.That(state.ToHtml()).EndsWith("<p>```</p>");
        // Not in a list item, not mid-paragraph, and not with the shortcuts off.
        state = new RichTextState { MarkdownShortcuts = true };
        Type(state, "a - b");
        await Assert.That(state.ToHtml()).IsEqualTo("<p>a - b</p>");
        // "# " to "### " make headings; Enter at a heading's end goes on in a paragraph.
        state = new RichTextState { MarkdownShortcuts = true };
        Type(state, "# Title");
        state.SplitBlock();
        Type(state, "body");
        state.SplitBlock();
        Type(state, "### Small");
        await Assert.That(state.ToHtml()).IsEqualTo("<h1>Title</h1><p>body</p><h3>Small</h3>");
        await Assert.That(state.ToMarkdown()).IsEqualTo("# Title\n\nbody\n\n### Small");
        state.MoveTo(3);
        state.SplitBlock(); // in the middle, both halves stay headings
        await Assert.That(state.ToHtml()).IsEqualTo("<h1>Tit</h1><h1>le</h1><p>body</p><h3>Small</h3>");
        state = new RichTextState();
        Type(state, "- a");
        await Assert.That(state.ToHtml()).IsEqualTo("<p>- a</p>");
    }

    [Test]
    public async Task TypingAClosingDelimiterMarksTheSpan()
    {
        var state = new RichTextState { MarkdownShortcuts = true };
        Type(state, "a **bold** *it* _also_ ~~gone~~ `x*y*z` then");
        await Assert.That(state.ToHtml())
            .IsEqualTo("<p>a <b>bold</b> <i>it</i> <i>also</i> <s>gone</s> <code>x*y*z</code> then</p>");
        // What follows a closed span isn't marked; Undo gives the delimiters back.
        state = new RichTextState { MarkdownShortcuts = true };
        Type(state, "**b**");
        Type(state, "c");
        await Assert.That(state.ToHtml()).IsEqualTo("<p><b>b</b>c</p>");
        state.Undo();
        state.Undo();
        await Assert.That(state.ToHtml()).IsEqualTo("<p>**b**</p>");
        // Inside words and around spaces nothing changes.
        state = new RichTextState { MarkdownShortcuts = true };
        Type(state, "2*3*4 snake_case_name * a * ** b**");
        await Assert.That(state.ToHtml()).IsEqualTo("<p>2*3*4 snake_case_name * a * ** b**</p>");
    }

    [Test]
    public async Task MarkdownKeepsFencedCodeAndTablesApartFromItsText()
    {
        MarkdownDocument document = MarkdownDocument.Parse(
            "Intro\n\n```ts title=x\nconst a = 1;\n  b();\n```\n\n| Step | Result |\n|:--|--:|\n| Read | 1 file |\n"
            + "| Edit \\| fix | `a|b` |\n\nAfter");
        IReadOnlyList<MarkdownPart> parts = document.Parts;
        await Assert.That(parts.Count).IsEqualTo(4);
        await Assert.That(parts[0].Kind).IsEqualTo(MarkdownPartKind.Rich);
        await Assert.That(parts[1].Kind).IsEqualTo(MarkdownPartKind.Code);
        await Assert.That(parts[1].Language).IsEqualTo("ts");
        await Assert.That(parts[1].Code).IsEqualTo("const a = 1;\n  b();");
        MarkdownTable table = parts[2].Table!;
        await Assert.That(table.ColumnCount).IsEqualTo(2);
        await Assert.That(table.Alignments[0]).IsEqualTo(TextAlign.Start);
        await Assert.That(table.Alignments[1]).IsEqualTo(TextAlign.End);
        await Assert.That(table.Rows.Count).IsEqualTo(2);
        // An escaped pipe and one inside code are the cell's, not a new cell.
        await Assert.That(table.Rows[1][0].Length).IsEqualTo("Edit | fix".Length);
        await Assert.That(parts[3].Kind).IsEqualTo(MarkdownPartKind.Rich);
    }

    // A cell's code span was known by each backtick flipping it, so a pipe in a span of two backticks split the cell,
    // the span in two and the last cell lost: a span closes on a run of backticks as long as the one that opened it.
    [Test]
    public async Task APipeInACodeSpanOfMoreBackticksStaysInItsCell()
    {
        MarkdownDocument document = MarkdownDocument.Parse(
            "| Code | Note |\n|---|---|\n| ``a|b`` | tail |\n| ``x`|`y`` | ``` `z` ``` |\n| `` a | b |");
        MarkdownTable table = document.Parts[0].Table!;
        await Assert.That(table.Rows.Count).IsEqualTo(3);
        await Assert.That(table.Rows[0][0].ToHtml()).IsEqualTo("<p><code>a|b</code></p>");
        await Assert.That(table.Rows[0][1].ToHtml()).IsEqualTo("<p>tail</p>");
        await Assert.That(table.Rows[1][0].ToHtml()).IsEqualTo("<p><code>x`|`y</code></p>");
        await Assert.That(table.Rows[1][1].ToHtml()).IsEqualTo("<p><code>`z`</code></p>");
        // Backticks with no run as long after them are text, and a pipe after them still ends the cell.
        await Assert.That(table.Rows[2][1].ToHtml()).IsEqualTo("<p>b</p>");
    }

    // An escaped backtick opened a code span all the same, so "| \\`left | right\\` |" was one cell, all its text in
    // the first and the second empty. An escaped backtick is the cell's text.
    [Test]
    public async Task AnEscapedBacktickOpensNoCodeSpanInACell()
    {
        MarkdownDocument document = MarkdownDocument.Parse("| A | B |\n|---|---|\n| \\`left | right\\` |");
        MarkdownTable table = document.Parts[0].Table!;
        await Assert.That(table.Rows[0][0].ToHtml()).IsEqualTo("<p>`left</p>");
        await Assert.That(table.Rows[0][1].ToHtml()).IsEqualTo("<p>right`</p>");
    }

    // A link's address with an entity's text in it, "R&amp;D", was saved as it is and read back as the character the
    // entity names. An "&" that starts one is saved escaped, and an entity after a backslash is read as text.
    [Test]
    [Arguments("docs/test?q=R&amp;D")]
    [Arguments("docs/a b?x=&lt;&gt;")]
    [Arguments("a=1&b=2&c")]
    public async Task ALinksAddressComesBackFromMarkdownAsItWent(string address)
    {
        var state = new RichTextState();
        state.SetText("see");
        state.Select(0, 3);
        state.SetLink(address);
        string markdown = state.ToMarkdown();
        RichTextState back = RichTextState.FromMarkdown(markdown);
        await Assert.That(back.LinkAt(1)).IsEqualTo(address);
        await Assert.That(back.ToMarkdown()).IsEqualTo(markdown);
        await Assert.That(RichTextState.FromMarkdown("[x](a\\&amp;b)").LinkAt(0)).IsEqualTo("a&amp;b");
        await Assert.That(RichTextState.FromMarkdown("[x](<a\\&amp;b>)").LinkAt(0)).IsEqualTo("a&amp;b");
        await Assert.That(RichTextState.FromMarkdown("[x](a&amp;b)").LinkAt(0)).IsEqualTo("a&b");
    }

    // A fenced block's blank lines before its first text were dropped, a line break added only after some text.
    [Test]
    public async Task FencedCodeKeepsItsBlankLinesAtTheStart()
    {
        MarkdownDocument document = MarkdownDocument.Parse("```py\n\n\nprint('hi')\n\n```");
        await Assert.That(document.Parts[0].Code).IsEqualTo("\n\nprint('hi')\n");
        MarkdownDocument empty = MarkdownDocument.Parse("```\n```\n\n```\n\n```");
        await Assert.That(empty.Parts[0].Code).IsEqualTo("");
        await Assert.That(empty.Parts[1].Code).IsEqualTo("");
    }

    [Test]
    public async Task ATableCantStartInTheMiddleOfAParagraph()
    {
        MarkdownDocument document = MarkdownDocument.Parse("Some text\n| a | b |\n|---|---|\n| 1 | 2 |");
        await Assert.That(document.Parts.Count).IsEqualTo(1);
        await Assert.That(document.Parts[0].Kind).IsEqualTo(MarkdownPartKind.Rich);
    }

    /// <summary>
    /// Drawing a table again allocates nothing: working out its columns' shares went through its rows with foreach,
    /// boxing an IReadOnlyList's enumerator a column at a time on every render (120 B a render for a 3-column table).
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters
    public async Task DrawingATableAgainAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TableApp { Theme = Theme.Light };
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        RectF again = host.Find("Again", Role.Button).Bounds;
        void Round()
        {
            host.Click(again.Center.X, again.Center.Y);
            host.Settle();
        }

        for (int i = 0; i < 50; i++)
        {
            Round();
        }

        int renders = app.Renders;
        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++)
            {
                Round();
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(app.Renders - renders).IsGreaterThanOrEqualTo(20);
        await Allocations.AssertNone(bytes);
    }

    internal sealed class TableApp : App<PickMsg>
    {
        public int Renders;

        private static readonly MarkdownTable Source =
            MarkdownDocument.Parse("| Step | Tool |\n|---|---|\n| Read | `read` |\n| Edit | `edit` |").Parts[0].Table!;

        protected override void Render()
        {
            Renders++;
            using (Column(id: 1).FillWidth().Pad(20))
            {
                MarkdownTable(Source, id: 2);
                Button("Again", new PickMsg(0), id: 3);
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    // A README in an app port's reader: its links drew as links and did nothing, no click, no Tab stop, not in the
    // tree; the paragraph was one text element.
    internal sealed class LinkApp : App<PickMsg>
    {
        public readonly List<string?> Opened = [];

        public readonly MarkdownDocument Document = MarkdownDocument.Parse(
            "A small tool, with a [link](docs/usage.md) in it.\n\n| Site |\n|---|\n| [home](https://cushtyui.test) |");

        protected override void Render()
        {
            using (Column(id: 1).FillWidth().Pad(20))
            {
                Button("Before", new PickMsg(0), id: 1);
                Markdown(Document, new PickMsg(1), id: 2);
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
            if (message.Row == 1)
            {
                Opened.Add(Document.LinkClicked);
            }
        }
    }

    [Test]
    public async Task AMarkdownLinkIsClickedAndReachedAsALink()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LinkApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts });
        host.Settle();

        host.Click("link", Role.Link);
        host.Settle();
        await Assert.That(string.Join(" ", app.Opened)).IsEqualTo("docs/usage.md");

        host.Click("Before", Role.Button);
        host.Key(Keys.Tab);
        await Assert.That(host.Focused?.Name).IsEqualTo("link");
        host.Key(Keys.Tab);
        await Assert.That(host.Focused?.Name).IsEqualTo("home");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(string.Join(" ", app.Opened)).IsEqualTo("docs/usage.md https://cushtyui.test");
    }

    internal sealed class StructureApp(string markdown, RichTextStyle style = default) : App<PickMsg>
    {
        private readonly MarkdownDocument _document = MarkdownDocument.Parse(markdown);

        protected override void Render()
        {
            using (Column(id: 1).FillWidth().Pad(20))
            {
                Markdown(_document, style, id: 2);
            }
        }

        protected override void Update(UiContext ui, PickMsg message) { }
    }

    // A README's headings, lists and quote were each plain text to a screen reader, so it couldn't go by heading or
    // tell a list's length or depth.
    [Test]
    public async Task AMarkdownDocumentsHeadingsListsAndQuoteHaveRoles()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new StructureApp("# Quillmark\n\n## Install\n\n- Download it\n  - nested bullet\n- Run it\n\n" +
                "> Quoted\n>\n> twice\n\nAfter."),
            new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();

        await Assert.That(host.Find("Quillmark", Role.Heading).Level).IsEqualTo(1);
        await Assert.That(host.Find("Install", Role.Heading).Level).IsEqualTo(2);
        IReadOnlyList<SemanticNode> nodes = host.Semantics();
        List<SemanticNode> lists = [.. nodes.Where(node => node.Role == Role.List)];
        await Assert.That(lists.Count).IsEqualTo(2);
        // A node's parent is its index in the list.
        int ItemsIn(SemanticNode list)
        {
            int index = IndexOf(list);
            return nodes.Count(node => node.Parent == index && node.Role == Role.ListItem);
        }

        int IndexOf(SemanticNode wanted)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                if (ReferenceEquals(nodes[i], wanted))
                {
                    return i;
                }
            }

            return -1;
        }

        await Assert.That(ItemsIn(lists[0])).IsEqualTo(2);
        await Assert.That(ItemsIn(lists[1])).IsEqualTo(1);
        await Assert.That(lists[1].Depth).IsGreaterThan(lists[0].Depth);
        int quote = IndexOf(nodes.Single(node => node.Role == Role.BlockQuote));
        await Assert.That(nodes.Count(node => node.Parent == quote)).IsEqualTo(2);
    }

    // A README's fourth-level heading was drawn as large as a third, and its rule as nothing.
    [Test]
    public async Task AMarkdownDocumentHasSixHeadingLevelsAndARule()
    {
        const string Markdown = "### Three\n\n#### Four\n\n###### Six\n\n---\n\nAfter.";
        RichTextState state = RichTextState.FromMarkdown(Markdown);
        await Assert.That(state.Block(1).Kind).IsEqualTo(RichBlockKind.Heading4);
        await Assert.That(state.Block(2).Kind).IsEqualTo(RichBlockKind.Heading6);
        await Assert.That(state.Block(3).Kind).IsEqualTo(RichBlockKind.Rule);
        await Assert.That(state.ToMarkdown()).IsEqualTo(Markdown);
        await Assert.That(state.ToHtml()).IsEqualTo("<h3>Three</h3><h4>Four</h4><h6>Six</h6><hr><p>After.</p>");
        await Assert.That(RichTextState.FromHtml(state.ToHtml()).ToMarkdown()).IsEqualTo(Markdown);

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new StructureApp(Markdown), new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        RectF three = host.Find("Three", Role.Heading).Bounds;
        RectF four = host.Find("Four", Role.Heading).Bounds;
        RectF six = host.Find("Six", Role.Heading).Bounds;
        await Assert.That(host.Find("Four", Role.Heading).Level).IsEqualTo(4);
        await Assert.That(host.Find("Six", Role.Heading).Level).IsEqualTo(6);
        await Assert.That(four.Height).IsLessThan(three.Height);
        await Assert.That(six.Height).IsLessThan(four.Height);
        SemanticNode rule = host.Semantics().Single(node => node.Role == Role.Separator);
        RectF after = host.Find("After.", Role.Text).Bounds;
        await Assert.That(rule.Bounds.Width).IsGreaterThan(500);
        await Assert.That(rule.Bounds.Y).IsGreaterThan(six.Bottom);
        await Assert.That(after.Y).IsGreaterThan(rule.Bounds.Bottom + 8);
    }

    // A README's task list was drawn as bullets reading "[ ] a task".
    [Test]
    public async Task AMarkdownTaskListHasBoxes()
    {
        const string Markdown = "- [ ] a task\n- [x] a done task\n  - [ ] nested";
        RichTextState state = RichTextState.FromMarkdown(Markdown);
        await Assert.That(state.Block(0)).IsEqualTo(new RichBlock(RichBlockKind.Task));
        await Assert.That(state.Block(1)).IsEqualTo(new RichBlock(RichBlockKind.TaskDone));
        await Assert.That(state.Block(2)).IsEqualTo(new RichBlock(RichBlockKind.Task, 1));
        await Assert.That(state.ToPlainText()).IsEqualTo("- [ ] a task\n- [x] a done task\n  - [ ] nested");
        await Assert.That(state.ToMarkdown()).IsEqualTo(Markdown);
        await Assert.That(RichTextState.FromHtml(state.ToHtml()).ToMarkdown()).IsEqualTo(Markdown);
        // A bullet whose text only starts with brackets stays a bullet.
        await Assert.That(RichTextState.FromMarkdown("- [x]\n- [y] no").Block(0).Kind)
            .IsEqualTo(RichBlockKind.Bullet);

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new StructureApp(Markdown), new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        SemanticNode open = host.Find("a task", Role.Checkbox);
        SemanticNode done = host.Find("a done task", Role.Checkbox);
        await Assert.That(open.Is(SemanticState.Checked)).IsFalse();
        await Assert.That(done.Is(SemanticState.Checked)).IsTrue();
        await Assert.That(host.Find("nested", Role.Checkbox).Bounds.X).IsGreaterThan(open.Bounds.X);
        await Assert.That(host.Find("a task", Role.Text).Bounds.X).IsGreaterThan(open.Bounds.Right);
        await Assert.That(host.Check()).IsEmpty();
    }

    internal sealed class ImageApp : App<PickMsg>
    {
        public readonly List<string?> Opened = [];
        public readonly List<string> Loaded = [];
        public readonly MarkdownDocument Document;

        public ImageApp(string? markdown = null)
        {
            Document = MarkdownDocument.Parse(markdown
                ?? "[![build](badge.png)](https://ci.example) ![logo](logo.png)\n\n![wide](wide.png)\n\n"
                + "Text with ![inline](logo.png) in it.\n\n![missing](nope.png)");
            Document.LoadImage = address =>
            {
                Loaded.Add(address);
                return address switch
                {
                    "badge.png" => Solid(90, 20, 0, 200, 0),
                    "logo.png" => Solid(300, 80, 255, 0, 0),
                    "wide.png" => Solid(1000, 100, 0, 0, 255),
                    _ => null,
                };
            };
        }

        internal static ImageSource Solid(int width, int height, byte red, byte green, byte blue)
        {
            byte[] rgba = new byte[width * height * 4];
            for (int i = 0; i < rgba.Length; i += 4)
            {
                rgba[i] = red;
                rgba[i + 1] = green;
                rgba[i + 2] = blue;
                rgba[i + 3] = 255;
            }

            return ImageSource.FromPixels(width, height, rgba);
        }

        protected override void Render()
        {
            using (Column(id: 1).FillWidth().Pad(20))
            {
                Markdown(Document, new PickMsg(1), id: 2);
            }
        }

        protected override void Update(UiContext ui, PickMsg message) => Opened.Add(Document.LinkClicked);
    }

    // A README's logo was drawn as a link "logo", and an app had no way to draw it.
    [Test]
    public async Task AMarkdownParagraphOfImagesDrawsThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ImageApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();

        RectF logo = host.Find("logo", Role.Image).Bounds;
        await Assert.That(logo.Width).IsEqualTo(300);
        await Assert.That(logo.Height).IsEqualTo(80);
        RectF badge = host.Find("build", Role.Link).Bounds;
        await Assert.That(badge.Width).IsEqualTo(90);
        await Assert.That(badge.Right).IsLessThan(logo.X);
        // As wide as the text at most, its height following.
        RectF wide = host.Find("wide", Role.Image).Bounds;
        await Assert.That(wide.Width).IsEqualTo(560);
        await Assert.That(wide.Height).IsEqualTo(56);
        // Amid text an image is its text, a link to it; one the loader hasn't is its text.
        await Assert.That(host.Find("inline", Role.Link).Bounds.Height).IsLessThan(30);
        host.Find("missing");
        byte red = host.Capture().Pixel((int)logo.Center.X, (int)logo.Center.Y)[0];
        await Assert.That(red).IsGreaterThan((byte)200);

        host.Click("build", Role.Link);
        host.Settle();
        await Assert.That(string.Join(" ", app.Opened)).IsEqualTo("https://ci.example");
        await Assert.That(string.Join(" ", app.Loaded)).IsEqualTo("badge.png logo.png wide.png nope.png");
    }

    // A README's HTML header was drawn as its tags: <p align="center">, <img src=...>, <details>.
    [Test]
    public async Task AMarkdownDocumentReadsItsInlineHtml()
    {
        string html = RichTextState.FromMarkdown(
            "<details><summary>Build</summary>Run <kbd>make</kbd> and <sub>wait</sub>.</details>\n\n"
            + "See <a href=\"https://docs.example\">the docs</a> or <a href='x'>here</a>.\n\n"
            + "So a < b > c, <3 and <!-- a note --> stay.\n\n"
            + "Before <script>alert(1)</script>after.").ToHtml();
        await Assert.That(html).Contains("Build<br>Run <code>make</code> and wait.");
        await Assert.That(html).Contains(
            "See <a href=\"https://docs.example\">the docs</a> or <a href=\"x\">here</a>.");
        await Assert.That(html).Contains("So a &lt; b &gt; c, &lt;3 and");
        await Assert.That(html).Contains("Before after.");
        await Assert.That(html).DoesNotContain("alert");
        await Assert.That(html).DoesNotContain("details");

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ImageApp(
            "<p align=\"center\">\n  <a href=\"https://ci.example\"><img src=\"badge.png\" alt=\"build\"></a>\n"
            + "  <img src=\"docs/logo.png\" width=\"300\">\n</p>\n\nText.");
        app.Document.LoadImage = address =>
        {
            app.Loaded.Add(address);
            return ImageApp.Solid(address == "badge.png" ? 90 : 300, address == "badge.png" ? 20 : 80, 255, 0, 0);
        };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("logo.png", Role.Image).Bounds.Width).IsEqualTo(300);
        host.Click("build", Role.Link);
        host.Settle();
        await Assert.That(string.Join(" ", app.Opened)).IsEqualTo("https://ci.example");
        await Assert.That(string.Join(" ", app.Loaded)).IsEqualTo("badge.png docs/logo.png");
    }

    // An image's text amid text gave no address, or the address of a link the same image was in before it; and one
    // not loaded was drawn as a link but wasn't one.
    [Test]
    public async Task AnImagesTextIsALinkToItsAddress()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ImageApp(
            "[![build](badge.png)](https://ci.example)\n\nText with ![inline](badge.png) in it.\n\n![gone](nope.png)");
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        host.Click("inline", Role.Link);
        host.Settle();
        host.Click("gone", Role.Link);
        host.Settle();
        host.Click("build", Role.Link);
        host.Settle();
        await Assert.That(string.Join(" ", app.Opened)).IsEqualTo("badge.png nope.png https://ci.example");
    }

    // A drag over a numbered list took its "1." and "2." with the items' text, where a browser leaves a list's
    // markers out, as they are drawn, not text.
    [Test]
    public async Task ADragOverAListLeavesItsNumbersOut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SelectApp("Steps:\n\n1. First item\n2. Second item\n\nDone.");
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        RectF from = host.Find("Steps:", Role.Text).Bounds, to = host.Find("Done.", Role.Text).Bounds;
        host.DragTo(from.X + 1, from.Center.Y, to.Right - 1, to.Center.Y);
        char[] buffer = [];
        int length = app.Tree.GetSelectedText(ref buffer);
        await Assert.That(new string(buffer, 0, length)).IsEqualTo("Steps:\nFirst item\nSecond item\nDone.");
    }

    internal sealed class SelectApp(string markdown) : App<PickMsg>
    {
        private readonly MarkdownDocument _document = MarkdownDocument.Parse(markdown);

        protected override void Render()
        {
            using (Column(id: 1).FillWidth().Pad(20).Selectable())
            {
                Markdown(_document, id: 2);
            }
        }

        protected override void Update(UiContext ui, PickMsg message) { }
    }

    // A README's badges by reference, ![build][b] with [b]: <badge.svg> further down, were drawn as their text, and
    // the definitions as lines of text.
    [Test]
    public async Task AMarkdownDocumentResolvesReferences()
    {
        string html = Html(
            "See [the docs][d], [Docs][], [DOCS] and [missing][x].\n\n"
            + "[d]: https://docs.example \"The docs\"\n[docs]: <https://docs.example/>\n\n"
            + "```\n[code]: kept\n```\n\nAfter.");
        await Assert.That(html).Contains(
            "See <a href=\"https://docs.example\">the docs</a>, <a href=\"https://docs.example/\">Docs</a>, "
            + "<a href=\"https://docs.example/\">DOCS</a> and [missing][x].");
        await Assert.That(html).DoesNotContain("]: https");
        await Assert.That(html).Contains("[code]: kept");
        await Assert.That(html).Contains("<p>After.</p>");

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ImageApp("[![build][b]](https://ci.example) ![by reference][logo]\n\n[b]: badge.png\n"
            + "[LOGO]: <logo.png>");
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("by reference", Role.Image).Bounds.Width).IsEqualTo(300);
        host.Click("build", Role.Link);
        host.Settle();
        await Assert.That(string.Join(" ", app.Opened)).IsEqualTo("https://ci.example");
        await Assert.That(string.Join(" ", app.Loaded)).IsEqualTo("badge.png logo.png");
    }

    // A chat app draws its code blocks on a fill close to the page's, outlined, and wraps their long lines as a
    // terminal does; a block was always unoutlined and scrolled sideways. CodeBorder outlines it and WrapCode wraps it.
    [Test]
    public async Task ACodeBlockCanBeOutlinedAndWrapItsLines()
    {
        const string Code = "```\nvar total = first + second + third + fourth + fifth + sixth + seventh + eighth;\n```";
        var red = new ColorF(1, 0, 0, 1);
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 300, Height = 400, Fonts = fonts };
        using var scrolled = new HeadlessHost(new StructureApp(Code), options);
        using var wrapped = new HeadlessHost(
            new StructureApp(Code, new RichTextStyle { WrapCode = true, CodeBorder = red }), options);
        scrolled.Settle();
        wrapped.Settle();
        const string Line = "var total = first + second + third + fourth + fifth + sixth + seventh + eighth;";
        RectF one = scrolled.Find(Line, Role.Text).Bounds;
        RectF lines = wrapped.Find(Line, Role.Text).Bounds;
        await Assert.That(lines.Height).IsGreaterThan(one.Height * 2.5f);
        await Assert.That(lines.Right).IsLessThanOrEqualTo(280f);

        // The block's left edge, halfway down: red where it's outlined, not where it isn't.
        int x = (int)(lines.X - 12);
        int y = (int)lines.Center.Y;
        await Assert.That(Redness(wrapped.Capture(), x, y)).IsGreaterThan(150);
        await Assert.That(Redness(scrolled.Capture(), x, (int)one.Center.Y)).IsLessThan(30);
    }

    // How much redder than green a pixel is.
    private static int Redness(RgbaImage image, int x, int y)
    {
        Span<byte> pixel = image.Pixel(x, y);
        return pixel[0] - pixel[1];
    }

    // A fenced code block before the definitions stopped them all: the text drawn as "See [the guide][g]."
    [Test]
    public async Task ACodeBlockBeforeTheReferencesLeavesThemRead()
    {
        string html = Html("See [the guide][g] and [more][m].\n\n```\n[x]: no.md\n```\n[g]: docs/guide.md\n\n"
            + "    [y]: indented.md\n[m]: more.md");
        await Assert.That(html).Contains(
            "See <a href=\"docs/guide.md\">the guide</a> and <a href=\"more.md\">more</a>.");
        await Assert.That(html).Contains("[x]: no.md");
        await Assert.That(html).Contains("[y]: indented.md");
        await Assert.That(html).DoesNotContain("guide.md</p>");
    }

    // A document split at its fences and tables read each part alone, so a definition reached only its own part.
    [Test]
    public async Task ADocumentsReferencesReachAcrossItsCodeAndTables()
    {
        MarkdownDocument document = MarkdownDocument.Parse(
            "See [the guide][g].\n\n```\n[x]: no.md\n```\n[g]: docs/guide.md\n\n[m]: more.md\n\n```\ncode\n```\n\n"
            + "Then [more][m].\n\n| Link |\n|---|\n| [cell][m] |\n\nAnd [the guide][g].");
        IReadOnlyList<MarkdownPart> parts = document.Parts;
        string Html(int part) => parts[part].Rich!.ToHtml();
        string kinds = string.Join(" ", parts.Select(part => part.Kind));
        await Assert.That(kinds).IsEqualTo("Rich Code Code Rich Table Rich");
        await Assert.That(Html(0)).IsEqualTo("<p>See <a href=\"docs/guide.md\">the guide</a>.</p>");
        await Assert.That(parts[1].Code).IsEqualTo("[x]: no.md");
        await Assert.That(Html(3)).IsEqualTo("<p>Then <a href=\"more.md\">more</a>.</p>");
        await Assert.That(parts[4].Table!.Rows[0][0].ToHtml()).IsEqualTo("<p><a href=\"more.md\">cell</a></p>");
        await Assert.That(Html(5)).IsEqualTo("<p>And <a href=\"docs/guide.md\">the guide</a>.</p>");
    }

    // A <script> or a <style> on its own line was dropped but left an empty paragraph, 22 px tall.
    [Test]
    public async Task HtmlThatGoesLeavesNoParagraph()
    {
        string markdown = "Before.\n\n<script>alert(1)</script>\n\n<style>p { }</style>\n\n<!-- note -->\n\nAfter.";
        await Assert.That(Html(markdown)).IsEqualTo("<p>Before.</p><p>After.</p>");
        await Assert.That(RichTextState.FromMarkdown("<script>x</script>").IsEmpty).IsTrue();
    }

    // The first and last columns in a box with a pixel unlike the one at its top left: where its text is drawn.
    private static (float Left, float Right) Ink(CushtyUI.Diagnostics.RgbaImage capture, RectF box)
    {
        byte background = capture.Pixel((int)box.X, (int)box.Y)[0];
        float left = float.MaxValue, right = float.MinValue;
        for (int y = (int)box.Y; y < (int)box.Bottom; y++)
        {
            for (int x = (int)box.X; x < (int)box.Right; x++)
            {
                if (Math.Abs(capture.Pixel(x, y)[0] - background) > 60)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x + 1);
                }
            }
        }

        return (left, right);
    }

    // A README's <p align="center"><img ... width="120"></p> drew its logo at the left, at its own 300 px.
    [Test]
    public async Task MarkdownsHtmlAlignsAndSizes()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ImageApp(
            "<p align=\"center\">\n  <img src=\"logo.png\" alt=\"the logo\" width=\"120\">\n</p>\n\n"
            + "<h1 align=\"center\">Quillmark</h1>\n\n<p align=\"right\">Right.</p>\n\n"
            + "<img src=\"logo.png\" alt=\"tall\" height=\"40px\">\n\n<p>Summary\n</p>\nAfter.");
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 500, Fonts = fonts });
        host.Settle();
        // The text is 560 px wide from 20.
        RectF logo = host.Find("the logo", Role.Image).Bounds;
        await Assert.That(logo.Width).IsEqualTo(120);
        await Assert.That(logo.Height).IsEqualTo(32);
        await Assert.That(logo.Center.X).IsEqualTo(300).Within(1);
        SemanticNode heading = host.Find("Quillmark", Role.Heading);
        await Assert.That(heading.Level).IsEqualTo(1);
        var capture = host.Capture();
        (float titleLeft, float titleRight) = Ink(capture, heading.Bounds);
        await Assert.That((titleLeft + titleRight) / 2).IsEqualTo(300).Within(3);
        (_, float rightEdge) = Ink(capture, host.Find("Right.").Bounds);
        await Assert.That(rightEdge).IsEqualTo(580).Within(3);
        RectF tall = host.Find("tall", Role.Image).Bounds;
        await Assert.That(tall.Height).IsEqualTo(40);
        await Assert.That(tall.Width).IsEqualTo(150);
        await Assert.That(tall.X).IsEqualTo(20);
        // A closing </p> breaks the line only before something, a newline after it reading as nothing.
        string html = Html("<p>Summary\n</p>\nAfter.");
        await Assert.That(html).IsEqualTo("<p>Summary<br>After.</p>");
        await Assert.That(Html("<p>Only</p>")).IsEqualTo("<p>Only</p>");
    }
}
