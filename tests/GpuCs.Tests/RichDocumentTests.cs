using GpuCs.Desktop;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// The rich-text document model: editing rules, marks, links, lists, undo grouping, HTML and plain text.
public class RichDocumentTests
{
    private static RichTextState Doc(string html) => RichTextState.FromHtml(html);

    private static void Type(RichTextState state, string text)
    {
        foreach (char character in text)
        {
            state.Insert([character]);
        }
    }

    [Test]
    public async Task TypingTakesTheMarksAtTheCaret()
    {
        var state = Doc("<p><b>ab</b>cd</p>");
        state.MoveTo(2);
        Type(state, "X");
        state.MoveTo(5);
        Type(state, "Y");
        state.MoveTo(0);
        Type(state, "Z"); // at a block's start: the mark of what follows
        await Assert.That(state.ToHtml()).IsEqualTo("<p><b>ZabX</b>cdY</p>");
    }

    [Test]
    public async Task AMarkToggledWithNoSelectionAppliesToWhatIsTypedNext()
    {
        var state = new RichTextState();
        Type(state, "a");
        state.ToggleMark(RichMark.Bold);
        await Assert.That(state.MarkState(RichMark.Bold)).IsEqualTo(RichMarkState.On);
        Type(state, "bc");
        state.ToggleMark(RichMark.Bold);
        state.ToggleMark(RichMark.Italic);
        Type(state, "d");
        await Assert.That(state.ToHtml()).IsEqualTo("<p>a<b>bc</b><i>d</i></p>");
        state.ToggleMark(RichMark.Underline);
        state.MoveTo(1); // moving drops it
        await Assert.That(state.MarkState(RichMark.Underline)).IsEqualTo(RichMarkState.Off);
    }

    [Test]
    public async Task MarksAreOnOffOrMixedAcrossTheSelection()
    {
        var state = Doc("<p>a<b>bc</b>d</p>");
        state.Select(1, 3);
        await Assert.That(state.MarkState(RichMark.Bold)).IsEqualTo(RichMarkState.On);
        state.Select(0, 3);
        await Assert.That(state.MarkState(RichMark.Bold)).IsEqualTo(RichMarkState.Mixed);
        state.ToggleMark(RichMark.Bold); // mixed: on everywhere
        await Assert.That(state.ToHtml()).IsEqualTo("<p><b>abc</b>d</p>");
        state.ToggleMark(RichMark.Bold); // on throughout: off
        await Assert.That(state.ToHtml()).IsEqualTo("<p>abcd</p>");
        await Assert.That(state.MarkState(RichMark.Italic)).IsEqualTo(RichMarkState.Off);
        await Assert.That((state.SelectionStart, state.SelectionEnd)).IsEqualTo((0, 3));
    }

    [Test]
    public async Task EnterSplitsAndLeavesAnEmptyListItem()
    {
        var state = Doc("<ul><li>one</li></ul>");
        state.MoveTo(3);
        state.SplitBlock();
        Type(state, "two");
        await Assert.That(state.ToHtml()).IsEqualTo("<ul><li>one</li><li>two</li></ul>");
        state.SplitBlock();
        state.SplitBlock(); // in the empty item: out of the list
        await Assert.That(state.BlockAt(state.Caret)).IsEqualTo(new RichBlock(RichBlockKind.Paragraph));
        Type(state, "after");
        await Assert.That(state.ToHtml()).IsEqualTo("<ul><li>one</li><li>two</li></ul><p>after</p>");
        state.MoveTo(1);
        state.SplitBlock();
        await Assert.That(state.ToPlainText()).IsEqualTo("- o\n- ne\n- two\nafter");
    }

    [Test]
    public async Task ShiftEnterBreaksTheLineInsideTheBlock()
    {
        var state = Doc("<p>ab</p>");
        state.MoveTo(1);
        state.InsertLineBreak();
        await Assert.That(state.BlockCount).IsEqualTo(1);
        await Assert.That(state.ToHtml()).IsEqualTo("<p>a<br>b</p>");
        await Assert.That(state.ToPlainText()).IsEqualTo("a\nb");
    }

    [Test]
    public async Task BackspaceAtABlocksStartJoinsOutdentsOrLeaves()
    {
        var state = Doc("<p>ab</p><p>cd</p>");
        state.MoveTo(3);
        state.DeleteBackward();
        await Assert.That(state.ToHtml()).IsEqualTo("<p>abcd</p>");
        await Assert.That(state.Caret).IsEqualTo(2);

        state = Doc("<ul><li>a<ul><li>b</li></ul></li></ul>");
        state.MoveTo(2);
        state.DeleteBackward(); // level 1 -> 0
        await Assert.That(state.ToHtml()).IsEqualTo("<ul><li>a</li><li>b</li></ul>");
        state.DeleteBackward(); // out of the list
        await Assert.That(state.ToHtml()).IsEqualTo("<ul><li>a</li></ul><p>b</p>");
        state.DeleteBackward(); // joins the item before, which keeps its kind
        await Assert.That(state.ToHtml()).IsEqualTo("<ul><li>ab</li></ul>");

        state = Doc("<blockquote><p>q</p></blockquote>");
        state.MoveTo(0);
        state.DeleteBackward();
        await Assert.That(state.ToHtml()).IsEqualTo("<p>q</p>");
    }

    [Test]
    public async Task DeleteAtABlocksEndJoinsTheNext()
    {
        var state = Doc("<ul><li>ab</li></ul><p>cd</p>");
        state.MoveTo(2);
        state.DeleteForward();
        await Assert.That(state.ToHtml()).IsEqualTo("<ul><li>abcd</li></ul>");
        state.MoveTo(4);
        state.DeleteForward(); // at the end of the last block: nothing
        await Assert.That(state.Length).IsEqualTo(4);
    }

    [Test]
    public async Task DeletingAcrossBlocksKeepsTheFirstBlocksKind()
    {
        var state = Doc("<ol><li>one</li></ol><p>two</p><blockquote><p>three</p></blockquote>");
        state.Select(2, 10);
        state.DeleteBackward();
        await Assert.That(state.ToHtml()).IsEqualTo("<ol><li>onree</li></ol>");
        state.Undo();
        await Assert.That(state.ToHtml())
            .IsEqualTo("<ol><li>one</li></ol><p>two</p><blockquote><p>three</p></blockquote>");
        await Assert.That((state.SelectionStart, state.SelectionEnd)).IsEqualTo((2, 10));
    }

    [Test]
    public async Task LinksAreSetSharedChangedAndRemoved()
    {
        var state = Doc("<p>see here now</p>");
        state.Select(4, 8);
        string address = "https://example.com/";
        state.SetLink(address);
        await Assert.That(state.ToHtml()).IsEqualTo("<p>see <a href=\"https://example.com/\">here</a> now</p>");
        await Assert.That(state.LinkAt(5)).IsSameReferenceAs(address);
        await Assert.That(state.LinkAt(7)).IsSameReferenceAs(state.LinkAt(4));
        await Assert.That((state.MarksAt(5) & RichMark.Link) != 0).IsTrue();
        // Typing at its end doesn't carry it on; inside it, it does.
        state.MoveTo(8);
        Type(state, "!");
        state.MoveTo(6);
        Type(state, "-");
        await Assert.That(state.ToHtml()).IsEqualTo("<p>see <a href=\"https://example.com/\">he-re</a>! now</p>");
        // With no selection, the link at the caret changes as a whole, or goes.
        state.MoveTo(5);
        state.SetLink("https://example.org/");
        await Assert.That(state.LinkRange(5)).IsEqualTo((4, 9));
        await Assert.That(state.LinkAt(4)).IsEqualTo("https://example.org/");
        state.SetLink(null);
        await Assert.That(state.ToHtml()).IsEqualTo("<p>see he-re! now</p>");
        // Outside a link, the address goes in as one.
        state.MoveTo(0);
        state.SetLink("x.test");
        await Assert.That(state.ToHtml()).IsEqualTo("<p><a href=\"x.test\">x.test</a>see he-re! now</p>");
    }

    [Test]
    public async Task ListsNestAndNumbersCount()
    {
        var state = Doc("<ol><li>a</li><li>b<ol><li>c</li><li>d</li></ol></li><li>e</li></ol><p>x</p><ol><li>f</li>"
            + "</ol>");
        int[] numbers = new int[state.BlockCount];
        for (int block = 0; block < state.BlockCount; block++)
        {
            numbers[block] = state.ListNumber(block);
        }

        await Assert.That(string.Join(",", numbers)).IsEqualTo("1,2,1,2,3,0,1");
        await Assert.That(state.Block(2)).IsEqualTo(new RichBlock(RichBlockKind.Numbered, 1));
        await Assert.That(state.ToHtml()).IsEqualTo("<ol><li>a</li><li>b<ol><li>c</li><li>d</li></ol></li><li>e</li>"
            + "</ol><p>x</p><ol><li>f</li></ol>");
        await Assert.That(state.ToPlainText()).IsEqualTo("1. a\n2. b\n   1. c\n   2. d\n3. e\nx\n1. f");
        // Indent and outdent only touch list items; outdenting the outermost leaves the list.
        state.MoveTo(state.BlockStart(4));
        await Assert.That(state.Indent()).IsTrue();
        await Assert.That(state.ListNumber(4)).IsEqualTo(3);
        await Assert.That(state.Outdent()).IsTrue();
        await Assert.That(state.Outdent()).IsTrue();
        await Assert.That(state.BlockAt(state.Caret).Kind).IsEqualTo(RichBlockKind.Paragraph);
        state.MoveTo(state.BlockStart(5));
        await Assert.That(state.Indent()).IsFalse();
        // Toggling: bullets keep their level, all-of-a-kind goes back to paragraphs.
        state.Select(state.BlockStart(2), state.BlockStart(3));
        state.ToggleBlock(RichBlockKind.Bullet);
        await Assert.That(state.Block(3)).IsEqualTo(new RichBlock(RichBlockKind.Bullet, 1));
        state.ToggleBlock(RichBlockKind.Bullet);
        await Assert.That(state.Block(2)).IsEqualTo(new RichBlock(RichBlockKind.Paragraph));
    }

    [Test]
    public async Task TypingIsUndoneByTheWordAndCommandsOneAtATime()
    {
        var state = new RichTextState();
        Type(state, "hello world");
        state.Select(0, 5);
        state.ToggleMark(RichMark.Bold);
        state.MoveTo(11);
        state.SplitBlock();
        Type(state, "next");
        state.MoveTo(16);
        state.DeleteBackward();
        state.DeleteBackward();
        state.Paste("A\nB");
        await Assert.That(state.ToPlainText()).IsEqualTo("hello world\nneA\nB");
        string[] steps =
        [
            "hello world\nne",   // the paste
            "hello world\nnext", // the run of Backspace
            "hello world\n",     // typing
            "hello world",       // Enter
        ];
        foreach (string step in steps)
        {
            await Assert.That(state.Undo()).IsTrue();
            await Assert.That(state.ToPlainText()).IsEqualTo(step);
        }

        await Assert.That(state.ToHtml()).IsEqualTo("<p><b>hello</b> world</p>");
        state.Undo(); // the bold
        await Assert.That(state.ToHtml()).IsEqualTo("<p>hello world</p>");
        state.Undo();
        await Assert.That(state.ToPlainText()).IsEqualTo("hello ");
        state.Undo();
        await Assert.That(state.ToPlainText()).IsEqualTo("");
        await Assert.That(state.CanUndo).IsFalse();
        for (int i = 0; i < 8; i++)
        {
            state.Redo();
        }

        await Assert.That(state.ToPlainText()).IsEqualTo("hello world\nneA\nB");
        await Assert.That(state.CanRedo).IsFalse();
    }

    [Test]
    public async Task RandomEditsUndoAndRedoExactly()
    {
        var rng = new Random(25);
        for (int round = 0; round < 12; round++)
        {
            var state = Doc("<p>start <b>bold</b></p><ul><li>item</li></ul>");
            string start = state.ToHtml();
            for (int step = 0; step < 250; step++)
            {
                int op = rng.Next(16);
                if (op < 2 && state.CanUndo)
                {
                    // Undo then redo comes back to the same document.
                    string before = state.ToHtml();
                    state.Undo();
                    state.Redo();
                    await Assert.That(state.ToHtml()).IsEqualTo(before);
                    continue;
                }

                int anchor = rng.Next(state.Length + 1), caret = rng.Next(state.Length + 1);
                if (op < 6)
                {
                    state.MoveTo(anchor);
                }
                else
                {
                    state.Select(anchor, caret);
                }

                switch (op)
                {
                    case < 8:
                        Type(state, rng.Next(4) == 0 ? " " : "q");
                        break;
                    case 8:
                        state.DeleteBackward(word: rng.Next(3) == 0);
                        break;
                    case 9:
                        state.DeleteForward();
                        break;
                    case 10:
                        state.SplitBlock();
                        break;
                    case 11:
                        state.ToggleMark(rng.Next(2) == 0 ? RichMark.Bold : RichMark.Italic);
                        break;
                    case 12:
                        state.ToggleBlock((RichBlockKind)rng.Next(5));
                        break;
                    case 13:
                        state.SetLink(rng.Next(2) == 0 ? null : "l" + rng.Next(3));
                        break;
                    case 14:
                        if (!state.Indent())
                        {
                            state.InsertLineBreak();
                        }

                        break;
                    default:
                        state.PasteHtml("<p>x<i>y</i></p><ol><li>z</li></ol>");
                        break;
                }
                // The HTML written always reads back the same.
                string html = state.ToHtml();
                await Assert.That(Doc(html).ToHtml()).IsEqualTo(html);
            }
            // Walk back to the start, then forward again through the same states.
            var seen = new List<string> { state.ToHtml() };
            while (state.Undo())
            {
                seen.Add(state.ToHtml());
            }

            await Assert.That(seen[^1]).IsEqualTo(start);
            var forward = new List<string> { state.ToHtml() };
            while (state.Redo())
            {
                forward.Add(state.ToHtml());
            }

            forward.Reverse();
            await Assert.That(string.Join("|", forward)).IsEqualTo(string.Join("|", seen));
        }
    }

    [Test]
    public async Task ClearFormattingRemovesMarksAndLinks()
    {
        var state = Doc("<p><b>a<i>b</i></b><a href=\"x\">c</a>d</p>");
        state.Select(0, 3);
        state.ClearFormatting();
        await Assert.That(state.ToHtml()).IsEqualTo("<p>abcd</p>");
    }

    [Test]
    public async Task PasteHtmlKeepsItsBlocksAndJoinsTheLast()
    {
        var state = Doc("<p>ab</p>");
        state.MoveTo(1);
        state.PasteHtml("<p>x</p><ul><li>y</li></ul><p><b>z</b></p>");
        await Assert.That(state.ToHtml()).IsEqualTo("<p>ax</p><ul><li>y</li></ul><p><b>z</b>b</p>");
        await Assert.That(state.Caret).IsEqualTo(6);
        state.Undo();
        await Assert.That(state.ToHtml()).IsEqualTo("<p>ab</p>");
        // Into an empty block, a single pasted item brings its kind.
        state = new RichTextState();
        state.PasteHtml("<ol><li>one</li></ol>");
        await Assert.That(state.ToHtml()).IsEqualTo("<ol><li>one</li></ol>");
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
        var state = Doc(html);
        await Assert.That(state.ToHtml()).IsEqualTo(html);
        await Assert.That(Doc(state.ToHtml()).ToHtml()).IsEqualTo(html);
    }

    [Test]
    public async Task HeadingsReadAndWrite()
    {
        // h1 to h6 are headings; in a list or a quote a heading is bold text.
        var state = Doc("<h1>One</h1><h2>Two <i>it</i></h2><h3>Three</h3><h5>Five</h5><ul><li><h2>In</h2></li></ul>"
            + "<blockquote><h1>Q</h1></blockquote>");
        await Assert.That(state.ToHtml()).IsEqualTo("<h1>One</h1><h2>Two <i>it</i></h2><h3>Three</h3><h5>Five</h5><ul>"
            + "<li><b>In</b></li></ul><blockquote><p><b>Q</b></p></blockquote>");
        await Assert.That(state.Block(0)).IsEqualTo(new RichBlock(RichBlockKind.Heading1));
        await Assert.That(state.Block(1).HeadingLevel).IsEqualTo(2);
        await Assert.That(state.ToPlainText()).StartsWith("One\nTwo it\nThree");
        // A toggle makes the paragraph a heading and back.
        state = Doc("<p>plain</p>");
        state.ToggleBlock(RichBlockKind.Heading2);
        await Assert.That(state.ToHtml()).IsEqualTo("<h2>plain</h2>");
        state.ToggleBlock(RichBlockKind.Heading2);
        await Assert.That(state.ToHtml()).IsEqualTo("<p>plain</p>");
    }

    [Test]
    public async Task FindSelectsMatchesAndFollowsEdits()
    {
        var state = Doc("<p>One cat, two Cats.</p><p>A catalogue</p>");
        state.MoveTo(5);
        // From the selection's start on, ignoring case; next and previous wrap.
        await Assert.That(state.Find("cat")).IsTrue();
        await Assert.That(state.MatchCount).IsEqualTo(3);
        await Assert.That((state.SelectionStart, state.SelectionEnd)).IsEqualTo((13, 16));
        await Assert.That(state.CurrentMatch).IsEqualTo(1);
        state.FindNext();
        await Assert.That(state.CurrentMatch).IsEqualTo(2);
        state.FindNext();
        await Assert.That(state.CurrentMatch).IsEqualTo(0);
        state.FindPrevious();
        await Assert.That(state.CurrentMatch).IsEqualTo(2);
        // Typing on narrows from where it is; matching case finds fewer.
        await Assert.That(state.Find("cata")).IsTrue();
        await Assert.That(state.MatchCount).IsEqualTo(1);
        await Assert.That(state.Find("Cat", matchCase: true)).IsTrue();
        await Assert.That(state.MatchStart(0)).IsEqualTo(13);
        // An edit finds again.
        state.Find("dog");
        await Assert.That(state.MatchCount).IsEqualTo(0);
        state.MoveTo(0);
        state.Insert("dog ");
        await Assert.That(state.MatchCount).IsEqualTo(1);
        state.ClearFind();
        await Assert.That(state.MatchCount).IsEqualTo(0);
    }

    [Test]
    public async Task TheReaderForgivesAndDropsWhatIsNotText()
    {
        var state = Doc("<html><head><title>T</title><style>p{}</style></head><body><!-- c --><script>x()</script>"
            + "<h2>Head</h2><div>one<span class=x>two</span></div><table><tr><td>a</td><td>b</td></tr></table>"
            + "<p>unclosed <b>bold<p>next &#x1F600; &unknown; &#65;</body></html>");
        await Assert.That(state.ToHtml()).IsEqualTo("<h2>Head</h2><p>onetwo</p><p>a b</p><p>unclosed <b>bold</b></p>"
            + "<p>next \U0001F600 &amp;unknown; A</p>");
    }

    [Test]
    public async Task BrowserSnippetsRead()
    {
        // Copied from a browser: inline styles, nested divs, spans, line breaks.
        var chrome = Doc("<meta charset='utf-8'>"
            + "<span style=\"color: rgb(0, 0, 0); font-family: Arial; font-weight: 700;\">Bold</span>"
            + "<span style=\"font-style: italic;\"> slanted</span><div>"
            + "<span style=\"text-decoration-line: underline;\">under</span></div>");
        await Assert.That(chrome.ToHtml()).IsEqualTo("<p><b>Bold</b><i> slanted</i></p><p><u>under</u></p>");
        // Webmail: a div per line, blank lines as <div><br></div>, quotes as blockquote.
        var gmail = Doc("<div dir=\"ltr\">Hi,<div><br></div><div>Thanks<br></div>"
            + "<blockquote class=\"gmail_quote\" style=\"margin:0 0 0 .8ex\">old <b>text</b></blockquote></div>");
        await Assert.That(gmail.ToHtml())
            .IsEqualTo("<p>Hi,</p><p><br></p><p>Thanks</p><blockquote><p>old <b>text</b></p></blockquote>");
        // A document editor: everything in a bold tag that isn't bold, weights by number.
        var docs = Doc("<b style=\"font-weight:normal;\" id=\"docs-internal-guid-1\"><p dir=\"ltr\">"
            + "<span style=\"font-weight:400\">Plain </span>"
            + "<span style=\"font-weight:700;font-style:italic\">both</span></p><ul><li dir=\"ltr\"><p><span>item"
            + "</span></p></li></ul></b>");
        await Assert.That(docs.ToHtml()).IsEqualTo("<p>Plain <b><i>both</i></b></p><ul><li>item</li></ul>");
    }

    [Test]
    public async Task WordProcessorSnippetsRead()
    {
        var word = Doc("<html xmlns:o=\"urn:schemas-microsoft-com:office:office\"><head><style>"
            + "<!-- p.MsoNormal {margin:0} --></style><!--[if gte mso 9]><xml><o:OfficeDocumentSettings/></xml>"
            + "<![endif]--></head>"
            + "<body><p class=MsoNormal>Dear <b>team</b>,<o:p></o:p></p>"
            + "<p class=MsoListParagraph style='mso-list:l0 level1 lfo1'><![if !supportLists]>"
            + "<span style='font-family:Symbol;mso-list:Ignore'>·<span style='font:7.0pt'>&nbsp;&nbsp; </span></span>"
            + "<![endif]>First<o:p></o:p></p>"
            + "<p class=MsoListParagraph style='mso-list:l0 level2 lfo1'><span style='mso-list:Ignore'>o </span>Second"
            + "</p>"
            + "<p class=MsoNormal><span style='font-family:\"Courier New\"'>mono</span></p></body></html>");
        await Assert.That(word.ToHtml()).IsEqualTo("<p>Dear <b>team</b>,</p><ul><li>First<ul><li>Second</li></ul></li>"
            + "</ul><p><code>mono</code></p>");
    }

    [Test]
    public async Task WordNumberedListsReadAsNumbered()
    {
        // Word writes every list as paragraphs, with the marker it drew hidden in front: "1." or "a." for numbers.
        var word = Doc("<p class=MsoListParagraphCxSpFirst style='text-indent:-18.0pt;mso-list:l0 level1 lfo1'>"
            + "<![if !supportLists]><span style='mso-list:Ignore'>1."
            + "<span style='font:7.0pt \"Times New Roman\"'>&nbsp;&nbsp;&nbsp; </span></span><![endif]>One</p>"
            + "<p class=MsoListParagraphCxSpMiddle style='mso-list:l0 level2 lfo1'><span style='mso-list:Ignore'>a."
            + "<span>&nbsp; </span></span><i>Inner</i></p>"
            + "<p class=MsoListParagraphCxSpMiddle style='mso-list:l0 level3 lfo1'><span style='mso-list:Ignore'>iv)"
            + "<span>&nbsp; </span></span>Deeper</p>"
            + "<p class=MsoListParagraphCxSpLast style='mso-list:l0 level1 lfo1'><span style='mso-list:Ignore'>2."
            + "<span>&nbsp; </span></span>Two</p>"
            + "<p class=MsoListParagraph style='mso-list:l1 level1 lfo2'>"
            + "<span style='font-family:Symbol;mso-list:Ignore'>·<span>&nbsp; </span></span>Dot</p>"
            + "<p class=MsoListParagraph style='mso-list:l1 level2 lfo2'><span style='mso-list:Ignore'>o<span>&nbsp; "
            + "</span></span>Ring</p>");
        await Assert.That(word.ToHtml()).IsEqualTo("<ol><li>One<ol><li><i>Inner</i><ol><li>Deeper</li></ol></li></ol>"
            + "</li><li>Two</li></ol><ul><li>Dot<ul><li>Ring</li></ul></li></ul>");
    }

    [Test]
    public async Task PlainTextMarksBlocks()
    {
        var state = Doc("<p>Hi</p><ul><li>a</li><li>b<ul><li>c</li></ul></li></ul><ol><li>one</li><li>two</li></ol>"
            + "<blockquote><p>q<br>r</p></blockquote><pre>x\ny</pre>");
        await Assert.That(state.ToPlainText()).IsEqualTo("Hi\n- a\n- b\n  - c\n1. one\n2. two\n> q\n> r\nx\ny");
        state.Select(state.BlockStart(1), state.BlockEnd(2));
        await Assert.That(state.SelectedText()).IsEqualTo("- a\n- b");
        await Assert.That(state.SelectedHtml()).IsEqualTo("<ul><li>a</li><li>b</li></ul>");
    }

    [Test]
    public async Task CodeBlocksTakeLinesAndLeaveFromAnEmptyOne()
    {
        var state = new RichTextState();
        state.ToggleBlock(RichBlockKind.Code);
        Type(state, "a");
        state.SplitBlock();
        Type(state, "b");
        await Assert.That(state.ToHtml()).IsEqualTo("<pre>a\nb</pre>");
        state.SplitBlock();
        state.SplitBlock();
        Type(state, "c");
        await Assert.That(state.ToHtml()).IsEqualTo("<pre>a\nb</pre><p>c</p>");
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

    internal sealed class TimelineApp : ComponentApp<PickMsg>
    {
        private static readonly RichTextState Tight = RichTextState.FromMarkdown("Tight words");
        private static readonly RichTextState Loose = RichTextState.FromMarkdown("Loose words");
        private const string Spans = "`a` `b` `c` `d` `e` `f` `g` `h` `i` `j` `k` `l`";
        private static readonly RichTextState Bare = RichTextState.FromMarkdown("A " + Spans);
        private static readonly RichTextState Padded = RichTextState.FromMarkdown("B " + Spans);

        protected override void Render()
        {
            using (Column(id: 1).Pad(20).Gap(8).AlignItems(Align.Start))
            {
                RichText(Tight, id: 2);
                RichText(Loose, new RichTextStyle { LineHeight = 2 }, id: 3);
                using (Column(id: 4).Width(200))
                {
                    RichText(Bare, id: 1);
                    RichText(Padded, new RichTextStyle { InlineCodePadding = (6, 2) }, id: 2);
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
        const string Code = "int total = first + second + third + fourth + fifth + sixth + seventh + eighth;";
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(20);
            ui.CodeBlock(Code, "cs", id: 1);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 120, Fonts = fonts });
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");

        ElementInfo line = Headless.TheLine(host, Code);
        await Assert.That(line.LayoutBounds.Width).IsGreaterThanOrEqualTo(line.TextWidth);
        // And it says so: the block has a scrollbar, which shows only when a line runs past it.
        await Assert.That(host.Elements.TryInspect(line.Parent, out ElementInfo block)).IsTrue();
        await Assert.That(block.Layout.Scrollbar).IsGreaterThan(0);
        host.Wheel(150, 50, dx: 200, dy: 0);
        host.Settle();
        await Assert.That(Headless.TheLine(host, Code).Bounds.X).IsLessThan(line.Bounds.X - 100);
    }

    // A code block set as a chat app sets one, 13 px on 20 px lines, and a JSON block's keys in the text's
    // colour and its literals in the numbers'.
    [Test]
    public async Task ACodeBlocksLinesAreAsTallAsItsStyleAsksAndJsonKeysAndLiteralsHaveTheirColours()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        const string Code = "{\n  \"shipped\": true\n}";
        var style = new RichTextStyle { CodeSize = 13, CodeLineHeight = 20f / 13 };
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(20);
            ui.CodeBlock(Code, "json", style, id: 1);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 160, Fonts = fonts });
        host.Settle();
        // The paragraph the block's runs are spans of: three lines of 20 px.
        ElementInfo lines = Headless.TheLine(host, Code);
        await Assert.That(lines.LayoutBounds.Height).IsEqualTo(60).Within(0.5f);

        CodeColors colors = CodeColors.For(Theme.Light);
        await Assert.That(colors.Of(CodeToken.Property)).IsEqualTo(colors.Plain);
        await Assert.That(colors.Of(CodeToken.Constant)).IsEqualTo(colors.Number);
        CodeColors own = colors with { Property = ColorF.Black, Constant = ColorF.White };
        await Assert.That(own.Of(CodeToken.Property)).IsEqualTo(ColorF.Black);
        await Assert.That(own.Of(CodeToken.Constant)).IsEqualTo(ColorF.White);
    }
}
