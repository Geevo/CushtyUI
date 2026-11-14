using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public class DialogTests
{
    [Test]
    public async Task AMessageBoxReadsAsAnAlertNamedAndDescribedByItsText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        app.Ask(BAct.About);
        host.Settle();
        SemanticNode alert = host.Find("About", Role.Alert);
        await Assert.That(alert.Description).IsEqualTo("A test of dialogs.");
        await Assert.That(M20.Focused(host)).IsEqualTo("OK");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Closes).IsEqualTo(1);
        await Assert.That(M20.Has(host, "About", Role.Alert)).IsFalse();
    }

    [Test]
    public async Task TheScrimBlocksPressesAndHoverBehindTheDialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        SemanticNode behind = host.Find("Behind", Role.Button), file = host.Find("File", Role.MenuItem);
        app.Ask(BAct.Confirm);
        host.Settle();

        M20.ClickOn(host, behind);
        host.Settle();
        M20.ClickOn(host, file);
        host.Settle();
        await Assert.That(app.Behinds).IsEqualTo(0);
        await Assert.That(app.Menu).IsEqualTo(-1);
        await Assert.That(app.Closes).IsEqualTo(0); // a press outside doesn't dismiss a dialog
        await Assert.That(app.Asking).IsEqualTo(BAct.Confirm);

        // Hovering behind changes nothing: no frames.
        int frames = host.FramesRendered;
        M20.MoveOver(host, behind);
        host.Advance(1);
        await Assert.That(host.FramesRendered - frames).IsEqualTo(0);

        // F10 and window shortcuts don't reach behind it either.
        host.Key(Keys.F10);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsNotEqualTo("File");
        host.Key(Keys.S, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Saves).IsEqualTo(0);
    }

    [Test]
    public async Task TabStaysInTheDialogAndEnterPressesTheDefault()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        M20.ClickOn(host, host.Find("After", Role.Button));
        host.Settle();
        host.Key(Keys.Tab, KeyModifiers.Shift); // focus a control behind, from the keyboard
        host.Settle();
        string before = M20.Focused(host);
        await Assert.That(before).IsNotEqualTo("");

        app.Ask(BAct.Confirm);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("Save"); // the default has the focus
        await Assert.That(host.Find("Save", Role.Button).Is(SemanticState.Default)).IsTrue();
        for (int i = 0; i < 5; i++)
        {
            host.Key(Keys.Tab);
            host.Settle();
            await Assert.That(M20.Focused(host)).IsIn("Save", "Cancel");
        }

        // Enter on Cancel presses Cancel; elsewhere it presses the default.
        host.Key(Keys.Tab);
        host.Settle();
        if (M20.Focused(host) == "Save") host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(M20.Focused(host)).IsEqualTo("Cancel");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Closes).IsEqualTo(1);
        await Assert.That(app.Saves).IsEqualTo(0);
        await Assert.That(M20.Focused(host)).IsEqualTo(before); // the focus comes back

        app.Ask(BAct.Confirm);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Saves).IsEqualTo(1);
    }

    [Test]
    public async Task ADestructiveConfirmDefaultsToCancelAndEscapeCancels()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        app.Ask(BAct.Discard);
        host.Settle();
        await Assert.That(host.Find("Discard changes?", Role.Alert).Description).IsEqualTo("They will be lost.");
        await Assert.That(M20.Focused(host)).IsEqualTo("Cancel");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Discards).IsEqualTo(0);
        await Assert.That(app.Closes).IsEqualTo(1);

        app.Ask(BAct.Discard);
        host.Settle();
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Closes).IsEqualTo(2);

        app.Ask(BAct.Discard);
        host.Settle();
        M20.ClickOn(host, host.Find("Discard", Role.Button));
        host.Settle();
        await Assert.That(app.Discards).IsEqualTo(1);
    }

    [Test]
    public async Task ADialogTooTallForTheWindowKeepsAMarginAndScrolls()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 150, Fonts = fonts });
        host.Settle();
        app.Ask(BAct.About);
        host.Settle();
        SemanticNode alert = host.Find("About", Role.Alert), ok = host.Find("OK", Role.Button);
        await Assert.That(alert.Bounds.Y).IsEqualTo(24f);
        await Assert.That(alert.Bounds.Height).IsEqualTo(150f - 48);
        // The focused default is scrolled into view; scrolling back up moves it down, out of the clip.
        await Assert.That(ok.Bounds.Bottom).IsLessThanOrEqualTo(alert.Bounds.Bottom);
        host.Wheel(alert.Bounds.X + 40, alert.Bounds.Y + 40, 0, -200);
        host.Settle();
        SemanticNode scrolled = host.Find("OK", Role.Button);
        await Assert.That(scrolled.Bounds.Y).IsGreaterThan(ok.Bounds.Y);
    }

    [Test]
    public async Task EnterInAMultiLineFieldInADialogIsANewLine()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        app.Ask(BAct.Note);
        host.Settle();
        await Assert.That(host.Find("Note", Role.Dialog).Name).IsEqualTo("Note");
        await Assert.That(M20.Focused(host)).IsEqualTo("Add"); // the default, not the field
        host.Focus("Text", Role.TextField);
        host.Type("a");
        host.Key(Keys.Enter);
        host.Type("b");
        host.Settle();
        await Assert.That(app.Note.Text.ToString()).IsEqualTo("a\nb");
        await Assert.That(app.Saves).IsEqualTo(0);
        host.Key(Keys.Tab);
        host.Key(Keys.Tab);
        host.Key(Keys.Enter); // on Cancel
        host.Settle();
        await Assert.That(app.Closes).IsEqualTo(1);
    }

    [Test]
    public async Task AnOpenDialogIsIdle()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = M20.Open(app, fonts);
        host.Settle();
        app.Ask(BAct.Confirm);
        host.Settle();
        int frames = host.FramesRendered;
        host.Advance(2);
        await Assert.That(host.FramesRendered - frames).IsEqualTo(0);
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task AConfirmMatchesItsGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp { Theme = dark ? Theme.Dark : Theme.Light, Asking = BAct.Discard };
        using HeadlessHost host = M20.Open(app, fonts, scale);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, $"dialog-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }
}
