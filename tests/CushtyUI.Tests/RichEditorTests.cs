using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

public readonly record struct RichMsg(int Kind);

// The rich-text editor in a window, with a plain field beside it to take the focus.
internal sealed class RichApp(RichTextState? body = null) : App<RichMsg>
{
    public const int Width = 560, Height = 420;
    public const int Changed = 1, Link = 2;

    public readonly RichTextState Body = body ?? new RichTextState();
    public readonly TextEditor Other = new();
    public int Changes, Links;

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(24);
        using (Column().Id(1).Gap(12).FillWidth().FillHeight())
        {
            TextField(Other, "Subject").Id(1).Width(300);
            RichTextEditor(
                    Body,
                    new RichMsg(Changed),
                    new RichMsg(Link),
                    new RichTextStyle { Code = new FontId(4) },
                    "Message")
                .Id(2)
                .FillWidth()
                .Grow();
        }
    }

    protected override void Update(UiContext ctx, RichMsg msg)
    {
        if (msg.Kind == Changed)
        {
            Changes++;
        }
        else if (msg.Kind == Link)
        {
            Links++;
        }
    }
}

public class RichEditorTests
{
    // Escape in the editor only took the focus from it, whatever it or what it's in bound the key to.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task EscapeRunsTheCommandItIsBoundToOrLeavesTheEditor(bool onTheEditor)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var body = new RichTextState();
        int escapes = 0;
        bool bound = true;
        var app = new SceneApp(
            ui =>
            {
                Container<Msg> panel = ui.Column(id: "panel").Height(200);
                if (bound && !onTheEditor)
                {
                    panel.OnKey(Keys.Escape, new Msg());
                }

                using (panel)
                {
                    Element<Msg> editor = ui.RichTextEditor(body, new Msg(), new Msg(), id: "body", label: "Body")
                        .Grow();
                    if (bound && onTheEditor)
                    {
                        editor.OnKey(Keys.Escape, new Msg());
                    }
                }
            },
            _ => escapes++);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        host.Click("Body");
        host.Key(Keys.Escape);
        await Assert.That(escapes).IsEqualTo(1);
        await Assert.That(host.Focused?.Name).IsEqualTo("Body");

        bound = false;
        app.Rerender();
        host.Settle();
        host.Key(Keys.Escape);
        await Assert.That(host.Focused).IsNull();
    }

    // A number sat higher than its line's words once the style set a line height: it kept the font's own.
    [Test]
    public async Task AListsNumbersTakeTheStylesLineHeight()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        RichTextState list = RichTextState.FromMarkdown("1. Boots");
        var app = new SceneApp(ui => ui.RichText(list, style: new RichTextStyle { Size = 17, LineHeight = 1.6f }));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 320, Fonts = fonts });
        host.Settle();
        var heights = new Dictionary<string, float>();
        for (int id = 0; id < 40; id++)
        {
            if (host.Elements.TryInspect(id, out ElementInfo info) && info.Text is { Length: > 0 } text)
            {
                heights[text] = info.Bounds.Height;
            }
        }

        await Assert.That(heights["1."]).IsEqualTo(heights["Boots"]).Within(0.5f);
    }

    internal const string Sample =
        "<p>Hi <b>Ann</b>, the <i>plan</i> for <u>Monday</u> is <s>off</s> on: " +
        "see <a href=\"https://cushtyui.test\">the notes</a> and run <code>make</code>.</p>" +
        "<ul><li>Bring the <b>slides</b></li>" +
        "<li>Book a room<ul><li>Second floor</li><li>Not the <i>loud</i> one</li></ul></li></ul>" +
        "<ol><li>Arrive</li><li>Present</li><li>Leave</li></ol>" +
        "<blockquote><p>Done is better than perfect.</p></blockquote>" +
        "<pre>for (int i = 0; i &lt; 3; i++)\n    Go(i);</pre>" +
        "<p>Thanks</p>";

    internal static HeadlessHost Open(
        RichApp app,
        FontLibrary fonts,
        float scale = 1,
        SystemTheme theme = SystemTheme.Light) =>
        new(app, new HeadlessOptions
        {
            Width = RichApp.Width,
            Height = RichApp.Height,
            Scale = scale,
            Fonts = fonts,
            SystemTheme = theme,
        });

    private static void FocusEditor(HeadlessHost host)
    {
        host.Settle();
        host.Focus("Message", Role.TextField);
        host.Settle();
    }

    [Test]
    public async Task TypingKeysAndShortcutsEditTheState()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp();
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        host.Type("one ");
        host.Key(Keys.B, KeyModifiers.Ctrl);
        host.Type("two");
        host.Key(Keys.B, KeyModifiers.Ctrl);
        host.Type(" three");
        await Assert.That(app.Body.ToHtml()).IsEqualTo("<p>one <b>two</b> three</p>");
        await Assert.That(app.Changes).IsGreaterThan(0);

        host.Key(Keys.Enter);
        host.Type("next");
        host.Key(Keys.Enter, KeyModifiers.Shift);
        host.Type("line");
        await Assert.That(app.Body.ToPlainText()).IsEqualTo("one two three\nnext\nline");
        await Assert.That(app.Body.BlockCount).IsEqualTo(2);

        // Backspace at a block's start joins it to the one before.
        host.Key(Keys.Home);
        host.Key(Keys.Up);
        host.Key(Keys.Home);
        await Assert.That(app.Body.Caret).IsEqualTo(14);
        host.Key(Keys.Backspace);
        await Assert.That(app.Body.BlockCount).IsEqualTo(1);
        await Assert.That(app.Body.Caret).IsEqualTo(13);

        host.Key(Keys.Z, KeyModifiers.Ctrl);
        await Assert.That(app.Body.BlockCount).IsEqualTo(2);
        host.Key(Keys.Z, KeyModifiers.Ctrl | KeyModifiers.Shift);
        await Assert.That(app.Body.BlockCount).IsEqualTo(1);
    }

    [Test]
    public async Task TabIndentsOnlyInAListAndOtherwiseMovesTheFocus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(RichTextState.FromHtml("<ul><li>a</li><li>b</li></ul><p>c</p>"));
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        app.Body.MoveTo(2); // in "b"
        host.Key(Keys.Tab);
        await Assert.That(app.Body.Block(1).Level).IsEqualTo(1);
        host.Key(Keys.Tab, KeyModifiers.Shift);
        await Assert.That(app.Body.Block(1).Level).IsEqualTo(0);
        app.Body.MoveTo(4); // in "c"
        host.Key(Keys.Tab);
        await Assert.That(host.Find("Message", Role.TextField).Is(SemanticState.Focused)).IsFalse();
    }

    [Test]
    public async Task ClickingPlacesTheCaretAndCtrlClickOpensALink()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(
            RichTextState.FromHtml("<p>see <a href=\"https://cushtyui.test\">the notes</a> now</p><p>second</p>"));
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode box = host.Find("Message", Role.TextField);
        // Far right of the first line: the end of the first block.
        host.Click(box.Bounds.Right - 20, box.Bounds.Y + 20);
        host.Settle();
        await Assert.That(box = host.Find("Message", Role.TextField)).IsNotNull();
        await Assert.That(box.Is(SemanticState.Focused)).IsTrue();
        await Assert.That(app.Body.Caret).IsEqualTo(app.Body.BlockEnd(0));
        // Double click selects a word.
        host.Click(box.Bounds.X + 16, box.Bounds.Y + 20, clicks: 2);
        await Assert.That(app.Body.HasSelection).IsTrue();
        await Assert.That(app.Body.SelectionStart).IsEqualTo(0);
        // Ctrl+click on the link: a message, and the address.
        host.Click(box.Bounds.X + 60, box.Bounds.Y + 20, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Links).IsEqualTo(1);
        await Assert.That(app.Body.LinkClicked).IsEqualTo("https://cushtyui.test");
        await Assert.That(app.Body.LinkAction).IsEqualTo(RichLinkAction.Open);
    }

    [Test]
    public async Task CopyPutsHtmlBesidePlainTextAndPastePrefersIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(RichTextState.FromHtml("<p>a <b>bold</b> word</p><ul><li>item</li></ul>"));
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.Key(Keys.C, KeyModifiers.Ctrl);
        await Assert.That(host.TextInput.Clipboard).IsEqualTo("a bold word\n- item");
        await Assert.That(host.TextInput.ClipboardHtml).IsEqualTo("<p>a <b>bold</b> word</p><ul><li>item</li></ul>");

        host.Key(Keys.End, KeyModifiers.Ctrl);
        host.Key(Keys.Enter);
        host.Key(Keys.Enter); // out of the list
        host.Key(Keys.V, KeyModifiers.Ctrl);
        await Assert.That(app.Body.ToHtml())
            .IsEqualTo(
                "<p>a <b>bold</b> word</p><ul><li>item</li></ul><p>a <b>bold</b> word</p><ul><li>item</li></ul>");
        host.Key(Keys.Z, KeyModifiers.Ctrl);
        host.Key(Keys.V, KeyModifiers.Ctrl | KeyModifiers.Shift);
        await Assert.That(app.Body.ToHtml())
            .IsEqualTo("<p>a <b>bold</b> word</p><ul><li>item</li></ul><p>a bold word</p><p>- item</p>");

        // Plain text from elsewhere: no HTML slot.
        host.TextInput.SetClipboardText("x");
        host.Key(Keys.V, KeyModifiers.Ctrl);
        await Assert.That(app.Body.ToPlainText()).EndsWith("itemx");
    }

    // The text went from the document and was nowhere to paste from.
    [Test]
    public async Task ACutTheClipboardRefusesKeepsTheText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(RichTextState.FromHtml("<p>a word</p>"));
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        host.Key(Keys.A, KeyModifiers.Ctrl);
        host.TextInput.ClipboardRefuses = true;
        host.Key(Keys.X, KeyModifiers.Ctrl);
        await Assert.That(app.Body.ToPlainText()).IsEqualTo("a word");

        host.TextInput.ClipboardRefuses = false;
        host.Key(Keys.X, KeyModifiers.Ctrl);
        await Assert.That(app.Body.ToPlainText()).IsEqualTo("");
        await Assert.That(host.TextInput.Clipboard).IsEqualTo("a word");
    }

    [Test]
    public async Task APlaceholderShowsWhenEmptyAndTheCaretBlinkIsTheOnlyIdleWork()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp() { Theme = Theme.Light };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        int empty = InkInFirstLine(host);
        await Assert.That(empty).IsGreaterThan(0);
        int before = host.FramesRendered;
        host.Advance(2);
        await Assert.That(host.FramesRendered - before).IsEqualTo(0); // not focused: nothing
        FocusEditor(host);
        before = host.FramesRendered;
        host.Advance(2);
        int blinking = host.FramesRendered - before;
        await Assert.That(blinking).IsGreaterThan(0);
        await Assert.That(blinking).IsLessThanOrEqualTo(6); // a blink is a frame or two each half second

        // Typing hides it: one "i" and the caret are less ink than "Message".
        host.Type("i");
        host.Settle();
        int typed = InkInFirstLine(host);
        await Assert.That(typed).IsLessThan(empty / 2).Because($"empty {empty}, typed {typed}");
    }

    // Pixels in the editor's first line that differ from the editor's own fill.
    private static int InkInFirstLine(HeadlessHost host)
    {
        RectF editor = host.Find("Message", Role.TextField).Bounds;
        RgbaImage image = host.Capture();
        Span<byte> fill = image.Pixel((int)(editor.Right - 4), (int)(editor.Bottom - 4));
        byte red = fill[0];
        byte green = fill[1];
        byte blue = fill[2];
        int ink = 0;
        int top = (int)editor.Y + 2;
        for (int y = top; y < top + 30; y++)
        {
            for (int x = (int)editor.X + 2; x < (int)editor.Right - 2; x++)
            {
                Span<byte> pixel = image.Pixel(x, y);
                int difference = Math.Abs(pixel[0] - red) + Math.Abs(pixel[1] - green) + Math.Abs(pixel[2] - blue);
                if (difference > 60)
                {
                    ink++;
                }
            }
        }

        return ink;
    }

    [Test]
    public async Task UpAndDownKeepTheColumnAcrossBlocks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(
            RichTextState.FromHtml("<p>abcdefghij</p><ul><li>abcdefghij</li></ul><p>ab</p><p>abcdefghij</p>"));
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        for (int i = 0; i < 8; i++)
        {
            host.Key(Keys.Right);
        }

        host.Key(Keys.Down); // into the list item, which is indented: the same x is about 4 chars in
        int inItem = app.Body.Caret - app.Body.BlockStart(1);
        await Assert.That(inItem).IsGreaterThan(2);
        await Assert.That(inItem).IsLessThan(8);
        host.Key(Keys.Down); // a short block: its end
        await Assert.That(app.Body.Caret).IsEqualTo(app.Body.BlockEnd(2));
        host.Key(Keys.Down); // and back to the column it came from
        await Assert.That(app.Body.Caret - app.Body.BlockStart(3)).IsEqualTo(8);
        host.Key(Keys.Up, KeyModifiers.Shift);
        host.Key(Keys.Up, KeyModifiers.Shift);
        await Assert.That(app.Body.SelectionStart - app.Body.BlockStart(1)).IsEqualTo(inItem);
    }

    [Test]
    public async Task TypingAtTheEndScrollsTheCaretIntoView()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp();
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        for (int i = 0; i < 30; i++)
        {
            host.Type($"line {i}");
            host.Key(Keys.Enter);
        }

        host.Type("last");
        host.Settle();
        SemanticNode box = host.Find("Message", Role.TextField);
        await Assert.That(host.TextInput.Area.Bottom).IsLessThanOrEqualTo(box.Bounds.Bottom);
        await Assert.That(host.TextInput.Area.Y).IsGreaterThanOrEqualTo(box.Bounds.Y);
        host.Key(Keys.Home, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Body.Caret).IsEqualTo(0);
        await Assert.That(host.TextInput.Area.Y).IsGreaterThanOrEqualTo(box.Bounds.Y);
        await Assert.That(host.TextInput.Area.Y).IsLessThan(box.Bounds.Y + 40);
    }

    [Test]
    public async Task ImeCompositionShowsAtTheCaretAndCommitsWithTheTypingMarks()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(RichTextState.FromHtml("<p>ab</p>"));
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        host.Key(Keys.End);
        host.Key(Keys.I, KeyModifiers.Ctrl);
        var ev = new PlatformEvent { Kind = PlatformEventKind.TextEditing };
        ev.SetText("かな");
        host.Post(ev);
        host.Pump();
        await Assert.That(app.Body.Preedit.ToString()).IsEqualTo("かな");
        await Assert.That(app.Body.Text.ToString()).IsEqualTo("ab");
        host.Type("仮名");
        await Assert.That(app.Body.Preedit.IsEmpty).IsTrue();
        await Assert.That(app.Body.ToHtml()).IsEqualTo("<p>ab<i>仮名</i></p>");
    }

    [Test]
    public async Task TheImeWindowStaysAtTheCompositionsStart()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(RichTextState.FromHtml("<p>ab</p>"));
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        host.Key(Keys.End);
        host.Settle();
        float start = host.TextInput.CaretX;
        var ev = new PlatformEvent { Kind = PlatformEventKind.TextEditing, EditCursor = 3 };
        ev.SetText("かなを");
        host.Post(ev);
        host.Pump();
        host.Settle();
        await Assert.That(app.Body.Preedit.ToString()).IsEqualTo("かなを");
        await Assert.That(host.TextInput.CaretX).IsEqualTo(start);
        ev.EditCursor = 1;
        host.Post(ev);
        host.Pump();
        host.Settle();
        await Assert.That(host.TextInput.CaretX).IsEqualTo(start);
    }

    [Test, NotInParallel("atspi")]
    public async Task AScreenReaderReadsMarksLinksAndTypesOverAtSpi()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(RichTextState.FromHtml(
            "<p>Hi <b>Ann</b>, see <a href=\"https://cushtyui.test\">the notes</a>.</p><ul><li>one</li></ul>"));
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = RichApp.Width,
            Height = RichApp.Height,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        host.Settle();
        host.Focus("Message", Role.TextField);
        var (code, log) = AccessibilityTests.RunAtSpi(host, "rich");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(app.Body.ToHtml())
            .IsEqualTo("<p><b>Annie</b>, see <a href=\"https://cushtyui.test\">the notes</a>.</p>"
                + "<ul><li>one</li></ul>");
        await Assert.That(app.Links).IsEqualTo(1);
        await Assert.That(app.Body.LinkClicked).IsEqualTo("https://cushtyui.test");
    }

    [Test, NotInParallel] // the no-GC region is process-wide
    public async Task TypingOnAtTheEndOfALongParagraphAllocatesNothing()
    {
        // A message being written: one paragraph growing as the user types, a few keys a frame. Once it has been this
        // long before, typing it again allocates nothing.
        using FontLibrary fonts = Headless.BundledFonts();
        var body = RichTextState.FromHtml("<p>Hi</p>");
        var app = new RichApp(body);
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        host.Key(Keys.End, KeyModifiers.Ctrl);
        host.Settle();
        int length = body.Length;
        void Round()
        {
            for (int i = 0; i < 50; i++)
            {
                host.Type(" the quick");
                host.Settle();
            }

            for (int i = 0; i < 50; i++)
            {
                for (int press = 0; press < 10; press++)
                {
                    host.Key(Keys.Backspace);
                }

                host.Settle();
            }
        }

        for (int i = 0; i < 30; i++)
        {
            Round(); // past the undo history filling to its cap; its text arena grows for a while after
        }

        await Assert.That(body.Length).IsEqualTo(length);
        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2; i++)
            {
                Round();
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(body.Length).IsEqualTo(length);
        await Allocations.AssertNone(bytes);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task EditingALongMessageAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var html = new System.Text.StringBuilder();
        while (html.Length < 24000)
        {
            html.Append(Sample);
        }

        var body = RichTextState.FromHtml(html.ToString());
        var app = new RichApp(body);
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        int length = body.Length;
        void Round()
        {
            // The same place each round: the start of the 40th block, a list item.
            host.Key(Keys.Home, KeyModifiers.Ctrl);
            for (int i = 0; i < 40; i++)
            {
                host.Key(Keys.Down);
            }

            host.Settle();
            // Typing and deleting.
            host.Type("hello there ");
            for (int i = 0; i < 12; i++)
            {
                host.Key(Keys.Backspace);
            }

            host.Settle();
            // Caret moves.
            for (int i = 0; i < 5; i++)
            {
                host.Key(Keys.Right);
            }

            for (int i = 0; i < 5; i++)
            {
                host.Key(Keys.Left);
            }

            for (int i = 0; i < 3; i++)
            {
                host.Key(Keys.Down);
            }

            for (int i = 0; i < 3; i++)
            {
                host.Key(Keys.Up);
            }

            host.Key(Keys.End);
            host.Key(Keys.Home);
            host.Settle();
            // Selecting, and marks toggled on and off.
            for (int i = 0; i < 6; i++)
            {
                host.Key(Keys.Right, KeyModifiers.Shift);
            }

            host.Key(Keys.B, KeyModifiers.Ctrl);
            host.Key(Keys.I, KeyModifiers.Ctrl);
            host.Settle();
            host.Key(Keys.B, KeyModifiers.Ctrl);
            host.Key(Keys.I, KeyModifiers.Ctrl);
            host.Key(Keys.Left);
            host.Settle();
            // Enter splits the last paragraph and Backspace joins it again; Shift+Enter and Backspace likewise. (In the
            // nested list item above, Backspace in the empty item would outdent it instead.)
            host.Key(Keys.End, KeyModifiers.Ctrl);
            host.Key(Keys.Enter);
            host.Type("x");
            host.Settle();
            host.Key(Keys.Backspace);
            host.Key(Keys.Backspace);
            host.Key(Keys.Enter, KeyModifiers.Shift);
            host.Settle();
            host.Key(Keys.Backspace);
            host.Settle();
        }

        // Rows come into view and go, and the text layouts they leave are taken by others: each grows to what it has
        // held, which is over by about 110 rounds.
        for (int i = 0; i < 150; i++)
        {
            Round();
        }

        await Assert.That(body.Length).IsEqualTo(length);
        await Assert.That(body.Length).IsGreaterThanOrEqualTo(10000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(body.Length).IsEqualTo(length);
        await Assert.That(body.ToHtml()).IsEqualTo(RichTextState.FromHtml(html.ToString()).ToHtml());
        await Allocations.AssertNone(bytes);
    }

    [Test]
    public async Task ARichEditorOnItsOwnPageTakesItsQuoteRuleAndCodeColours()
    {
        var state = RichTextState.FromHtml("<blockquote>Quoted words here</blockquote><pre>code block</pre>");
        var style = new RichTextStyle
        {
            Color = ColorF.Black,
            QuoteColor = new ColorF(0.8f, 0, 0),    // red text
            RuleColor = new ColorF(0, 0.8f, 0),     // a green bar
            CodeFill = new ColorF(0, 0, 0.8f),      // on blue
        };
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(10).Fill(ColorF.White);
            ui.RichTextEditor(state, Msg.None, style).Width(300).Height(140).Fill(ColorF.White);
        });
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 320, Height = 160, Fonts = fonts });
        host.Settle();
        RgbaImage img = host.Capture();
        await Assert.That(Near(img, 0, 204, 0)).IsGreaterThan(20);   // the bar
        await Assert.That(Near(img, 204, 0, 0)).IsGreaterThan(5);    // the quote's text
        await Assert.That(Near(img, 0, 0, 204)).IsGreaterThan(200);  // the code block's fill
    }

    // ---- The rich editor's quote, rule and code colours -------------------------------------------------------------

    private static int Near(RgbaImage img, byte red, byte green, byte blue)
    {
        int count = 0;
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                ReadOnlySpan<byte> pixel = img.Pixel(x, y);
                if (Math.Abs(pixel[0] - red) < 12 && Math.Abs(pixel[1] - green) < 12 && Math.Abs(pixel[2] - blue) < 12)
                {
                    count++;
                }
            }
        }

        return count;
    }

    [Test]
    public async Task FindScrollsToTheMatchAndTheOutlineScrollsToABlock()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LongDocApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 480, Fonts = fonts });
        host.Settle();
        await Assert.That(LinkShows(host)).IsFalse();

        host.Click("Find", Role.Button);
        host.Settle();
        await Assert.That(app.Rich.CurrentMatch).IsEqualTo(0);
        await Assert.That(LinkShows(host)).IsTrue();
        await Assert.That(host.Focused?.Name).IsNotEqualTo("Doc");

        host.Click("Top", Role.Button);
        host.Settle();
        await Assert.That(LinkShows(host)).IsFalse();

        host.Click("Last", Role.Button);
        host.Settle();
        await Assert.That(LinkShows(host)).IsTrue();
    }

    // The end of the paragraph was taken for another link, and a screen reader came to this one twice.
    [Test]
    public async Task ALinkAtTheEndOfAParagraphIsHeardOnce()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new LongDocApp();
        app.Rich.SetHtml("<p>See <a href=\"https://cushtyui.test\">zebra</a></p><p>After it.</p>");
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        int links = host.Semantics().Count(node => node.Role == Role.Link);
        await Assert.That(links).IsEqualTo(1);
    }

    private sealed class LongDocApp : App<SubMsg>
    {
        public readonly RichTextState Rich;

        public LongDocApp()
        {
            var html = new System.Text.StringBuilder();
            for (int i = 0; i < 40; i++)
            {
                html.Append("<p>Line ").Append(i).Append(" of the long document.</p>");
            }

            html.Append("<p>The <a href=\"https://cushtyui.test\">zebra</a> at the end.</p>");
            Rich = RichTextState.FromHtml(html.ToString());
        }

        protected override void Render()
        {
            Root.Fill(Colors.Background).Pad(20).Gap(8);
            Button("Find", new SubMsg(1)).Id(1);
            Button("Top", new SubMsg(2)).Id(2);
            Button("Last", new SubMsg(3)).Id(3);
            RichTextEditor(Rich, new SubMsg(0), new SubMsg(0)).Id("doc").Label("Doc").Height(200).FillWidth();
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            switch (message.Act)
            {
                case 1:
                    Rich.Find("zebra");
                    break;
                case 2:
                    ScrollToBlock("doc", 0);
                    break;
                case 3:
                    ScrollToBlock("doc", Rich.BlockCount - 1);
                    break;
            }
        }
    }

    private static bool LinkShows(HeadlessHost host) =>
        host.Semantics().FirstOrDefault(node => node.Role == Role.Link && node.Name == "zebra") is { } link
            && link.Is(SemanticState.Visible)
            && link.Bounds.Height > 0;

    // Text being composed goes where the selection was from its first letter, with that text's marks when it's
    // committed, and one undo brings back what was there, across blocks too.
    [Test]
    [Arguments("<p>one <b>two</b> three</p>", 4, 7, "<p>one &nbsp;three</p>", "<p>one <b>仮名</b> three</p>")]
    [Arguments("<p>one</p><p>two</p>", 1, 6, "<p>oo</p>", "<p>o仮名o</p>")]
    public async Task ComposingTakesTheSelectionsPlace(string html, int from, int to, string during, string after)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new RichApp(RichTextState.FromHtml(html));
        using HeadlessHost host = Open(app, fonts);
        FocusEditor(host);
        app.Body.Select(from, to);
        int changes = app.Changes;
        var composing = new PlatformEvent { Kind = PlatformEventKind.TextEditing, EditCursor = 1 };
        composing.SetText("か");
        host.Post(composing);
        host.Pump();
        await Assert.That(app.Body.ToHtml()).IsEqualTo(during);
        await Assert.That(app.Changes).IsGreaterThan(changes);
        await Assert.That(app.Body.Preedit.ToString()).IsEqualTo("か");
        host.Type("仮名");
        await Assert.That(app.Body.ToHtml()).IsEqualTo(after);
        app.Body.Undo();
        await Assert.That(app.Body.ToHtml()).IsEqualTo(html);
        await Assert.That((app.Body.SelectionStart, app.Body.SelectionEnd)).IsEqualTo((from, to));
    }
}
