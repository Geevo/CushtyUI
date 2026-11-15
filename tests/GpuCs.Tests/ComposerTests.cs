using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using Mail;

namespace GpuCs.Tests;

// The Mail sample's composer: the rich body, its toolbar, its menus and dialogs, and Send.
public class ComposerTests
{
    private static HeadlessHost Open(MailApp app, FontLibrary fonts, float scale = 1)
    {
        // The bundled fonts: the UI sans (ids 0 to 3) and Noto Sans Mono (id 4) for code; no serif.
        MailFonts.Sans = new RichTextStyle { Code = new FontId(4) };
        MailFonts.Mono = new RichTextStyle { Regular = new FontId(4), Bold = new FontId(4), Italic = new FontId(4), BoldItalic = new FontId(4), Code = new FontId(4) };
        MailFonts.HasMono = true;
        return new HeadlessHost(app, new HeadlessOptions { Width = MailApp.Width, Height = MailApp.Height, Scale = scale, Fonts = fonts });
    }

    private static string FocusedName(HeadlessHost host) => host.Focused?.Name ?? "(none)";

    [Test]
    public async Task ToolbarPressesKeepTheCaretInTheBody()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Message", Role.TextField);
        host.Type("plain ");
        host.Click("Bold", Role.Button);
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        await Assert.That(host.Find("Bold", Role.Button).Is(SemanticState.Checked)).IsTrue();
        host.Type("bold");
        host.Click("Bold", Role.Button);
        host.Type(" ");
        host.Click("Numbered list", Role.Button);
        host.Type("x");
        host.Settle();
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        await Assert.That(app.Body.ToHtml()).IsEqualTo("<ol><li>plain <b>bold</b> x</li></ol>");
        await Assert.That(host.Find("Numbered list", Role.Button).Is(SemanticState.Checked)).IsTrue();
        await Assert.That(host.Find("Bold", Role.Button).Is(SemanticState.Checked)).IsFalse();
    }

    [Test]
    public async Task AToolbarMenuTakesTheKeysQuietlyAndGivesThemBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Message", Role.TextField);
        host.Type("Hello");
        host.Click("Size", Role.Button);
        host.Settle();
        await Assert.That(host.Find("Size", Role.Button).Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(host.Focused!.Role).IsEqualTo(Role.CheckMenuItem); // the menu has the keys
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        host.Click("Size", Role.Button);
        host.Settle();
        host.Click("Large", Role.CheckMenuItem);
        host.Settle();
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        host.Type(" there");
        await Assert.That(app.Body.ToPlainText()).IsEqualTo("Hello there");
    }

    [Test]
    public async Task TheLinkDialogOpensOnItsFieldAndEnterSetsTheLink()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Message", Role.TextField);
        host.Type("see the notes");
        for (int i = 0; i < 9; i++) host.Key(Keys.Left, KeyModifiers.Shift);
        host.Click("Link", Role.Button);
        host.Settle();
        await Assert.That(app.LinkOpen).IsTrue();
        await Assert.That(FocusedName(host)).IsEqualTo("Address");
        host.Key('a', KeyModifiers.Ctrl);
        host.Type("https://example.org/notes");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.LinkOpen).IsFalse();
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        await Assert.That(app.Body.ToHtml()).IsEqualTo("<p>see <a href=\"https://example.org/notes\">the notes</a></p>");

        // Ctrl+K on the link edits it: the dialog shows its address and can remove it.
        host.Key(Keys.Left);
        host.Key('k', KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.LinkOpen).IsTrue();
        await Assert.That(host.Find("Address", Role.TextField).Value).IsEqualTo("https://example.org/notes");
        host.Click("Remove link", Role.Button);
        host.Settle();
        await Assert.That(app.Body.ToHtml()).IsEqualTo("<p>see the notes</p>");
    }

    [Test]
    public async Task TheContextMenuCutsAndPastesRichText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Message", Role.TextField);
        host.Type("one ");
        host.Key('b', KeyModifiers.Ctrl);
        host.Type("two");
        for (int i = 0; i < 3; i++) host.Key(Keys.Left, KeyModifiers.Shift);
        host.ContextClick("Message", Role.TextField);
        await Assert.That(app.Body.HasSelection).IsTrue();
        host.Click("Cut", Role.MenuItem);
        host.Settle();
        await Assert.That(app.Body.ToPlainText()).IsEqualTo("one ");
        await Assert.That(host.TextInput.ClipboardHtml).IsEqualTo("<p><b>two</b></p>");
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        host.Key(Keys.Home);
        // A right press puts the caret where it was pressed, as desktops do: the middle of the body is after the text.
        host.ContextClick("Message", Role.TextField);
        await Assert.That(app.Body.Caret).IsEqualTo(4);
        host.Click("Paste", Role.MenuItem);
        host.Settle();
        await Assert.That(app.Body.ToHtml()).IsEqualTo("<p>one <b>two</b></p>");
    }

    [Test]
    public async Task ASelectionStaysHighlightedWhileTheContextMenuIsOpen()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        // A field: its highlight is the window's one decoration.
        int subject = host.Focus("Subject", Role.TextField).VisualId;
        host.Type("Plans for the launch");
        for (int i = 0; i < 6; i++) host.Key(Keys.Left, KeyModifiers.Shift);
        host.Settle();
        await Assert.That(host.Compositor.DecorationCount(subject)).IsEqualTo(1);
        host.ContextClick("Subject", Role.TextField);
        await Assert.That(host.Find("Cut", Role.MenuItem)).IsNotNull();
        await Assert.That(app.Subject.SelectionEnd - app.Subject.SelectionStart).IsEqualTo(6);
        await Assert.That(host.Compositor.DecorationCount(subject)).IsEqualTo(1);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(FocusedName(host)).IsEqualTo("Subject");
        await Assert.That(host.Compositor.DecorationCount(subject)).IsEqualTo(1);
        // The rich body: its highlight is rects on each block's text.
        host.Focus("Message", Role.TextField);
        host.Type("one two");
        for (int i = 0; i < 3; i++) host.Key(Keys.Left, KeyModifiers.Shift);
        host.Settle();
        int rects = host.Compositor.CountRects(CommandKind.SelectRect);
        await Assert.That(rects).IsGreaterThan(0);
        host.ContextClick("Message", Role.TextField);
        await Assert.That(host.Find("Cut", Role.MenuItem)).IsNotNull();
        await Assert.That(host.Compositor.CountRects(CommandKind.SelectRect)).IsEqualTo(rects);
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(FocusedName(host)).IsEqualTo("Message");
        await Assert.That(host.Compositor.CountRects(CommandKind.SelectRect)).IsEqualTo(rects);
        // Focus moving on to another field takes the highlight away, as before.
        host.Click("Subject", Role.TextField);
        host.Settle();
        await Assert.That(host.Compositor.CountRects(CommandKind.SelectRect)).IsEqualTo(0);
    }

    [Test]
    public async Task SendShowsHtmlAndPlainTextAndUndoBringsTheBodyBack()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp();
        app.To.Chips.Add("Ann Archer");
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Message", Role.TextField);
        MailShot.Compose(host);
        string html = app.Body.ToHtml();
        await Assert.That(html).IsEqualTo("<p>Hi all,</p><p>Here is where the launch stands. <b>Pat</b>, could you check the <i>dates</i> with your team?</p>"
            + "<ul><li>Print run booked</li><li>Slides with <u>Dee</u></li><li>Still to confirm the venue</li></ul><p>Thanks,<br>Robin</p>");
        host.Click("Send", Role.Button);
        host.Settle();
        await Assert.That(app.SentHtml).IsEqualTo(html);
        await Assert.That(host.Find("Message sent", Role.Dialog).Name).IsEqualTo("Message sent");
        await Assert.That(app.Body.IsEmpty).IsTrue();
        host.Click("Close", Role.Button);
        host.Settle();
        host.Click("Undo", Role.Button);
        host.Settle();
        await Assert.That(app.Body.ToHtml()).IsEqualTo(html);
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task TheComposerMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MailApp { Theme = dark ? Theme.Dark : Theme.Light };
        app.To.Chips.Add("Ann Archer");
        app.To.Chips.Add("Bob Baker");
        app.Subject.SetText("Plans for the launch");
        using HeadlessHost host = Open(app, fonts, scale);
        host.Settle();
        host.Focus("Message", Role.TextField);
        MailShot.Compose(host);
        host.Key(Keys.Enter);
        host.Click("Quote", Role.Button);
        host.Type("Plan: ");
        host.Key('k', KeyModifiers.Ctrl); // no selection: the address goes in as a link
        host.Settle();
        host.Type("https://example.org/plan");
        host.Key(Keys.Enter);
        host.Settle();
        host.Key(Keys.Enter);
        host.Click("Code block", Role.Button);
        host.Type("make launch DATE=2026-12-01");
        host.PointerMove(1, 1);
        host.Key(Keys.Left, KeyModifiers.Shift | KeyModifiers.Ctrl); // a selection in the shot
        host.Settle(2);
        await Assert.That(app.Body.ToHtml()).EndsWith("<blockquote><p>Plan: <a href=\"https://example.org/plan\">https://example.org/plan</a></p></blockquote>"
            + "<pre>make launch DATE=2026-12-01</pre>");
        ImageDiff diff = Headless.CheckGolden(host, $"composer-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }
}
