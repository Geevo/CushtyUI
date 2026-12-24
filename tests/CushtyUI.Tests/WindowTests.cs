using CushtyUI.Hosting;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

public enum WAct : byte
{
    None,
    OpenSettings,
    OpenDialog,
    OpenFile,
    SaveAs,
    Count,
    Applied,
    Confirmed,
    FileAnswered,
    SaveAnswered,
}

public readonly record struct WMsg(WAct Act);

/// <summary>A main window that opens a settings window, a modal dialog and file dialogs.</summary>
internal sealed class MainWindowApp : App<WMsg>
{
    public int Clicks, Applied, Confirmed, Cancelled, Closes;
    public bool Dirty;
    public string[] Opened = [];
    public string? SavedTo;
    public AppWindow? Settings, DialogWindow;
    public SettingsWindowApp? SettingsApp;

    protected override void Render()
    {
        Root.Pad(8).Gap(4);
        Text("Open settings").Height(24).OnClick(new WMsg(WAct.OpenSettings));
        Text("Open dialog").Height(24).OnClick(new WMsg(WAct.OpenDialog));
        Text("Open file").Height(24).OnClick(new WMsg(WAct.OpenFile));
        Text("Save as").Height(24).OnClick(new WMsg(WAct.SaveAs));
        Text("Count").Height(24).OnClick(new WMsg(WAct.Count));
        Text($"Clicks {Clicks}").Height(24);
        Text($"Applied {Applied}").Height(24);
    }

    protected override void Update(UiContext ui, WMsg message)
    {
        switch (message.Act)
        {
            case WAct.OpenSettings:
                SettingsApp = new SettingsWindowApp(this);
                Settings = ui.OpenWindow(SettingsApp,
                    new WindowOptions { Title = "Settings", Width = 300, Height = 200 });
                break;
            case WAct.OpenDialog:
                DialogWindow = ui.OpenWindow(new ConfirmApp(this),
                    new WindowOptions { Title = "Confirm", Width = 240, Height = 120, Modal = true });
                break;
            case WAct.OpenFile:
                ShowFileDialog(ui, new FileDialog
                {
                    Kind = FileDialogKind.Open,
                    Title = "Open image",
                    AllowMany = true,
                    Location = "/photos",
                    Filters = [new FileFilter("Images", "png;jpg"), new FileFilter("All files", "*")],
                }, new WMsg(WAct.FileAnswered));
                break;
            case WAct.SaveAs:
                ShowFileDialog(ui, new FileDialog { Kind = FileDialogKind.Save, Title = "Save as" },
                    new WMsg(WAct.SaveAnswered));
                break;
            case WAct.Count:
                Clicks++;
                break;
            case WAct.Applied:
                Applied++;
                break;
            case WAct.Confirmed:
                Confirmed++;
                break;
            case WAct.FileAnswered:
                if (FileDialogAnswer.Cancelled)
                {
                    Cancelled++;
                }
                else
                {
                    Opened = FileDialogAnswer.Paths;
                }

                break;
            case WAct.SaveAnswered:
                SavedTo = FileDialogAnswer.Path;
                break;
        }
    }

    public override bool OnCloseRequested(UiContext ui, CloseReason reason)
    {
        Closes++;
        return !Dirty;
    }
}

public enum SetAct : byte { None, Apply, Toggle, About, Close }

public readonly record struct SetMsg(SetAct Act);

internal sealed class SettingsWindowApp(MainWindowApp main) : App<SetMsg>
{
    public bool On, Closed;
    public int Toggles;
    public AppWindow? About;
    public AboutApp? AboutApp;

    protected override void Render()
    {
        Root.Pad(8).Gap(4);
        Switch("Dark mode", On, new SetMsg(SetAct.Toggle));
        Text("Apply").Height(24).OnClick(new SetMsg(SetAct.Apply));
        Text("About").Height(24).OnClick(new SetMsg(SetAct.About));
        Text("Close").Height(24).OnClick(new SetMsg(SetAct.Close));
    }

    protected override void Update(UiContext ui, SetMsg message)
    {
        switch (message.Act)
        {
            case SetAct.Toggle:
                On = !On;
                Toggles++;
                break;
            case SetAct.Apply:
                main.Post(new WMsg(WAct.Applied));
                break; // the main window's app, delivered after this batch
            case SetAct.About:
                About = ui.OpenWindow(AboutApp = new AboutApp(), new WindowOptions { Title = "About" });
                break;
            case SetAct.Close:
                ui.CloseWindow();
                break;
        }
    }

    public override void OnClosed(UiContext ui) => Closed = true;
}

internal sealed class AboutApp : App<SetMsg>
{
    public bool Closed;
    protected override void Render() => Text("CushtyUI");
    protected override void Update(UiContext ui, SetMsg message) { }
    public override void OnClosed(UiContext ui) => Closed = true;
}

internal sealed class ConfirmApp(MainWindowApp main) : App<SetMsg>
{
    protected override void Render()
    {
        Root.Pad(8);
        Text("OK").Height(24).OnClick(new SetMsg(SetAct.Apply));
    }

    protected override void Update(UiContext ui, SetMsg message)
    {
        main.Post(new WMsg(WAct.Confirmed));
        ui.CloseWindow();
    }
}

// A main window that opens a window holding one button, named as asked; each press is counted by its name.
internal sealed class OneButtonMainApp : App<WMsg>
{
    public readonly Dictionary<string, int> Presses = [];

    protected override void Render()
    {
        Button("Open Preview", new WMsg(WAct.OpenSettings)).Id(1);
        Button("Open Discard", new WMsg(WAct.OpenDialog)).Id(2);
    }

    protected override void Update(UiContext ui, WMsg message)
    {
        string name = message.Act == WAct.OpenSettings ? "Preview" : "Discard";
        ui.OpenWindow(new OneButtonApp(this, name), new WindowOptions { Title = name, Width = 200, Height = 100 });
    }
}

internal sealed class OneButtonApp(OneButtonMainApp main, string name) : App<SetMsg>
{
    protected override void Render() => Button(name, new SetMsg(SetAct.Apply)).Id(1);

    protected override void Update(UiContext ui, SetMsg message) =>
        main.Presses[name] = main.Presses.GetValueOrDefault(name) + 1;
}

// One button in its window, Preview or Discard keyed differently, or none; it counts the presses of each.
internal sealed class SwapButtonApp : App<SetMsg>
{
    public readonly Dictionary<string, int> Presses = [];
    public string? Shown = "Preview";

    public void Show(string? name)
    {
        Shown = name;
        Invalidate();
    }

    protected override void Render()
    {
        Text("Buttons").Id(10);
        int key = Shown == "Preview" ? 1 : 2;
        if (Shown != null)
        {
            Button(Shown, new SetMsg(SetAct.Apply)).Id(key);
        }
    }

    protected override void Update(UiContext ui, SetMsg message)
    {
        if (Shown != null)
        {
            Presses[Shown] = Presses.GetValueOrDefault(Shown) + 1;
        }
    }
}

public class WindowTests
{
    // Each window had a clipboard of its own, so nothing copied in one could be pasted in another by a test.
    private sealed class PeerApp : App<SetMsg>
    {
        public PeerApp? Opened;
        public int Closes;

        protected override void Render() => Button("Open", new SetMsg(SetAct.About));

        protected override void Update(UiContext ui, SetMsg message) =>
            ui.OpenWindow(Opened = new PeerApp(), new WindowOptions { Title = "Second", Owned = false });

        public override void OnClosed(UiContext ui) => Closes++;
    }

    // Headless the app ended with its first window whatever the option said, taking the second with it.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheAppOutlivesItsFirstWindowWhenItQuitsWithItsLast(bool withLast)
    {
        var app = new PeerApp();
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Title = "First",
            Render = false,
            QuitWhenLastWindowCloses = withLast,
        });
        host.Click("Open");
        PeerApp second = app.Opened!;
        host.RequestClose();
        await Assert.That((app.Closes, second.Closes)).IsEqualTo((1, withLast ? 0 : 1));
        await Assert.That(host.QuitRequested).IsEqualTo(!withLast);
        if (withLast)
        {
            await Assert.That(Titles(host)).IsEqualTo("Second");
            host.Active.Click("Open"); // still answers, and opens one of its own
            await Assert.That(Titles(host)).IsEqualTo("Second,Second");
            host.Activate("Second").RequestClose();
            host.Active.RequestClose();
            await Assert.That(host.QuitRequested).IsTrue();
        }

        await Assert.That((app.Closes, second.Closes)).IsEqualTo((1, 1));
    }

    [Test]
    public async Task EveryWindowHasTheOneClipboard()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        (HeadlessHost host, _) = Make(fonts);
        using (host)
        {
            host.Click("Open settings");
            host.Settle();
            HeadlessHost settings = host.Activate("Settings");
            host.TextInput.SetClipboard("hello", "<b>hello</b>");
            await Assert.That(settings.TextInput.Clipboard).IsEqualTo("hello");
            await Assert.That(settings.TextInput.ClipboardHtml).IsEqualTo("<b>hello</b>");
            settings.TextInput.PrimarySelection = "there";
            await Assert.That(host.TextInput.PrimarySelection).IsEqualTo("there");
        }
    }

    internal static (HeadlessHost Host, MainWindowApp App) Make(FontLibrary fonts)
    {
        var app = new MainWindowApp();
        var host = new HeadlessHost(app,
            new HeadlessOptions { Title = "Main", Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        return (host, app);
    }

    private static string Titles(HeadlessHost host) => string.Join(",", host.Windows.Select(window => window.Title));

    [Test]
    public async Task AWindowRunsItsOwnAppAndTalksToTheMainOne()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            host.Click("Open settings");
            host.Settle();
            await Assert.That(Titles(host)).IsEqualTo("Main,Settings");
            HeadlessHost settings = host.Active;
            await Assert.That(settings.Title).IsEqualTo("Settings");
            await Assert.That(app.Settings!.IsOpen).IsTrue();
            await Assert.That(app.Settings.Ui!.Width).IsEqualTo(300f);
            // Each window has its own tree: the main one has no "Apply", the settings window no "Count".
            await Assert.That(host.Dump()).DoesNotContain("Apply");
            await Assert.That(settings.Dump()).DoesNotContain("Count");

            settings.Click("Dark mode", Role.Switch);
            settings.Settle();
            await Assert.That(app.SettingsApp!.On).IsTrue();
            settings.Click("Apply");
            settings.Settle();
            await Assert.That(app.Applied).IsEqualTo(1);
            await Assert.That(host.Find("Applied 1").Role).IsEqualTo(Role.Text); // the main window re-rendered

            // The main window still takes input while a non-modal window is open.
            host.Click("Count");
            host.Settle();
            await Assert.That(app.Clicks).IsEqualTo(1);

            settings.Click("Close");
            settings.Settle();
            await Assert.That(Titles(host)).IsEqualTo("Main");
            await Assert.That(app.Settings.IsOpen).IsFalse();
            await Assert.That(app.SettingsApp.Closed).IsTrue();
            await Assert.That(host.Active).IsEqualTo(host);
            await Assert.That(host.QuitRequested).IsFalse();
        }
    }

    // A window's elements reached a screen reader with ids holding its slot, one of 128, and a closed window's slot
    // went to a window opened later, at once or, going round, at the 128th: an id kept for Preview in a window since
    // closed was Discard's there, and activating it pressed Discard. An id is given once and never again.
    [Test]
    public async Task AScreenReadersIdFromAClosedWindowReachesNoOther()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new OneButtonMainApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Title = "Main", Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        host.Click("Open Preview", Role.Button);
        host.Settle();
        int preview = host.WindowSemantics().First(node => node.Name == "Preview" && node.Role == Role.Button).VisualId;
        host.Activate("Preview").RequestClose();
        host.Settle();

        // However many windows open and close after it, one at a time, its id reaches none of them.
        const int Windows = 300;
        int reached = 0;
        for (int window = 0; window < Windows; window++)
        {
            host.Click("Open Discard", Role.Button);
            host.Settle();
            int discard = host.WindowSemantics()
                .First(node => node.Name == "Discard" && node.Role == Role.Button).VisualId;
            if (discard == preview || host.WindowActions.Activate(preview))
            {
                reached++;
            }

            host.Settle();
            host.Activate("Discard").RequestClose();
            host.Settle();
        }

        await Assert.That(reached).IsEqualTo(0);
        await Assert.That(app.Presses.GetValueOrDefault("Discard")).IsEqualTo(0);
        host.Click("Open Discard", Role.Button);
        host.Settle();
        int last = host.WindowSemantics().First(node => node.Name == "Discard" && node.Role == Role.Button).VisualId;
        await Assert.That(host.WindowActions.Activate(last)).IsTrue();
        host.Settle();
        await Assert.That(app.Presses.GetValueOrDefault("Discard")).IsEqualTo(1);
    }

    // A screen reader's id for an element was its visual id, which the tree gives another element once it's gone, so
    // an id kept for Preview, gone in one render, was Discard's when it came in a later one, keyed differently, and
    // activating it pressed Discard. An id is given to one element, and turned down once it's gone.
    [Test]
    public async Task AScreenReadersIdForAGoneElementReachesNoOther()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SwapButtonApp();
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Title = "Main", Width = 400, Height = 300, Fonts = fonts, Render = false });
        host.Settle();
        int previewHere = host.Find("Preview", Role.Button).VisualId;
        int preview = host.WindowSemantics().First(node => node.Name == "Preview" && node.Role == Role.Button).VisualId;
        app.Show(null);
        host.Settle();
        host.WindowSemantics();
        app.Show("Discard");
        host.Settle();
        await Assert.That(host.Find("Discard", Role.Button).VisualId).IsEqualTo(previewHere); // the tree used it again
        int discard = host.WindowSemantics().First(node => node.Name == "Discard" && node.Role == Role.Button).VisualId;
        await Assert.That(discard).IsNotEqualTo(preview);
        await Assert.That(host.WindowActions.Activate(preview)).IsFalse();
        host.Settle();
        await Assert.That(app.Presses.GetValueOrDefault("Discard")).IsEqualTo(0);
        await Assert.That(host.WindowActions.Activate(discard)).IsTrue();
        host.Settle();
        await Assert.That(app.Presses.GetValueOrDefault("Discard")).IsEqualTo(1);
    }

    [Test]
    public async Task AModalDialogBlocksItsOwnerUntilItCloses()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            SemanticNode count = host.Find("Count");
            host.Click("Open dialog");
            host.Settle();
            HeadlessHost dialog = host.Active;
            await Assert.That(dialog.Title).IsEqualTo("Confirm");
            await Assert.That(host.Ui.Blocked).IsTrue();
            await Assert.That(app.DialogWindow!.Parent).IsEqualTo(host.Window);

            // Pointer, keys and assistive actions on the owner do nothing; a click raises the dialog.
            host.Activate("Main");
            host.Click(count.Bounds.X + 4, count.Bounds.Y + 4);
            host.Key(Keys.Tab);
            host.Settle();
            await Assert.That(app.Clicks).IsEqualTo(0);
            await Assert.That(host.Active).IsEqualTo(dialog);
            await Assert.That(((ISemanticActions)app).Activate(count.VisualId)).IsFalse();
            await Assert.That(host.Find("Count").Is(SemanticState.Hovered)).IsFalse();
            // Its close button raises the dialog too.
            host.RequestClose();
            await Assert.That(app.Closes).IsEqualTo(0);
            await Assert.That(host.QuitRequested).IsFalse();

            dialog.Click("OK");
            dialog.Settle();
            await Assert.That(app.Confirmed).IsEqualTo(1);
            await Assert.That(Titles(host)).IsEqualTo("Main");
            await Assert.That(host.Ui.Blocked).IsFalse();
            await Assert.That(host.Active).IsEqualTo(host);
            host.Click("Count");
            host.Settle();
            await Assert.That(app.Clicks).IsEqualTo(1);
        }
    }

    [Test]
    public async Task ClosingAWindowClosesItsChildrenAndTheMainWindowMayRefuse()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            host.Click("Open settings");
            host.Settle();
            host.Active.Click("About");
            host.Active.Settle();
            await Assert.That(Titles(host)).IsEqualTo("Main,Settings,About");
            await Assert.That(host.Active.Title).IsEqualTo("About");
            await Assert.That(app.SettingsApp!.About!.Parent).IsEqualTo(app.Settings);

            // The settings window's close button: it and its About window go.
            host.Activate("Settings").RequestClose();
            host.Settle();
            await Assert.That(Titles(host)).IsEqualTo("Main");
            await Assert.That(app.SettingsApp.Closed).IsTrue();
            await Assert.That(app.SettingsApp.AboutApp!.Closed).IsTrue();
            await Assert.That(app.SettingsApp.About.IsOpen).IsFalse();

            // The main window asks the app; unsaved changes keep it open.
            app.Dirty = true;
            host.RequestClose();
            await Assert.That(app.Closes).IsEqualTo(1);
            await Assert.That(host.QuitRequested).IsFalse();
            app.Dirty = false;
            host.RequestClose();
            await Assert.That(host.QuitRequested).IsTrue();
        }
    }

    [Test]
    public async Task FileDialogAnswersComeBackAsMessages()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            host.Click("Open file");
            host.Settle();
            await Assert.That(host.FileDialogs.Count).IsEqualTo(1);
            FileDialog shown = host.FileDialogs.Pending[0];
            await Assert.That(shown.Title).IsEqualTo("Open image");
            await Assert.That(shown.Filters.Length).IsEqualTo(2);
            host.AnswerFileDialog("/tmp/a.png", "/tmp/b.jpg");
            await Assert.That(string.Join(",", app.Opened)).IsEqualTo("/tmp/a.png,/tmp/b.jpg");

            host.Click("Open file");
            host.Settle();
            host.CancelFileDialog();
            await Assert.That(app.Cancelled).IsEqualTo(1);

            host.Click("Save as");
            host.Settle();
            await Assert.That(() => host.FileDialogs.Answer("/tmp/x", "/tmp/y")).Throws<ArgumentException>();
            host.Click("Save as");
            host.Settle();
            host.AnswerFileDialog("/tmp/out.txt");
            await Assert.That(app.SavedTo).IsEqualTo("/tmp/out.txt");
            await Assert.That(host.FileDialogs.Count).IsEqualTo(0);
        }
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task UsingASecondWindowAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var (host, app) = Make(fonts);
        using (host)
        {
            host.Click("Open settings");
            host.Settle();
            HeadlessHost settings = host.Active;
            // Positions found once: finding by name builds the semantic tree, which allocates.
            RectF toggle = settings.Find("Dark mode", Role.Switch).Bounds;
            RectF apply = settings.Find("Apply").Bounds;
            RectF count = host.Find("Count").Bounds;
            void Round()
            {
                settings.Click(toggle.X + 4, toggle.Y + 4);
                settings.Click(apply.X + 4, apply.Y + 4);
                host.Click(count.X + 4, count.Y + 4);
                host.Settle();
            }

            for (int i = 0; i < 20; i++)
            {
                Round();
            }

            // Counted again from 0, so the rounds measured show the texts just shown: the cache of short texts grows
            // with new ones, up to its limit.
            app.Clicks = 0;
            app.Applied = 0;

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

            await Assert.That(app.SettingsApp!.Toggles).IsEqualTo(40);
            await Assert.That(app.Applied).IsEqualTo(20);
            await Assert.That(app.Clicks).IsEqualTo(20);
            await Allocations.AssertNone(bytes);
        }
    }

    /// <summary>
    /// Each window is a frame of the one application on the AT-SPI bus: a screen reader sees the settings window and
    /// the dialog appear and go, drives controls in either, and gets nothing done in a window a dialog blocks.
    /// </summary>
    [Test, NotInParallel("atspi")]
    public async Task EachWindowIsAFrameOnTheAccessibilityBus()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        var app = new MainWindowApp();
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Title = "Main",
            Width = 400,
            Height = 300,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "windows");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(app.SettingsApp!.On).IsTrue();
        await Assert.That(app.Applied).IsEqualTo(1);
        await Assert.That(app.Confirmed).IsEqualTo(1);
        await Assert.That(app.Clicks).IsEqualTo(1);
        await Assert.That(log).Contains(
            "event object:children-changed:add 1 'CushtyUI headless'\n"
            + "event object:state-changed:checked 1 'Dark mode'\n"
            + "event object:children-changed:add 2 'CushtyUI headless'\n"
            + "event object:children-changed:remove 2 'CushtyUI headless'");
    }
}
