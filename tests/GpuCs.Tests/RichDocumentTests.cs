using GpuCs.Desktop;
using GpuCs.Text.FreeType;
using GpuCs.Text;
using GpuCs.UI;

namespace GpuCs.Tests;

// The rich-text document model: editing rules, marks, links, lists, undo grouping, HTML and plain text.
public class RichDocumentTests
{
    private static RichTextState Doc(string html) => RichTextState.FromHtml(html);

    private static void Type(RichTextState s, string text)
    {
        foreach (char c in text) s.Insert([c]);
    }

    [Test]
    public async Task TypingTakesTheMarksAtTheCaret()
    {
        var s = Doc("<p><b>ab</b>cd</p>");
        s.MoveTo(2);
        Type(s, "X");
        s.MoveTo(5);
        Type(s, "Y");
        s.MoveTo(0);
        Type(s, "Z"); // at a block's start: the mark of what follows
        await Assert.That(s.ToHtml()).IsEqualTo("<p><b>ZabX</b>cdY</p>");
    }

    [Test]
    public async Task AMarkToggledWithNoSelectionAppliesToWhatIsTypedNext()
    {
        var s = new RichTextState();
        Type(s, "a");
        s.ToggleMark(RichMark.Bold);
        await Assert.That(s.MarkState(RichMark.Bold)).IsEqualTo(RichMarkState.On);
        Type(s, "bc");
        s.ToggleMark(RichMark.Bold);
        s.ToggleMark(RichMark.Italic);
        Type(s, "d");
        await Assert.That(s.ToHtml()).IsEqualTo("<p>a<b>bc</b><i>d</i></p>");
        s.ToggleMark(RichMark.Underline);
        s.MoveTo(1); // moving drops it
        await Assert.That(s.MarkState(RichMark.Underline)).IsEqualTo(RichMarkState.Off);
    }

    [Test]
    public async Task MarksAreOnOffOrMixedAcrossTheSelection()
    {
        var s = Doc("<p>a<b>bc</b>d</p>");
        s.Select(1, 3);
        await Assert.That(s.MarkState(RichMark.Bold)).IsEqualTo(RichMarkState.On);
        s.Select(0, 3);
        await Assert.That(s.MarkState(RichMark.Bold)).IsEqualTo(RichMarkState.Mixed);
        s.ToggleMark(RichMark.Bold); // mixed: on everywhere
        await Assert.That(s.ToHtml()).IsEqualTo("<p><b>abc</b>d</p>");
        s.ToggleMark(RichMark.Bold); // on throughout: off
        await Assert.That(s.ToHtml()).IsEqualTo("<p>abcd</p>");
        await Assert.That(s.MarkState(RichMark.Italic)).IsEqualTo(RichMarkState.Off);
        await Assert.That((s.SelectionStart, s.SelectionEnd)).IsEqualTo((0, 3));
    }

    [Test]
    public async Task EnterSplitsAndLeavesAnEmptyListItem()
    {
        var s = Doc("<ul><li>one</li></ul>");
        s.MoveTo(3);
        s.SplitBlock();
        Type(s, "two");
        await Assert.That(s.ToHtml()).IsEqualTo("<ul><li>one</li><li>two</li></ul>");
        s.SplitBlock();
        s.SplitBlock(); // in the empty item: out of the list
        await Assert.That(s.BlockAt(s.Caret)).IsEqualTo(new RichBlock(RichBlockKind.Paragraph));
        Type(s, "after");
        await Assert.That(s.ToHtml()).IsEqualTo("<ul><li>one</li><li>two</li></ul><p>after</p>");
        s.MoveTo(1);
        s.SplitBlock();
        await Assert.That(s.ToPlainText()).IsEqualTo("- o\n- ne\n- two\nafter");
    }

    [Test]
    public async Task ShiftEnterBreaksTheLineInsideTheBlock()
    {
        var s = Doc("<p>ab</p>");
        s.MoveTo(1);
        s.InsertLineBreak();
        await Assert.That(s.BlockCount).IsEqualTo(1);
        await Assert.That(s.ToHtml()).IsEqualTo("<p>a<br>b</p>");
        await Assert.That(s.ToPlainText()).IsEqualTo("a\nb");
    }

    [Test]
    public async Task BackspaceAtABlocksStartJoinsOutdentsOrLeaves()
    {
        var s = Doc("<p>ab</p><p>cd</p>");
        s.MoveTo(3);
        s.DeleteBackward();
        await Assert.That(s.ToHtml()).IsEqualTo("<p>abcd</p>");
        await Assert.That(s.Caret).IsEqualTo(2);

        s = Doc("<ul><li>a<ul><li>b</li></ul></li></ul>");
        s.MoveTo(2);
        s.DeleteBackward(); // level 1 -> 0
        await Assert.That(s.ToHtml()).IsEqualTo("<ul><li>a</li><li>b</li></ul>");
        s.DeleteBackward(); // out of the list
        await Assert.That(s.ToHtml()).IsEqualTo("<ul><li>a</li></ul><p>b</p>");
        s.DeleteBackward(); // joins the item before, which keeps its kind
        await Assert.That(s.ToHtml()).IsEqualTo("<ul><li>ab</li></ul>");

        s = Doc("<blockquote><p>q</p></blockquote>");
        s.MoveTo(0);
        s.DeleteBackward();
        await Assert.That(s.ToHtml()).IsEqualTo("<p>q</p>");
    }

    [Test]
    public async Task DeleteAtABlocksEndJoinsTheNext()
    {
        var s = Doc("<ul><li>ab</li></ul><p>cd</p>");
        s.MoveTo(2);
        s.DeleteForward();
        await Assert.That(s.ToHtml()).IsEqualTo("<ul><li>abcd</li></ul>");
        s.MoveTo(4);
        s.DeleteForward(); // at the end of the last block: nothing
        await Assert.That(s.Length).IsEqualTo(4);
    }

    [Test]
    public async Task DeletingAcrossBlocksKeepsTheFirstBlocksKind()
    {
        var s = Doc("<ol><li>one</li></ol><p>two</p><blockquote><p>three</p></blockquote>");
        s.Select(2, 10);
        s.DeleteBackward();
        await Assert.That(s.ToHtml()).IsEqualTo("<ol><li>onree</li></ol>");
        s.Undo();
        await Assert.That(s.ToHtml()).IsEqualTo("<ol><li>one</li></ol><p>two</p><blockquote><p>three</p></blockquote>");
        await Assert.That((s.SelectionStart, s.SelectionEnd)).IsEqualTo((2, 10));
    }

    [Test]
    public async Task LinksAreSetSharedChangedAndRemoved()
    {
        var s = Doc("<p>see here now</p>");
        s.Select(4, 8);
        string address = "https://example.com/";
        s.SetLink(address);
        await Assert.That(s.ToHtml()).IsEqualTo("<p>see <a href=\"https://example.com/\">here</a> now</p>");
        await Assert.That(s.LinkAt(5)).IsSameReferenceAs(address);
        await Assert.That(s.LinkAt(7)).IsSameReferenceAs(s.LinkAt(4));
        await Assert.That((s.MarksAt(5) & RichMark.Link) != 0).IsTrue();
        // Typing at its end doesn't carry it on; inside it, it does.
        s.MoveTo(8);
        Type(s, "!");
        s.MoveTo(6);
        Type(s, "-");
        await Assert.That(s.ToHtml()).IsEqualTo("<p>see <a href=\"https://example.com/\">he-re</a>! now</p>");
        // With no selection, the link at the caret changes as a whole, or goes.
        s.MoveTo(5);
        s.SetLink("https://example.org/");
        await Assert.That(s.LinkRange(5)).IsEqualTo((4, 9));
        await Assert.That(s.LinkAt(4)).IsEqualTo("https://example.org/");
        s.SetLink(null);
        await Assert.That(s.ToHtml()).IsEqualTo("<p>see he-re! now</p>");
        // Outside a link, the address goes in as one.
        s.MoveTo(0);
        s.SetLink("x.test");
        await Assert.That(s.ToHtml()).IsEqualTo("<p><a href=\"x.test\">x.test</a>see he-re! now</p>");
    }

    [Test]
    public async Task ListsNestAndNumbersCount()
    {
        var s = Doc("<ol><li>a</li><li>b<ol><li>c</li><li>d</li></ol></li><li>e</li></ol><p>x</p><ol><li>f</li></ol>");
        int[] numbers = new int[s.BlockCount];
        for (int b = 0; b < s.BlockCount; b++) numbers[b] = s.ListNumber(b);
        await Assert.That(string.Join(",", numbers)).IsEqualTo("1,2,1,2,3,0,1");
        await Assert.That(s.Block(2)).IsEqualTo(new RichBlock(RichBlockKind.Numbered, 1));
        await Assert.That(s.ToHtml()).IsEqualTo("<ol><li>a</li><li>b<ol><li>c</li><li>d</li></ol></li><li>e</li></ol><p>x</p><ol><li>f</li></ol>");
        await Assert.That(s.ToPlainText()).IsEqualTo("1. a\n2. b\n   1. c\n   2. d\n3. e\nx\n1. f");
        // Indent and outdent only touch list items; outdenting the outermost leaves the list.
        s.MoveTo(s.BlockStart(4));
        await Assert.That(s.Indent()).IsTrue();
        await Assert.That(s.ListNumber(4)).IsEqualTo(3);
        await Assert.That(s.Outdent()).IsTrue();
        await Assert.That(s.Outdent()).IsTrue();
        await Assert.That(s.BlockAt(s.Caret).Kind).IsEqualTo(RichBlockKind.Paragraph);
        s.MoveTo(s.BlockStart(5));
        await Assert.That(s.Indent()).IsFalse();
        // Toggling: bullets keep their level, all-of-a-kind goes back to paragraphs.
        s.Select(s.BlockStart(2), s.BlockStart(3));
        s.ToggleBlock(RichBlockKind.Bullet);
        await Assert.That(s.Block(3)).IsEqualTo(new RichBlock(RichBlockKind.Bullet, 1));
        s.ToggleBlock(RichBlockKind.Bullet);
        await Assert.That(s.Block(2)).IsEqualTo(new RichBlock(RichBlockKind.Paragraph));
    }

    [Test]
    public async Task TypingIsUndoneByTheWordAndCommandsOneAtATime()
    {
        var s = new RichTextState();
        Type(s, "hello world");
        s.Select(0, 5);
        s.ToggleMark(RichMark.Bold);
        s.MoveTo(11);
        s.SplitBlock();
        Type(s, "next");
        s.MoveTo(16);
        s.DeleteBackward();
        s.DeleteBackward();
        s.Paste("A\nB");
        await Assert.That(s.ToPlainText()).IsEqualTo("hello world\nneA\nB");
        string[] steps =
        [
            "hello world\nne",   // the paste
            "hello world\nnext", // the run of Backspace
            "hello world\n",     // typing
            "hello world",       // Enter
        ];
        foreach (string step in steps)
        {
            await Assert.That(s.Undo()).IsTrue();
            await Assert.That(s.ToPlainText()).IsEqualTo(step);
        }
        await Assert.That(s.ToHtml()).IsEqualTo("<p><b>hello</b> world</p>");
        s.Undo(); // the bold
        await Assert.That(s.ToHtml()).IsEqualTo("<p>hello world</p>");
        s.Undo();
        await Assert.That(s.ToPlainText()).IsEqualTo("hello ");
        s.Undo();
        await Assert.That(s.ToPlainText()).IsEqualTo("");
        await Assert.That(s.CanUndo).IsFalse();
        for (int i = 0; i < 8; i++) s.Redo();
        await Assert.That(s.ToPlainText()).IsEqualTo("hello world\nneA\nB");
        await Assert.That(s.CanRedo).IsFalse();
    }

    [Test]
    public async Task RandomEditsUndoAndRedoExactly()
    {
        var rng = new Random(25);
        for (int round = 0; round < 12; round++)
        {
            var s = Doc("<p>start <b>bold</b></p><ul><li>item</li></ul>");
            string start = s.ToHtml();
            for (int step = 0; step < 250; step++)
            {
                int op = rng.Next(16);
                if (op < 2 && s.CanUndo)
                {
                    // Undo then redo comes back to the same document.
                    string before = s.ToHtml();
                    s.Undo();
                    s.Redo();
                    await Assert.That(s.ToHtml()).IsEqualTo(before);
                    continue;
                }
                int a = rng.Next(s.Length + 1), b = rng.Next(s.Length + 1);
                if (op < 6) s.MoveTo(a); else s.Select(a, b);
                switch (op)
                {
                    case < 8: Type(s, rng.Next(4) == 0 ? " " : "q"); break;
                    case 8: s.DeleteBackward(word: rng.Next(3) == 0); break;
                    case 9: s.DeleteForward(); break;
                    case 10: s.SplitBlock(); break;
                    case 11: s.ToggleMark(rng.Next(2) == 0 ? RichMark.Bold : RichMark.Italic); break;
                    case 12: s.ToggleBlock((RichBlockKind)rng.Next(5)); break;
                    case 13: s.SetLink(rng.Next(2) == 0 ? null : "l" + rng.Next(3)); break;
                    case 14: if (!s.Indent()) s.InsertLineBreak(); break;
                    default: s.PasteHtml("<p>x<i>y</i></p><ol><li>z</li></ol>"); break;
                }
                // The HTML written always reads back the same.
                string html = s.ToHtml();
                await Assert.That(Doc(html).ToHtml()).IsEqualTo(html);
            }
            // Walk back to the start, then forward again through the same states.
            var seen = new List<string> { s.ToHtml() };
            while (s.Undo()) seen.Add(s.ToHtml());
            await Assert.That(seen[^1]).IsEqualTo(start);
            var forward = new List<string> { s.ToHtml() };
            while (s.Redo()) forward.Add(s.ToHtml());
            forward.Reverse();
            await Assert.That(string.Join("|", forward)).IsEqualTo(string.Join("|", seen));
        }
    }

    [Test]
    public async Task ClearFormattingRemovesMarksAndLinks()
    {
        var s = Doc("<p><b>a<i>b</i></b><a href=\"x\">c</a>d</p>");
        s.Select(0, 3);
        s.ClearFormatting();
        await Assert.That(s.ToHtml()).IsEqualTo("<p>abcd</p>");
    }

    [Test]
    public async Task PasteHtmlKeepsItsBlocksAndJoinsTheLast()
    {
        var s = Doc("<p>ab</p>");
        s.MoveTo(1);
        s.PasteHtml("<p>x</p><ul><li>y</li></ul><p><b>z</b></p>");
        await Assert.That(s.ToHtml()).IsEqualTo("<p>ax</p><ul><li>y</li></ul><p><b>z</b>b</p>");
        await Assert.That(s.Caret).IsEqualTo(6);
        s.Undo();
        await Assert.That(s.ToHtml()).IsEqualTo("<p>ab</p>");
        // Into an empty block, a single pasted item brings its kind.
        s = new RichTextState();
        s.PasteHtml("<ol><li>one</li></ol>");
        await Assert.That(s.ToHtml()).IsEqualTo("<ol><li>one</li></ol>");
    }

    [Test]
    [Arguments("<p>plain</p>")]
    [Arguments("<p><b>bold</b> <i>italic</i> <u>under</u> <s>struck</s> <code>code</code></p>")]
    [Arguments("<p><a href=\"https://a.test/?q=1&amp;r=&quot;2&quot;\"><b>both</b></a></p>")]
    [Arguments("<p>a<br>b</p><p><br></p><p>c &amp; &lt;d&gt; &nbsp;e&nbsp;</p><p>&nbsp;f</p>")]
    [Arguments("<ul><li>a<ul><li>b<ol><li>c</li></ol></li></ul></li><li>d</li></ul>")]
    [Arguments("<blockquote><p>one</p><p>two</p></blockquote><pre>x = 1\n  y</pre>")]
    [Arguments("<p><b>b<i>bi</i></b><i>i</i></p>")]
    public async Task HtmlRoundTrips(string html)
    {
        var s = Doc(html);
        await Assert.That(s.ToHtml()).IsEqualTo(html);
        await Assert.That(Doc(s.ToHtml()).ToHtml()).IsEqualTo(html);
    }

    [Test]
    public async Task HeadingsReadAndWrite()
    {
        // h1 to h3 are headings, h4 to h6 the third level; in a list or a quote a heading is bold text.
        var s = Doc("<h1>One</h1><h2>Two <i>it</i></h2><h3>Three</h3><h5>Five</h5><ul><li><h2>In</h2></li></ul><blockquote><h1>Q</h1></blockquote>");
        await Assert.That(s.ToHtml()).IsEqualTo("<h1>One</h1><h2>Two <i>it</i></h2><h3>Three</h3><h3>Five</h3><ul><li><b>In</b></li></ul><blockquote><p><b>Q</b></p></blockquote>");
        await Assert.That(s.Block(0)).IsEqualTo(new RichBlock(RichBlockKind.Heading1));
        await Assert.That(s.Block(1).HeadingLevel).IsEqualTo(2);
        await Assert.That(s.ToPlainText()).StartsWith("One\nTwo it\nThree");
        // A toggle makes the paragraph a heading and back.
        s = Doc("<p>plain</p>");
        s.ToggleBlock(RichBlockKind.Heading2);
        await Assert.That(s.ToHtml()).IsEqualTo("<h2>plain</h2>");
        s.ToggleBlock(RichBlockKind.Heading2);
        await Assert.That(s.ToHtml()).IsEqualTo("<p>plain</p>");
    }

    [Test]
    public async Task FindSelectsMatchesAndFollowsEdits()
    {
        var s = Doc("<p>One cat, two Cats.</p><p>A catalogue</p>");
        s.MoveTo(5);
        // From the selection's start on, ignoring case; next and previous wrap.
        await Assert.That(s.Find("cat")).IsTrue();
        await Assert.That(s.MatchCount).IsEqualTo(3);
        await Assert.That((s.SelectionStart, s.SelectionEnd)).IsEqualTo((13, 16));
        await Assert.That(s.CurrentMatch).IsEqualTo(1);
        s.FindNext();
        await Assert.That(s.CurrentMatch).IsEqualTo(2);
        s.FindNext();
        await Assert.That(s.CurrentMatch).IsEqualTo(0);
        s.FindPrevious();
        await Assert.That(s.CurrentMatch).IsEqualTo(2);
        // Typing on narrows from where it is; matching case finds fewer.
        await Assert.That(s.Find("cata")).IsTrue();
        await Assert.That(s.MatchCount).IsEqualTo(1);
        await Assert.That(s.Find("Cat", matchCase: true)).IsTrue();
        await Assert.That(s.MatchStart(0)).IsEqualTo(13);
        // An edit finds again.
        s.Find("dog");
        await Assert.That(s.MatchCount).IsEqualTo(0);
        s.MoveTo(0);
        s.Insert("dog ");
        await Assert.That(s.MatchCount).IsEqualTo(1);
        s.ClearFind();
        await Assert.That(s.MatchCount).IsEqualTo(0);
    }

    [Test]
    public async Task TheReaderForgivesAndDropsWhatIsNotText()
    {
        var s = Doc("<html><head><title>T</title><style>p{}</style></head><body><!-- c --><script>x()</script>"
            + "<h2>Head</h2><div>one<span class=x>two</span></div><table><tr><td>a</td><td>b</td></tr></table>"
            + "<p>unclosed <b>bold<p>next &#x1F600; &unknown; &#65;</body></html>");
        await Assert.That(s.ToHtml()).IsEqualTo("<h2>Head</h2><p>onetwo</p><p>a b</p><p>unclosed <b>bold</b></p><p>next \U0001F600 &amp;unknown; A</p>");
    }

    [Test]
    public async Task BrowserSnippetsRead()
    {
        // Copied from a browser: inline styles, nested divs, spans, line breaks.
        var chrome = Doc("<meta charset='utf-8'><span style=\"color: rgb(0, 0, 0); font-family: Arial; font-weight: 700;\">Bold</span>"
            + "<span style=\"font-style: italic;\"> slanted</span><div><span style=\"text-decoration-line: underline;\">under</span></div>");
        await Assert.That(chrome.ToHtml()).IsEqualTo("<p><b>Bold</b><i> slanted</i></p><p><u>under</u></p>");
        // Webmail: a div per line, blank lines as <div><br></div>, quotes as blockquote.
        var gmail = Doc("<div dir=\"ltr\">Hi,<div><br></div><div>Thanks<br></div><blockquote class=\"gmail_quote\" style=\"margin:0 0 0 .8ex\">old <b>text</b></blockquote></div>");
        await Assert.That(gmail.ToHtml()).IsEqualTo("<p>Hi,</p><p><br></p><p>Thanks</p><blockquote><p>old <b>text</b></p></blockquote>");
        // A document editor: everything in a bold tag that isn't bold, weights by number.
        var docs = Doc("<b style=\"font-weight:normal;\" id=\"docs-internal-guid-1\"><p dir=\"ltr\"><span style=\"font-weight:400\">Plain </span>"
            + "<span style=\"font-weight:700;font-style:italic\">both</span></p><ul><li dir=\"ltr\"><p><span>item</span></p></li></ul></b>");
        await Assert.That(docs.ToHtml()).IsEqualTo("<p>Plain <b><i>both</i></b></p><ul><li>item</li></ul>");
    }

    [Test]
    public async Task WordProcessorSnippetsRead()
    {
        var word = Doc("<html xmlns:o=\"urn:schemas-microsoft-com:office:office\"><head><style><!-- p.MsoNormal {margin:0} --></style><!--[if gte mso 9]><xml><o:OfficeDocumentSettings/></xml><![endif]--></head>"
            + "<body><p class=MsoNormal>Dear <b>team</b>,<o:p></o:p></p>"
            + "<p class=MsoListParagraph style='mso-list:l0 level1 lfo1'><![if !supportLists]><span style='font-family:Symbol;mso-list:Ignore'>·<span style='font:7.0pt'>&nbsp;&nbsp; </span></span><![endif]>First<o:p></o:p></p>"
            + "<p class=MsoListParagraph style='mso-list:l0 level2 lfo1'><span style='mso-list:Ignore'>o </span>Second</p>"
            + "<p class=MsoNormal><span style='font-family:\"Courier New\"'>mono</span></p></body></html>");
        await Assert.That(word.ToHtml()).IsEqualTo("<p>Dear <b>team</b>,</p><ul><li>First<ul><li>Second</li></ul></li></ul><p><code>mono</code></p>");
    }

    [Test]
    public async Task WordNumberedListsReadAsNumbered()
    {
        // Word writes every list as paragraphs, with the marker it drew hidden in front: "1." or "a." for numbers.
        var word = Doc("<p class=MsoListParagraphCxSpFirst style='text-indent:-18.0pt;mso-list:l0 level1 lfo1'><![if !supportLists]><span style='mso-list:Ignore'>1.<span style='font:7.0pt \"Times New Roman\"'>&nbsp;&nbsp;&nbsp; </span></span><![endif]>One</p>"
            + "<p class=MsoListParagraphCxSpMiddle style='mso-list:l0 level2 lfo1'><span style='mso-list:Ignore'>a.<span>&nbsp; </span></span><i>Inner</i></p>"
            + "<p class=MsoListParagraphCxSpMiddle style='mso-list:l0 level3 lfo1'><span style='mso-list:Ignore'>iv)<span>&nbsp; </span></span>Deeper</p>"
            + "<p class=MsoListParagraphCxSpLast style='mso-list:l0 level1 lfo1'><span style='mso-list:Ignore'>2.<span>&nbsp; </span></span>Two</p>"
            + "<p class=MsoListParagraph style='mso-list:l1 level1 lfo2'><span style='font-family:Symbol;mso-list:Ignore'>·<span>&nbsp; </span></span>Dot</p>"
            + "<p class=MsoListParagraph style='mso-list:l1 level2 lfo2'><span style='mso-list:Ignore'>o<span>&nbsp; </span></span>Ring</p>");
        await Assert.That(word.ToHtml()).IsEqualTo("<ol><li>One<ol><li><i>Inner</i><ol><li>Deeper</li></ol></li></ol></li><li>Two</li></ol><ul><li>Dot<ul><li>Ring</li></ul></li></ul>");
    }

    [Test]
    public async Task PlainTextMarksBlocks()
    {
        var s = Doc("<p>Hi</p><ul><li>a</li><li>b<ul><li>c</li></ul></li></ul><ol><li>one</li><li>two</li></ol><blockquote><p>q<br>r</p></blockquote><pre>x\ny</pre>");
        await Assert.That(s.ToPlainText()).IsEqualTo("Hi\n- a\n- b\n  - c\n1. one\n2. two\n> q\n> r\nx\ny");
        s.Select(s.BlockStart(1), s.BlockEnd(2));
        await Assert.That(s.SelectedText()).IsEqualTo("- a\n- b");
        await Assert.That(s.SelectedHtml()).IsEqualTo("<ul><li>a</li><li>b</li></ul>");
    }

    [Test]
    public async Task CodeBlocksTakeLinesAndLeaveFromAnEmptyOne()
    {
        var s = new RichTextState();
        s.ToggleBlock(RichBlockKind.Code);
        Type(s, "a");
        s.SplitBlock();
        Type(s, "b");
        await Assert.That(s.ToHtml()).IsEqualTo("<pre>a\nb</pre>");
        s.SplitBlock();
        s.SplitBlock();
        Type(s, "c");
        await Assert.That(s.ToHtml()).IsEqualTo("<pre>a\nb</pre><p>c</p>");
    }

    [Test]
    public async Task RichTextTakesALineHeightAndPadsInlineCode()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TimelineApp { Theme = Theme.Dark };
        using var host = new HeadlessHost(
            app,
            new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts, Render = false });
        host.Settle();

        float tight = host.Find("Tight words").Bounds.Height;
        float loose = host.Find("Loose words").Bounds.Height;
        await Assert.That(loose).IsGreaterThan(tight * 1.3f);

        // The same characters 200 px wide, the second with its code padded 6 px each side: 144 px more, so it wraps.
        float bare = host.Find("A a b c d e f g h i j k l").Bounds.Height;
        float padded = host.Find("B a b c d e f g h i j k l").Bounds.Height;
        await Assert.That(padded).IsGreaterThan(bare * 1.5f);
    }

    internal sealed class TimelineApp : UiApp<PickMsg>
    {
        private static readonly RichTextState Tight = RichTextState.FromMarkdown("Tight words");
        private static readonly RichTextState Loose = RichTextState.FromMarkdown("Loose words");
        private const string Spans = "`a` `b` `c` `d` `e` `f` `g` `h` `i` `j` `k` `l`";
        private static readonly RichTextState Bare = RichTextState.FromMarkdown("A " + Spans);
        private static readonly RichTextState Padded = RichTextState.FromMarkdown("B " + Spans);

        protected override void Render(Ui<PickMsg> ui)
        {
            using (ui.Column(key: 1, padding: 20, gap: 8, alignItems: Align.Start))
            {
                ui.RichText(Tight, key: 2);
                ui.RichText(Loose, new RichTextStyle { LineHeight = 2 }, key: 3);
                using (ui.Column(key: 4, width: 200))
                {
                    ui.RichText(Bare, key: 1);
                    ui.RichText(Padded, new RichTextStyle { InlineCodePadding = (6, 2) }, key: 2);
                }
            }
        }

        protected override void Update(UiContext ui, PickMsg message)
        {
        }
    }

    // A code block's long line scrolls sideways: the line is laid out as wide as it is, not cut at the block's edge
    // (the Gallery's code dialog found it, check reporting text-fit on every card with a long line).
    [Test]
    public async Task ACodeBlocksLongLineScrollsRatherThanBeingCut()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        const string code = "int total = first + second + third + fourth + fifth + sixth + seventh + eighth;";
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(20);
            ui.CodeBlock(code, "cs", key: 1);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");

        ElementInfo line = Headless.TheLine(host, code);
        await Assert.That(line.LayoutBounds.Width).IsGreaterThanOrEqualTo(line.TextWidth);
        // And it says so: the block has a scrollbar, which shows only when a line runs past it.
        await Assert.That(host.Elements.TryInspect(line.Parent, out ElementInfo block)).IsTrue();
        await Assert.That(block.Layout.Scrollbar).IsGreaterThan(0);
        host.Wheel(150, 50, dx: 200, dy: 0);
        host.Settle();
        await Assert.That(Headless.TheLine(host, code).Bounds.X).IsLessThan(line.Bounds.X - 100);
    }
}
