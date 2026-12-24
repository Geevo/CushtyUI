using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public class DialogTests
{
    // A picture looked at alone: the dialog kept 24 px from every edge and no wider than 480.
    [Test]
    public async Task ADialogThatFillsTheWindowGoesToItsEdgesAndFollowsIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool dismissed = false;
        var app = new SceneApp(
            ui =>
            {
                using (ui.Dialog(label: "Photo").FillWindow().OnDismiss(new Msg()))
                {
                    ui.Box(id: 1, role: Role.Image, label: "Hills").FillWidth().Grow();
                    ui.Text("Hills");
                }
            },
            _ => dismissed = true);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 900, Height = 700, Fonts = fonts });
        host.Settle();
        await Assert.That(host.Find("Photo", Role.Dialog).Bounds).IsEqualTo(new RectF(0, 0, 900, 700));
        RectF picture = host.Find("Hills", Role.Image).Bounds;
        await Assert.That(picture.Width).IsEqualTo(860);
        await Assert.That(picture.Height).IsGreaterThan(600);

        host.Resize(500, 400);
        host.Settle();
        await Assert.That(host.Find("Photo", Role.Dialog).Bounds).IsEqualTo(new RectF(0, 0, 500, 400));
        host.Key(Keys.Escape);
        await Assert.That(dismissed).IsTrue();
    }

    // A screen reader's focus on a button behind a dialog was turned down, but its scroll to the same button moved
    // the page under the dialog.
    // A desktop screen reader's ScrollIntoView goes through the windows' router, which had no such method: the
    // interface's default turned it down, and the page stayed at 0 though the app scrolls when asked itself.
    [Test]
    public async Task AScreenReadersScrollReachesTheAppThroughItsWindow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).FillWidth().FillHeight().Scroll())
            {
                ui.Box().Id(1).Size(100, 1500);
                ui.Box().Id(2).Size(120, 40).Role(Role.Button).Label("Far down");
                ui.Box().Id(3).Size(100, 400);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        float before = host.Find("Far down", Role.Button).Bounds.Y;
        int far = host.WindowSemantics().First(node => node.Name == "Far down").VisualId;
        await Assert.That(host.WindowActions.ScrollIntoView(far)).IsTrue();
        host.Settle();
        await Assert.That(host.Find("Far down", Role.Button).Bounds.Y).IsLessThan(before - 1000);
    }

    // An arrow pressed with nothing that scrolls in front went to the first scroller in the window, seen or not.
    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    public async Task AnArrowKeyDoesntScrollThePageBehindADialogOrAnInertOne(bool dialog, bool inert)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).FillWidth().FillHeight().Scroll().Inert(inert))
            {
                ui.Text("Top");
                ui.Box().Id(1).Size(100, 1500);
            }

            if (dialog)
            {
                using (ui.Dialog(label: "Photo"))
                {
                    ui.Text("Hills");
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        int page = Headless.TheLine(host, "Top").Parent + 1; // what is drawn is numbered from 1
        host.Key(Keys.Down);
        host.Key(Keys.PageDown);
        host.Settle();
        host.Snapshot.TryGetScrollOffset(page, out System.Numerics.Vector2 offset);
        await Assert.That(offset.Y > 100).IsEqualTo(!dialog && !inert);
    }

    [Test]
    public async Task AScreenReadersScrollDoesntMoveThePageBehindADialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool asking = true;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).FillWidth().FillHeight().Scroll())
            {
                ui.Box().Id(1).Size(100, 1500);
                ui.Box().Id(2).Size(120, 40).Role(Role.Button).Label("Far down");
                ui.Box().Id(3).Size(100, 400);
            }

            if (asking)
            {
                using (ui.Dialog(id: 2, label: "Saving"))
                {
                    ui.Button("Done", Msg.Inner).Id(1);
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        var actions = (ISemanticActions)app;
        float before = host.Find("Far down", Role.Button).Bounds.Y;
        await Assert.That(actions.Focus(host.Find("Far down", Role.Button).VisualId)).IsFalse();
        await Assert.That(actions.ScrollIntoView(host.Find("Far down", Role.Button).VisualId)).IsFalse();
        host.Settle();
        await Assert.That(host.Find("Far down", Role.Button).Bounds.Y).IsEqualTo(before);

        // With the dialog closed, it scrolls there.
        asking = false;
        app.Rerender();
        host.Settle();
        await Assert.That(actions.ScrollIntoView(host.Find("Far down", Role.Button).VisualId)).IsTrue();
        host.Settle();
        await Assert.That(host.Find("Far down", Role.Button).Bounds.Bottom).IsLessThanOrEqualTo(300);
    }

    [Test]
    public async Task AMessageBoxReadsAsAnAlertNamedAndDescribedByItsText()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        app.Ask(BAct.About);
        host.Settle();
        SemanticNode alert = host.Find("About", Role.Alert);
        await Assert.That(alert.Description).IsEqualTo("A test of dialogs.");
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("OK");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Closes).IsEqualTo(1);
        await Assert.That(MenuBarHost.Has(host, "About", Role.Alert)).IsFalse();
    }

    [Test]
    public async Task TheScrimBlocksPressesAndHoverBehindTheDialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        SemanticNode behind = host.Find("Behind", Role.Button), file = host.Find("File", Role.MenuItem);
        app.Ask(BAct.Confirm);
        host.Settle();

        MenuBarHost.ClickOn(host, behind);
        host.Settle();
        MenuBarHost.ClickOn(host, file);
        host.Settle();
        await Assert.That(app.Behinds).IsEqualTo(0);
        await Assert.That(app.OpenMenu).IsEqualTo(-1);
        await Assert.That(app.Closes).IsEqualTo(0); // a press outside doesn't dismiss a dialog
        await Assert.That(app.Asking).IsEqualTo(BAct.Confirm);

        // Hovering behind changes nothing: no frames.
        int frames = host.FramesRendered;
        MenuBarHost.MoveOver(host, behind);
        host.Advance(1);
        await Assert.That(host.FramesRendered - frames).IsEqualTo(0);

        // F10 and window shortcuts don't reach behind it either.
        host.Key(Keys.F10);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsNotEqualTo("File");
        host.Key(Keys.S, KeyModifiers.Ctrl);
        host.Settle();
        await Assert.That(app.Saves).IsEqualTo(0);
    }

    [Test]
    public async Task TabStaysInTheDialogAndEnterPressesTheDefault()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new BarApp();
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        MenuBarHost.ClickOn(host, host.Find("After", Role.Button));
        host.Settle();
        host.Key(Keys.Tab, KeyModifiers.Shift); // focus a control behind, from the keyboard
        host.Settle();
        string before = MenuBarHost.Focused(host);
        await Assert.That(before).IsNotEqualTo("");

        app.Ask(BAct.Confirm);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Save"); // the default has the focus
        await Assert.That(host.Find("Save", Role.Button).Is(SemanticState.Default)).IsTrue();
        for (int i = 0; i < 5; i++)
        {
            host.Key(Keys.Tab);
            host.Settle();
            await Assert.That(MenuBarHost.Focused(host)).IsIn("Save", "Cancel");
        }

        // Enter on Cancel presses Cancel; elsewhere it presses the default.
        host.Key(Keys.Tab);
        host.Settle();
        if (MenuBarHost.Focused(host) == "Save")
        {
            host.Key(Keys.Tab);
        }

        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Cancel");
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Closes).IsEqualTo(1);
        await Assert.That(app.Saves).IsEqualTo(0);
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo(before); // the focus comes back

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
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        app.Ask(BAct.Discard);
        host.Settle();
        await Assert.That(host.Find("Discard changes?", Role.Alert).Description).IsEqualTo("They will be lost.");
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Cancel");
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
        MenuBarHost.ClickOn(host, host.Find("Discard", Role.Button));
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
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
        host.Settle();
        app.Ask(BAct.Note);
        host.Settle();
        await Assert.That(host.Find("Note", Role.Dialog).Name).IsEqualTo("Note");
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Add"); // the default, not the field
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
        using HeadlessHost host = MenuBarHost.Open(app, fonts);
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
        using HeadlessHost host = MenuBarHost.Open(app, fonts, scale);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, $"dialog-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task ANameInTheOpenDialogAndBehindItMeansTheDialogs()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool open = false;
        int refunded = 0;
        var app = new SceneApp(ui =>
        {
            ui.Button("Refund", Msg.Toggle).Id(1);
            if (open)
            {
                using (ui.Dialog().Id(2).OnDismiss(Msg.Toggle).Label("Refund order"))
                {
                    ui.Text("Refund $40 to the card it came from?").Id(1);
                    ui.Button("Refund", Msg.Remove).Id(2);
                }
            }
        }, message =>
        {
            if (message == Msg.Toggle)
            {
                open = !open;
            }
            else if (message == Msg.Remove)
            {
                refunded++;
                open = false;
            }
        })
        { Theme = Theme.Dark };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 500, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        host.Click("Refund", Role.Button);
        host.Settle();
        await Assert.That(open).IsTrue();
        await Assert.That(host.Find("Refund order").Is(SemanticState.Modal)).IsTrue();
        host.Click("Refund", Role.Button); // was: 2 elements match
        host.Settle();
        await Assert.That(refunded).IsEqualTo(1);
        await Assert.That(open).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EachDialogTakesTheFocusWhenItOpensWhateverWasOpenBefore(bool toasts)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DialogsApp(toasts);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 480, Fonts = fonts });
        host.Settle();
        (string Opener, string Focus)[] steps =
        [
            ("Rename", "Name"), ("Delete", "Cancel"), ("About", "OK"),
            ("Delete", "Cancel"), ("Rename", "Name"), ("About", "OK"),
        ];
        foreach ((string opener, string focus) in steps)
        {
            host.Click(opener, Role.Button);
            host.Settle();
            await Assert.That(host.Focused?.Name).IsEqualTo(focus);
            host.Key(Keys.Escape);
            host.Settle();
            await Assert.That(app.Open).IsEqualTo(0);
        }
    }

    [Test]
    public async Task EscapeInARichTextFieldInADialogClosesTheDialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new DialogsApp(false) { Open = 4 };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 480, Fonts = fonts });
        host.Settle();
        host.Focus("Message", Role.TextField);
        host.Type("Hello");
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Message");
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(app.Open).IsEqualTo(0);
    }

    [Test]
    public async Task AWindowsDefaultButtonTakesEnterWhenNoDialogOrPopupIsOpen()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ExportWindowApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 360, Fonts = fonts });
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle(); // nothing focused
        await Assert.That(app.Exports).IsEqualTo(1);
        host.Focus("Name", Role.TextField);
        host.Key(Keys.Enter);
        host.Settle(); // a line field
        await Assert.That(app.Exports).IsEqualTo(2);
        host.Focus("Note", Role.TextField);
        host.Key(Keys.Enter);
        host.Settle(); // a new line, not the default
        await Assert.That(app.Exports).IsEqualTo(2);
        host.Focus("Cancel", Role.Button);
        host.Key(Keys.Enter);
        host.Settle(); // the focused button
        await Assert.That((app.Exports, app.Cancels)).IsEqualTo((2, 1));
        host.Click("Menu", Role.Button);
        host.Settle();
        await Assert.That(app.MenuOpen).IsTrue();
        host.Key(Keys.Enter);
        host.Settle(); // the menu's
        await Assert.That(app.Exports).IsEqualTo(2);
    }

    // A window used as a dialog: a field, a multi-line note, Cancel and a default Export; a menu that opens on Menu.
    private sealed class ExportWindowApp : App<SubMsg>
    {
        public int Exports, Cancels;
        public bool MenuOpen;
        private readonly TextEditor _name = new("Note"), _note = new() { Multiline = true };
        protected override void Render()
        {
            Root.Fill(Colors.Background).Pad(20).Gap(8);
            TextField(_name).Id("name").Label("Name");
            TextField(_note).Id("note").Label("Note").Height(60);
            using (Within(Button("Menu", new SubMsg(3)).Id(3)))
            {
                if (MenuOpen)
                {
                    using (Menu().OnDismiss(new SubMsg(4)))
                    {
                        MenuItem("Close", new SubMsg(4)).Id(1);
                    }
                }
            }

            Button("Cancel", new SubMsg(1)).Id(4);
            Button("Export", new SubMsg(2), ButtonKind.Primary).Id(5).Default();
        }
        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 1)
            {
                Cancels++;
            }
            else if (message.Act == 2)
            {
                Exports++;
            }
            else
            {
                MenuOpen = message.Act == 3;
            }
        }
    }

    // A dialog asking whether to replace a file, with a box to tick for every other one and Keep both as its default.
    private sealed class ReplaceApp : App<SubMsg>
    {
        public bool ForAll;
        public int Kept;

        protected override void Render()
        {
            using (Dialog(id: 1, label: "Replace notes.txt?").OnDismiss(new SubMsg(0)))
            {
                Checkbox("Do this for every other item", ForAll, new SubMsg(1)).Id(1);
                Button("Keep both", new SubMsg(2), ButtonKind.Primary).Id(2).Default();
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 1)
            {
                ForAll = !ForAll;
            }
            else if (message.Act == 2)
            {
                Kept++;
            }
        }
    }

    // Enter on a focused checkbox goes to the dialog's default button, as a browser's form takes it; Space ticks it.
    [Test]
    public async Task EnterOnACheckboxPressesTheDefaultAndSpaceTicksIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ReplaceApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 500, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click("Do this for every other item", Role.Checkbox);
        host.Settle();
        await Assert.That(app.ForAll).IsTrue();

        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Kept).IsEqualTo(1);
        await Assert.That(app.ForAll).IsTrue();

        host.Key(Keys.Space);
        host.Settle();
        await Assert.That(app.ForAll).IsFalse();
        await Assert.That(app.Kept).IsEqualTo(1);
    }

    // A dialog taller than a short window: two boxes side by side, a note, a box to tick and a row of buttons.
    private sealed class TallReplaceApp : App<SubMsg>
    {
        public int Kept;

        protected override void Render()
        {
            using (Dialog(id: 1, label: "Replace notes.txt?").Width(540).MaxWidth(540).OnDismiss(new SubMsg(0)))
            {
                DialogTitle("Replace notes.txt?");
                Text("An item with this name is already in the folder.", id: 2).Wrap();
                using (Grid(id: 3).FillWidth().Gap(10).Columns(2))
                {
                    Box(id: 1).Height(160).Fill(Colors.Field);
                    Box(id: 2).Height(160).Fill(Colors.Field);
                }

                Text("Same size and date: these are probably the same file.", id: 4);
                Checkbox("Do this for every other item", false, new SubMsg(1), id: 5);
                using (Row(id: 6).FillWidth().Gap(8))
                {
                    Button("Cancel", new SubMsg(0), id: 1);
                    Spacer(id: 2);
                    Button("Keep both", new SubMsg(2), ButtonKind.Primary, id: 3).Default();
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 2)
            {
                Kept++;
            }
        }
    }

    // In a window shorter than the dialog, the card stays DialogMargin inside the window and its content scrolls, so
    // its buttons are reached by scrolling it.
    [Test]
    public async Task ADialogTallerThanTheWindowScrollsInsideIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TallReplaceApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 560, Height = 360, Fonts = fonts });
        host.Settle();
        SemanticNode dialog = host.Find("Replace notes.txt?", Role.Dialog);
        SemanticNode keep = host.Find("Keep both", Role.Button);
        await Assert.That(dialog.Bounds.Bottom).IsLessThanOrEqualTo(360 - ElementTree<SubMsg>.DialogMargin);
        await Assert.That(keep.Bounds.Bottom).IsLessThanOrEqualTo(dialog.Bounds.Bottom);

        // Opened on its default button, it is scrolled down to it, its title passing under its padded top: what a
        // scroller does, not text without padding.
        List<ElementProblem> problems = host.Check();
        await Assert.That(problems).IsEmpty().Because(string.Join('\n', problems));
        host.Click("Keep both", Role.Button);
        host.Settle();
        await Assert.That(app.Kept).IsEqualTo(1);
    }

    [Test]
    public async Task AScrimTakesItsOwnColourAndBlursWhatsUnderIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new PaletteApp { Top = 300, CardHeight = 60, ScrimFill = new ColorF(0, 0, 1, 0.5f), ScrimBlur = 4 };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        RgbaImage shot = host.Capture();

        // Away from the edge, the black half under half-strength blue: blue, no red.
        (int leftRed, int leftBlue) = (shot.Pixel(40, 40)[0], shot.Pixel(40, 40)[2]);
        await Assert.That(leftBlue).IsGreaterThan(100);
        await Assert.That(leftRed).IsLessThan(20);

        // Two px either side of the black-white edge, blurred: the two sides near each other, not black and white.
        int before = shot.Pixel(198, 40)[0];
        int after = shot.Pixel(201, 40)[0];
        await Assert.That(Math.Abs(after - before)).IsLessThan(60);
        await Assert.That(before).IsGreaterThan(20);
    }

    [Test]
    public async Task ControlsBehindADialogArentTargetsToCheck()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new BehindApp(),
            new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        await Assert.That(host.Check().Count(problem => problem.Code == "small-target")).IsEqualTo(0);
    }

    internal sealed class BehindApp : App<PaletteMsg>
    {
        protected override void Render()
        {
            // Two small buttons side by side, crowding each other: under a dialog, they can't be clicked.
            using (Row(id: 1).Pad(20).Gap(2))
            {
                Button("A", new PaletteMsg(1)).Id(1).Size(16, 16).Pad(0);
                Button("B", new PaletteMsg(2)).Id(2).Size(16, 16).Pad(0);
            }

            using (Dialog(id: 2, label: "Palette").OnDismiss(new PaletteMsg(0)).DialogTop(100))
            {
                Button("Close", new PaletteMsg(3)).Id(1);
            }
        }

        protected override void Update(UiContext ui, PaletteMsg message)
        {
        }
    }

    [Test]
    public async Task AListsScrollbarDoesntShowThroughADialogOverIt()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new ListUnderApp(),
            new HeadlessOptions { Width = 400, Height = 400, Fonts = fonts });
        host.Settle();
        RectF card = host.Find("Code", Role.Dialog).Bounds;
        await Assert.That(card.X).IsLessThan(250f);
        await Assert.That(card.Y).IsLessThan(15f);
        RgbaImage shot = host.Capture();

        // The list's bar is at its right edge, x 285 to 300, from its top: under the card, all of that is the card's
        // own fill, as it is further left.
        int differing = 0;
        for (int y = 20; y < 40; y++)
        {
            ReadOnlySpan<byte> plain = shot.Pixel(250, y);
            for (int x = 285; x < 300; x++)
            {
                ReadOnlySpan<byte> pixel = shot.Pixel(x, y);
                if (Math.Abs(pixel[0] - plain[0]) + Math.Abs(pixel[1] - plain[1]) + Math.Abs(pixel[2] - plain[2]) > 6)
                {
                    differing++;
                }
            }
        }

        await Assert.That(differing).IsEqualTo(0);
    }

    internal sealed class ListUnderApp : App<PaletteMsg>
    {
        protected override void Render()
        {
            // A list with a bar, 300 px wide in a 400 px window, and a dialog over all of it but the window's edges.
            using (Column(id: 1).Width(300).Height(300).Scroll(ScrollMode.Vertical).Scrollbars())
            {
                Box(id: 1).Height(3000).FillWidth().Fill(new ColorF(0, 0, 0));
            }

            using (Dialog(id: 2, label: "Code").Width(360).Height(380).Pad(0).DialogTop(10))
            {
                Text("Over the list", id: 1);
            }
        }

        protected override void Update(UiContext ui, PaletteMsg message)
        {
        }
    }

    [Test]
    [Arguments(1f)]
    [Arguments(1.5f)]
    public async Task TextInADialogThatGrowsMovesWithItAndLandsOnItsRestPixels(float scale)
    {
        // The dialog's own edges move by fractions of a pixel, but its text snapped to whole pixels every frame:
        // it stepped a pixel at a time against the card through the slow end of the move, as a sliding page did.
        using FontLibrary fonts = Headless.BundledFonts();
        var grow = new Grow();
        using HeadlessHost host = Open(grow, fonts, scale, out SceneApp app);
        int title = TitleVisual(app);
        host.Compositor.TryGetOnScreen(title, host.Now, out RectF start, out _);
        grow.Error = true;
        app.Rerender();
        host.Pump();
        RectF rest;
        using (HeadlessHost grown = Open(new Grow { Error = true }, fonts, scale, out SceneApp other))
        {
            grown.Compositor.TryGetOnScreen(TitleVisual(other), grown.Now, out rest, out _);
        }

        await Assert.That(start.Y - rest.Y).IsGreaterThan(4f); // it moves up

        var offsets = new List<float>();
        var shots = new List<RgbaImage>();
        RgbaImage? before = null; // the last frame before it rests
        for (int i = 0; i < 600; i++)
        {
            host.Advance(1.0 / 240, 1.0 / 240);
            host.Compositor.TryGetOnScreen(title, host.Now, out RectF onScreen, out _);
            float offset = (onScreen.Y - rest.Y) * scale;
            if (MathF.Abs(offset) < 0.001f)
            {
                break;
            }

            if (MathF.Abs(offset) < 0.05f)
            {
                before = host.Capture();
            }

            if (MathF.Abs(offset) > 6 || MathF.Abs(offset) < 0.05f || shots.Count == 24)
            {
                continue;
            }

            offsets.Add(offset);
            shots.Add(host.Capture());
        }

        host.Settle();
        RgbaImage settled = host.Capture();
        await Assert.That(shots.Count).IsGreaterThan(8);

        // The centre of the title's ink follows the exact place the title is at, and settled it is where it was going.
        int top = (int)((rest.Y - 8) * scale), bottom = (int)((rest.Bottom + 8) * scale);
        int left = (int)((rest.X + 2) * scale), right = (int)((rest.X + 120) * scale);
        Span<byte> fill = settled.Pixel(left, top);
        int ground = fill[0] + fill[1] + fill[2];
        float at = InkCentre(settled, top, bottom, left, right, ground);
        float worst = 0;
        for (int i = 0; i < shots.Count; i++)
        {
            float centre = InkCentre(shots[i], top, bottom, left, right, ground);
            worst = MathF.Max(worst, MathF.Abs(centre - at - offsets[i]));
        }

        await Assert.That(worst).IsLessThan(0.05f);

        // And its last step, into place, changes no pixel by more than a level or two, the icon's neither.
        int pop = 0;
        for (int i = 0; i < settled.Pixels.Length; i++)
        {
            pop = Math.Max(pop, Math.Abs(before!.Pixels[i] - settled.Pixels[i]));
        }

        await Assert.That(pop).IsLessThan(8);
    }

    private const int WindowWidth = 480, WindowHeight = 360;

    private sealed class Grow { public bool Error; }

    private static readonly CushtyUI.Imaging.VectorPath Plus =
        CushtyUI.Imaging.VectorPath.Parse("M12 5v14M5 12h14").WithStroke(2);

    private static HeadlessHost Open(Grow grow, FontLibrary fonts, float scale, out SceneApp app)
    {
        app = new SceneApp(ui =>
        {
            ui.Root.Fill(ui.Theme.Background);
            using (ui.Dialog().Id(900).OnDismiss(Msg.None).Label("Rename"))
            {
                ui.Text("Rename the document").Id(1);
                ui.Icon(Plus).Id(3).Size(20, 20);
                if (grow.Error)
                {
                    ui.Text("The name can't be empty.").Id(2);
                }
            }
        });
        var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = WindowWidth,
            Height = WindowHeight,
            Fonts = fonts,
            Render = true,
            Scale = scale,
        });
        host.Settle();
        return host;
    }

    private static int TitleVisual(SceneApp app)
    {
        ElementTree<Msg> tree = app.Tree;
        int dialog = tree.FindChild(ElementTree<Msg>.RootVisualId, 900);
        return tree.FindChild(dialog, 1);
    }

    // The ink-weighted mean row of the box [left, right) × [top, bottom), against the ground's brightness.
    private static float InkCentre(RgbaImage image, int top, int bottom, int left, int right, int ground)
    {
        double sum = 0, weight = 0;
        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                Span<byte> pixel = image.Pixel(x, y);
                double ink = Math.Abs(pixel[0] + pixel[1] + pixel[2] - ground);
                sum += ink * y;
                weight += ink;
            }
        }

        return (float)(sum / weight);
    }

    [Test]
    public async Task ADialogGivenATopStaysThereAsItsHeightChanges()
    {
        RectF middle = Card(new PaletteApp(), 800, 880);
        await Assert.That(middle.Y).IsEqualTo(365f);

        RectF placed = Card(new PaletteApp { Top = 88 }, 800, 880);
        RectF taller = Card(new PaletteApp { Top = 88, CardHeight = 400 }, 800, 880);
        await Assert.That(placed.Y).IsEqualTo(88f);
        await Assert.That(taller.Y).IsEqualTo(88f);
        await Assert.That(placed.X).IsEqualTo(220f);

        // In a window too short for it the card moves up, keeping the dialog margin under it.
        RectF squeezed = Card(new PaletteApp { Top = 88 }, 800, 200);
        await Assert.That(squeezed.Y).IsEqualTo(26f);
    }

    private static RectF Card(PaletteApp app, int width, int height)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = width,
            Height = height,
            Fonts = fonts,
            Render = false,
        });
        host.Settle();
        return host.Find("Palette", Role.Dialog).Bounds;
    }

    // Buttons that open one of three dialogs, all described under one key: one with a field, a confirm, a message box.
    internal sealed class DialogsApp(bool toasts) : App<SubMsg>
    {
        public int Open;
        private readonly TextEditor _name = new("Note");
        private readonly ToastState _toasts = new();
        private readonly RichTextState _rich = new();
        protected override void Render()
        {
            Root.Fill(Colors.Background).Pad(20).Gap(8);
            Button("Rename", new SubMsg(1, 1)).Id(1);
            Button("Delete", new SubMsg(1, 2)).Id(2);
            Button("About", new SubMsg(1, 3)).Id(3);
            switch (Open)
            {
                case 1:
                    using (Dialog().Id(900).OnDismiss(new SubMsg(0)).Label("Rename"))
                    {
                        TextField(_name).Id("name").Label("Name");
                        Button("Save", new SubMsg(0), ButtonKind.Primary).Id(2).Default();
                    }

                    break;
                case 2:
                    Confirm("Delete it?", "It goes for good.", "Delete",
                        new SubMsg(0), new SubMsg(0), ButtonKind.Destructive).Id(900);
                    break;
                case 3:
                    MessageBox("About", "A test.", new SubMsg(0)).Id(900);
                    break;
                case 4:
                    using (Dialog().Id(900).OnDismiss(new SubMsg(0)).Label("Reply"))
                    {
                        RichTextEditor(_rich, new SubMsg(5)).Id("rich").Label("Message").Height(80);
                    }

                    break;
            }

            if (toasts)
            {
                Toasts(_toasts, new SubMsg(0));
            }
        }
        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act != 5)
            {
                Open = message.Act == 1 ? message.Arg : 0;
            }
        }
    }

    public readonly record struct PaletteMsg(int Value);

    internal sealed class PaletteApp : App<PaletteMsg>
    {
        public float Top;
        public float CardHeight = 150;
        public ColorF? ScrimFill;
        public float ScrimBlur;

        protected override void Render()
        {
            // Under the dialog: black on the left half, white on the right.
            using (Row(id: 1).FillWidth().FillHeight())
            {
                Box(id: 1).FillHeight().Grow().Fill(new ColorF(0, 0, 0));
                Box(id: 2).FillHeight().Grow().Fill(new ColorF(1, 1, 1));
            }

            Container<PaletteMsg> dialog = Dialog(id: 2, label: "Palette").Width(360).Height(CardHeight).Pad(0);
            if (Top > 0)
            {
                dialog.DialogTop(Top);
            }

            if (ScrimFill is { } fill)
            {
                dialog.Scrim(fill, ScrimBlur);
            }

            using (dialog)
            {
                Text("Search", id: 1);
            }
        }

        protected override void Update(UiContext ui, PaletteMsg message)
        {
        }
    }

    // A dialog with nothing in it to focus left the focus where it was: on the page's button, which Enter and Space
    // pressed under the dialog.
    [Test]
    public async Task ADialogWithNothingToFocusTakesTheKeysFromThePage()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool open = false;
        int archived = 0;
        var app = new SceneApp(ui =>
        {
            ui.Button("Archive", Msg.Inner).Id(1);
            if (open)
            {
                using (ui.Dialog().Id(2).OnDismiss(Msg.Toggle).Label("Loading"))
                {
                    ui.Text("Loading, please wait.").Id(1);
                }
            }
        }, message =>
        {
            if (message == Msg.Toggle)
            {
                open = !open;
            }
            else if (message == Msg.Inner)
            {
                archived++;
            }
        });
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 500, Height = 400, Fonts = fonts, Render = false });
        host.Settle();
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Archive");

        open = true;
        app.Rerender();
        host.Settle();
        host.Key(Keys.Enter);
        host.Key(Keys.Space);
        host.Settle();
        await Assert.That(archived).IsEqualTo(0);

        // Closed, the focus is back on the button.
        host.Key(Keys.Escape);
        host.Settle();
        await Assert.That(open).IsFalse();
        await Assert.That(MenuBarHost.Focused(host)).IsEqualTo("Archive");
    }
}

// Files dragged in while a dialog that takes them is open go to it wherever they are let go of, on the scrim beside its
// card too, as a file manager's Add dialog takes them; a dialog that takes none leaves the scrim refusing them.
public class DialogFileDropTests
{
    private sealed class AddApp : App<SubMsg>
    {
        public bool TakesFiles = true;
        public int Drops;
        public readonly List<string> Files = [];

        protected override void Render()
        {
            using (Container<SubMsg> dialog = Dialog(id: 1, label: "Add files").OnDismiss(new SubMsg(0)))
            {
                if (TakesFiles)
                {
                    dialog.OnFileDrop(new SubMsg(3));
                }

                Text("Drop files here or choose them.").Id(1);
                Button("Add", new SubMsg(2), ButtonKind.Primary).Id(2).Default();
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 3 && Drag.Dropped)
            {
                Drops++;
                Files.AddRange(Drag.Files);
            }
        }
    }

    [Test]
    public async Task FilesLetGoOfBesideTheCardGoToTheDialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new AddApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });
        host.Settle();
        host.DropFiles(20, 20, "/tmp/notes.zip");
        host.Settle();
        await Assert.That(app.Drops).IsEqualTo(1);
        await Assert.That(string.Join("|", app.Files)).IsEqualTo("/tmp/notes.zip");

        RectF card = host.Find("Add files", Role.Dialog).Bounds;
        host.DropFiles(card.X + 30, card.Y + 30, "/tmp/web.zip");
        host.Settle();
        await Assert.That(app.Drops).IsEqualTo(2);

        app.TakesFiles = false;
        app.Invalidate();
        host.Settle();
        host.DropFiles(20, 20, "/tmp/other.zip");
        host.Settle();
        await Assert.That(app.Drops).IsEqualTo(2);
    }

    // A dialog made inside the page's drop zone, taking no files itself.
    private sealed class ZoneApp : App<SubMsg>
    {
        public bool Asking = true;
        public int Drops;

        protected override void Render()
        {
            using (Column().Id(1).FillWidth().FillHeight().OnFileDrop(new SubMsg(3)).Label("Attachments"))
            {
                Text("Drop attachments here").Id(1);
                if (Asking)
                {
                    using (Dialog(id: 2, label: "Sending"))
                    {
                        Button("Done", new SubMsg(4)).Id(1);
                    }
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
            if (message.Act == 3 && Drag.Dropped)
            {
                Drops++;
            }
            else if (message.Act == 4)
            {
                Asking = false;
            }
        }
    }

    // The drop target was the nearest one up from where files were let go of, past a dialog's edge, so files let go
    // of on a dialog's Done went to the page's drop zone the dialog was made in. Only what's in a dialog takes them.
    [Test]
    public async Task FilesLetGoOfInADialogDontReachTheDropZoneItsMadeIn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new ZoneApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 800, Height = 600, Fonts = fonts });
        host.Settle();
        RectF done = host.Find("Done", Role.Button).Bounds;
        host.DropFiles(done.X + (done.Width / 2), done.Y + (done.Height / 2), "/tmp/notes.zip");
        host.Settle();
        host.DropFiles(20, 20, "/tmp/web.zip");
        host.Settle();
        await Assert.That(app.Drops).IsEqualTo(0);

        host.Click("Done", Role.Button);
        host.Settle();
        host.DropFiles(20, 20, "/tmp/web.zip");
        host.Settle();
        await Assert.That(app.Drops).IsEqualTo(1);
    }

    // A dialog with no label of its own, its title a DialogTitle, and one over it that has no title.
    private sealed class TitledDialogApp : App<SubMsg>
    {
        public bool Second;

        protected override void Render()
        {
            using (Dialog(id: 1).OnDismiss(new SubMsg(0)))
            {
                DialogTitle("Extract files");
                Text("To the folder beside the archive.", id: 2);
                Button("Extract", new SubMsg(1), ButtonKind.Primary, id: 3).Default();
            }

            if (Second)
            {
                using (Dialog(id: 2).OnDismiss(new SubMsg(0)))
                {
                    Text("Working…", id: 1);
                    Button("Stop", new SubMsg(0), id: 2);
                }
            }
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }
    }

    [Test]
    public async Task ADialogWithNoLabelIsNamedByItsTitle()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new TitledDialogApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 400, Fonts = fonts });
        host.Settle();
        SemanticNode[] dialogs = [.. host.Semantics().Where(node => node.Role == Role.Dialog)];
        await Assert.That(dialogs.Length).IsEqualTo(1);
        await Assert.That(dialogs[0].Name).IsEqualTo("Extract files");

        // One over it, untitled, doesn't take the title of the one under it.
        app.Second = true;
        app.Invalidate();
        host.Settle();
        dialogs = [.. host.Semantics().Where(node => node.Role == Role.Dialog)];
        await Assert.That(dialogs.Length).IsEqualTo(2);
        await Assert.That(dialogs.Count(node => node.Name == "Extract files")).IsEqualTo(1);
    }
}
