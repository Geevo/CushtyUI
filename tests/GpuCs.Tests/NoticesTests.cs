using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

public readonly record struct NoticeMsg(int Kind, int Arg = 0);

// Notices and disclosure: banners, an expander, an accordion and toasts.
internal sealed class NoticesApp : ComponentApp<NoticeMsg>
{
    public const int Width = 640, Height = 600;
    public const int Toggle = 1, Section = 2, BannerClosed = 3, Restart = 4, ShowToast = 5, ToastChanged = 6, Proxy = 7,
        Done = 8;
    public bool Advanced;
    public bool Asking;
    public bool UseProxy;
    public int OpenSection = 0;
    public bool BannerShown = true;
    public bool BannerAction { get; init; } = true;
    public bool ErrorShown = true;
    public readonly TextEditor Host = new();
    public ToastState Notices { get; init; } = new();
    public PinPosition? ToastPin { get; init; }
    public readonly int[] Counts = new int[16];
    public readonly List<(ToastEvent, int)> ToastEvents = [];

    public void Rerender() => Invalidate();

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(24);
        using (Column().Id(1).Gap(12).FillWidth())
        {
            if (BannerShown)
            {
                const string Text = "A new version is ready to install.";
                var close = new NoticeMsg(BannerClosed);
                if (BannerAction)
                {
                    using (BannerWithContent(NoticeKind.Info, Text, close, id: 1))
                    {
                        Button("Restart", new NoticeMsg(Restart)).Id(1).PadX(10).PadY(5);
                    }
                }
                else
                {
                    Banner(NoticeKind.Info, Text, close, id: 1);
                }
            }

            if (ErrorShown)
            {
                Banner(NoticeKind.Error, "Couldn't reach the server.").Id(2);
            }

            using (Expander("Advanced", Advanced, new NoticeMsg(Toggle)).Id(3))
            {
                Checkbox("Use a proxy", UseProxy, new NoticeMsg(Proxy)).Id(1);
                TextField(Host, "Proxy host").Id(2).Width(240).Label("Proxy host");
            }

            using (Accordion().Id(4).Animate(Colors.Spring))
            {
                using (Expander("General", OpenSection == 1, new NoticeMsg(Section, 1)).Id(1))
                {
                    Text("Start at login, language and updates.").Id(1).Wrap();
                }

                using (Expander("Privacy", OpenSection == 2, new NoticeMsg(Section, 2)).Id(2))
                {
                    Text("What is shared, and with whom.").Id(1).Wrap();
                }

                using (Expander("About", OpenSection == 3, new NoticeMsg(Section, 3)).Id(3))
                {
                    Text("Version 23.").Id(1);
                }
            }

            Button("Show toast", new NoticeMsg(ShowToast)).Id(5);
        }

        Element<NoticeMsg> toasts = Toasts(Notices, new NoticeMsg(ToastChanged)).Id(9);
        if (ToastPin is { } pin)
        {
            toasts.Pin(pin);
        }

        if (Asking)
        {
            using (Dialog(id: 10, label: "Sending"))
            {
                Button("Done", new NoticeMsg(Done)).Id(1);
            }
        }
    }

    protected override void Update(UiContext ctx, NoticeMsg msg)
    {
        Counts[msg.Kind]++;
        switch (msg.Kind)
        {
            case Toggle:
                Advanced = !Advanced;
                break;
            case Section:
                OpenSection = OpenSection == msg.Arg ? 0 : msg.Arg;
                break;
            case BannerClosed:
                BannerShown = false;
                break;
            case Proxy:
                UseProxy = !UseProxy;
                break;
            case ShowToast:
                Notices.Show("Message sent.", NoticeKind.Success, "Undo");
                break;
            case ToastChanged:
                ToastEvents.Add((Notices.Event, Notices.Target));
                break;
        }
    }
}

// An expander keyed by name, which a button focuses.
internal sealed class KeyedExpanderApp : ComponentApp<NoticeMsg>
{
    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(24);
        Button("Go to advanced", new NoticeMsg(1)).Id("go");
        using (Expander("Advanced", false, new NoticeMsg(2)).Id("advanced"))
        {
            Text("Proxy settings.").Id(1);
        }
    }

    protected override void Update(UiContext ctx, NoticeMsg msg)
    {
        if (msg.Kind == 1)
        {
            Focus("advanced");
        }
    }
}

public class NoticesTests
{
    private static HeadlessHost Open(NoticesApp app, FontLibrary fonts, float scale = 1) =>
        new(app,
            new HeadlessOptions { Width = NoticesApp.Width, Height = NoticesApp.Height, Scale = scale, Fonts = fonts });

    private static void Press(HeadlessHost host, SemanticNode node) =>
        host.Click(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);

    private static int FramesOver(HeadlessHost host, double seconds)
    {
        int before = host.FramesRendered;
        host.Advance(seconds);
        return host.FramesRendered - before;
    }

    private static bool Has(HeadlessHost host, string name, Role role)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == role && node.Name == name)
            {
                return true;
            }
        }

        return false;
    }

    [Test]
    public async Task AnExpanderSpringsOpenAndShutAndItsShutBodyIsInert()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode header = host.Find("Advanced", Role.Button);
        await Assert.That(header.Is(SemanticState.Expandable)).IsTrue();
        await Assert.That(header.Is(SemanticState.Expanded)).IsFalse();
        // Shut: the body's controls are not in the tree and Tab skips them.
        await Assert.That(Has(host, "Proxy host", Role.TextField)).IsFalse();
        await Assert.That(Has(host, "Use a proxy", Role.Checkbox)).IsFalse();
        float generalY = host.Find("General", Role.Button).Bounds.Y;

        // A click opens it: the header reads expanded, the body's controls appear, and what follows slides down
        // (only once the spring has moved it, not at once).
        Press(host, header);
        host.Advance(0.05);
        float midway = host.Find("General", Role.Button).Bounds.Y;
        host.Settle();
        await Assert.That(app.Advanced).IsTrue();
        await Assert.That(host.Find("Advanced", Role.Button).Is(SemanticState.Expanded)).IsTrue();
        await Assert.That(Has(host, "Proxy host", Role.TextField)).IsTrue();
        float openY = host.Find("General", Role.Button).Bounds.Y;
        await Assert.That(openY).IsGreaterThan(generalY + 60);
        await Assert.That(midway).IsGreaterThan(generalY).And.IsLessThan(openY);

        // The keyboard: Tab reaches the header, then the checkbox inside; Space on the header shuts it.
        host.Focus("Advanced", Role.Button);
        host.Key(Keys.Tab);
        await Assert.That(host.Find("Use a proxy", Role.Checkbox).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Space);
        await Assert.That(app.UseProxy).IsTrue();
        host.TypeInto("Proxy host", "proxy.lan");
        host.Focus("Advanced", Role.Button);
        host.Key(Keys.Space);
        host.Settle();
        await Assert.That(app.Advanced).IsFalse();
        await Assert.That(host.Find("General", Role.Button).Bounds.Y).IsEqualTo(generalY);
        await Assert.That(Has(host, "Proxy host", Role.TextField)).IsFalse();
        // Tab from the header goes past the shut body, to the accordion; the field kept its text.
        host.Key(Keys.Tab);
        await Assert.That(host.Find("General", Role.Button).Is(SemanticState.Focused)).IsTrue();
        await Assert.That(app.Host.Text.ToString()).IsEqualTo("proxy.lan");
        // A click where the shut body was lands on what slid up, never on the hidden checkbox.
        Press(host, host.Find("General", Role.Button));
        host.Settle();
        await Assert.That(app.UseProxy).IsTrue();
        await Assert.That(app.OpenSection).IsEqualTo(1);
    }

    [Test]
    public async Task AnAccordionKeepsOneSectionOpen()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        Press(host, host.Find("General", Role.Button));
        host.Settle();
        await Assert.That(Has(host, "Start at login, language and updates.", Role.Text)).IsTrue();
        float privacyY = host.Find("Privacy", Role.Button).Bounds.Y;
        host.Focus("Privacy", Role.Button);
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.OpenSection).IsEqualTo(2);
        await Assert.That(Has(host, "Start at login, language and updates.", Role.Text)).IsFalse();
        await Assert.That(Has(host, "What is shared, and with whom.", Role.Text)).IsTrue();
        await Assert.That(host.Find("General", Role.Button).Is(SemanticState.Expanded)).IsFalse();
        await Assert.That(host.Find("Privacy", Role.Button).Is(SemanticState.Expanded)).IsTrue();
        // General shut: Privacy moved up.
        await Assert.That(host.Find("Privacy", Role.Button).Bounds.Y).IsLessThan(privacyY);
        // Idle with a section open is zero frames.
        await Assert.That(FramesOver(host, 2)).IsEqualTo(0);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task BannersReadAsAStatusOrAnAlertWithTheirButtons(bool action)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp { BannerAction = action };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        SemanticNode info = host.Find("A new version is ready to install.", Role.Status);
        SemanticNode error = host.Find("Couldn't reach the server.", Role.Alert);
        await Assert.That(error.Bounds.Y).IsGreaterThan(info.Bounds.Bottom);
        SemanticNode dismiss = host.Find("Dismiss", Role.Button);
        await Assert.That(dismiss.Bounds.Right).IsLessThanOrEqualTo(info.Bounds.Right);
        if (action)
        {
            // The app's action comes before the close button in layout and keyboard order.
            SemanticNode restart = host.Find("Restart", Role.Button);
            await Assert.That(restart.Bounds.Right).IsLessThanOrEqualTo(dismiss.Bounds.X);
            host.Focus("Restart", Role.Button);
            host.Key(Keys.Tab);
            await Assert.That(host.Find("Dismiss", Role.Button).Is(SemanticState.Focused)).IsTrue();
            host.Key(Keys.Enter);
        }
        else
        {
            host.Click("Dismiss", Role.Button);
        }

        host.Settle();
        await Assert.That(app.BannerShown).IsFalse();
        await Assert.That(Has(host, "A new version is ready to install.", Role.Status)).IsFalse();
        Press(host, host.Find("Show toast", Role.Button));
        await Assert.That(app.Counts[NoticesApp.Restart]).IsEqualTo(0);
    }

    [Test]
    public async Task AToastTimesOutButNotWhileHoveredOrFocused()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Show toast", Role.Button);
        host.Key(Keys.Enter);
        host.Settle();
        SemanticNode toast = host.Find("Message sent.", Role.Notification);
        await Assert.That(toast.Is(SemanticState.Focused)).IsFalse();
        await Assert.That(host.Find("Show toast", Role.Button).Is(SemanticState.Focused)).IsTrue(); // the focus stays
        await Assert.That(toast.Bounds.Right).IsEqualTo(NoticesApp.Width - 16f);
        await Assert.That(toast.Bounds.Bottom).IsEqualTo(NoticesApp.Height - 16f);
        // Idle while it shows is zero frames: its timeout is a timer.
        await Assert.That(FramesOver(host, 2)).IsEqualTo(0);
        host.Advance(3.2);
        host.Settle();
        await Assert.That(Has(host, "Message sent.", Role.Notification)).IsFalse();
        await Assert.That(app.ToastEvents.Count).IsEqualTo(1);
        await Assert.That(app.ToastEvents[0].Item1).IsEqualTo(ToastEvent.TimedOut);
        await Assert.That(app.Notices.Count).IsEqualTo(0);

        // Hovered, its time stops; after the pointer leaves it gets at least a second more.
        host.Key(Keys.Enter);
        host.Settle();
        toast = host.Find("Message sent.", Role.Notification);
        host.PointerMove(toast.Bounds.X + 40, toast.Bounds.Y + toast.Bounds.Height / 2);
        host.Advance(8);
        await Assert.That(Has(host, "Message sent.", Role.Notification)).IsTrue();
        host.PointerMove(4, 4);
        host.Advance(0.5);
        await Assert.That(Has(host, "Message sent.", Role.Notification)).IsTrue();
        host.Advance(5);
        host.Settle();
        await Assert.That(Has(host, "Message sent.", Role.Notification)).IsFalse();

        // Focused (F6 takes the focus to it), likewise; F6 again goes back.
        host.Focus("Show toast", Role.Button);
        host.Key(Keys.Enter);
        host.Settle();
        host.Key(Keys.F6);
        await Assert.That(host.Find("Undo", Role.Button).Is(SemanticState.Focused)).IsTrue();
        host.Advance(8);
        await Assert.That(Has(host, "Message sent.", Role.Notification)).IsTrue();
        host.Key(Keys.F6);
        await Assert.That(host.Find("Show toast", Role.Button).Is(SemanticState.Focused)).IsTrue();
        host.Advance(6);
        host.Settle();
        await Assert.That(Has(host, "Message sent.", Role.Notification)).IsFalse();
    }

    // An editor showing its errors as toasts, and at the bottom right they covered its status bar: pinned to the top right
    // under its title bar and toolbar, the stack grows down from there, the newest last, F6 reaching it and the oldest
    // going out of view past three as at the bottom.
    [Test]
    public async Task AToastStackPinnedToTheTopRightGrowsDownUnderItsInset()
    {
        const float Inset = 96;
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp { ToastPin = new PinPosition(Align.End, Align.Start, 0, Inset) };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        host.Focus("Show toast", Role.Button);
        host.Key(Keys.Enter);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();
        List<SemanticNode> shown = Notifications(host);
        await Assert.That(shown.Count).IsEqualTo(2);
        await Assert.That(shown[0].Bounds.Y).IsEqualTo(Inset + 16f);
        await Assert.That(shown[0].Bounds.Right).IsEqualTo(NoticesApp.Width - 16f);
        await Assert.That(shown[1].Bounds.Y).IsGreaterThan(shown[0].Bounds.Bottom);

        host.Key(Keys.F6);
        SemanticNode? focused = null;
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Is(SemanticState.Focused))
            {
                focused = node;
            }
        }

        await Assert.That(focused?.Name).IsEqualTo("Undo");
        await Assert.That(focused!.Bounds.Y).IsGreaterThan(shown[1].Bounds.Y); // the newest's
        host.Key(Keys.F6);

        host.Key(Keys.Enter);
        host.Settle();
        host.Key(Keys.Enter);
        host.Settle();
        shown = Notifications(host);
        await Assert.That(shown.Count).IsEqualTo(3);
        await Assert.That(shown[0].Bounds.Y).IsEqualTo(Inset + 16f);
        await Assert.That(shown[2].Bounds.Bottom).IsLessThan(NoticesApp.Height - 16f);
    }

    private static List<SemanticNode> Notifications(HeadlessHost host)
    {
        List<SemanticNode> found = [];
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == Role.Notification)
            {
                found.Add(node);
            }
        }

        return found;
    }

    // F6 took the focus from a dialog's Done to a toast's Undo under it, and Enter ran Undo with the dialog open.
    [Test]
    public async Task F6DoesntTakeTheFocusOutOfADialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp { Asking = true };
        using HeadlessHost host = Open(app, fonts);
        app.Notices.Show("Message sent.", NoticeKind.Success, "Undo", timeout: 0);
        app.Rerender();
        host.Settle();
        await Assert.That(host.Find("Done", Role.Button).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.F6);
        host.Settle();
        await Assert.That(host.Find("Done", Role.Button).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.Counts[NoticesApp.Done]).IsEqualTo(1);
        await Assert.That(app.ToastEvents.Count).IsEqualTo(0);

        // With the dialog gone, F6 goes to the toast again.
        app.Asking = false;
        app.Rerender();
        host.Settle();
        host.Key(Keys.F6);
        await Assert.That(host.Find("Undo", Role.Button).Is(SemanticState.Focused)).IsTrue();
    }

    // A toast put out of view by a newer one went on timing out where it waited, so it never came back.
    [Test]
    public async Task AToastPutOutOfViewKeepsTheTimeItHadLeft()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp { Notices = new ToastState(maxVisible: 1) };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        int draft = app.Notices.Show("Draft saved.", timeout: 6);
        app.Rerender();
        host.Settle();
        host.Advance(2);
        int upload = app.Notices.Show("Uploading.", timeout: 0);
        app.Rerender();
        host.Settle();
        await Assert.That(Has(host, "Draft saved.", Role.Notification)).IsFalse();
        host.Advance(10);
        host.Settle();
        await Assert.That(app.Notices.Contains(draft)).IsTrue();
        await Assert.That(app.ToastEvents.Count).IsEqualTo(0);

        // Back in view, it has the time it had left: its 6 s less the 2 s and the settling.
        app.Notices.Dismiss(upload);
        app.Rerender();
        host.Settle();
        await Assert.That(Has(host, "Draft saved.", Role.Notification)).IsTrue();
        host.Advance(2);
        host.Settle();
        await Assert.That(Has(host, "Draft saved.", Role.Notification)).IsTrue();
        host.Advance(2.5);
        host.Settle();
        await Assert.That(Has(host, "Draft saved.", Role.Notification)).IsFalse();
        await Assert.That(app.ToastEvents.Count).IsEqualTo(1);
        await Assert.That(app.ToastEvents[0]).IsEqualTo((ToastEvent.TimedOut, draft));
    }

    // Two toasts timing out at once both left, but the app heard of the first only.
    [Test]
    public async Task ToastsTimingOutTogetherAreEachReported()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        int first = app.Notices.Show("Draft saved.", timeout: 4);
        int second = app.Notices.Show("Message sent.", timeout: 4);
        app.Rerender();
        host.Settle();
        host.Advance(4.5);
        host.Settle();
        await Assert.That(app.Notices.Count).IsEqualTo(0);
        await Assert.That(app.ToastEvents.Count).IsEqualTo(2);
        await Assert.That(app.ToastEvents[0]).IsEqualTo((ToastEvent.TimedOut, first));
        await Assert.That(app.ToastEvents[1]).IsEqualTo((ToastEvent.TimedOut, second));
    }

    [Test]
    public async Task AToastsActionAndCloseTellTheApp()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp { BannerShown = false };
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        int first = app.Notices.Show("Draft saved.");
        int second = app.Notices.Show("Message sent.", NoticeKind.Success, "Undo");
        app.Rerender();
        host.Settle();
        // Newest at the bottom, the older one above it.
        SemanticNode older = host.Find("Draft saved.", Role.Notification);
        SemanticNode newer = host.Find("Message sent.", Role.Notification);
        await Assert.That(older.Bounds.Bottom).IsLessThan(newer.Bounds.Y);
        Press(host, host.Find("Undo", Role.Button));
        host.Settle();
        await Assert.That(app.ToastEvents[^1]).IsEqualTo((ToastEvent.Action, second));
        await Assert.That(Has(host, "Message sent.", Role.Notification)).IsFalse();
        // The older one slid down into the corner.
        await Assert.That(host.Find("Draft saved.", Role.Notification).Bounds.Bottom)
            .IsEqualTo(NoticesApp.Height - 16f);
        host.Key(Keys.F6);
        // The older toast's close.
        await Assert.That(host.Find("Dismiss", Role.Button).Is(SemanticState.Focused)).IsTrue();
        host.Key(Keys.Enter);
        host.Settle();
        await Assert.That(app.ToastEvents[^1]).IsEqualTo((ToastEvent.Closed, first));
        host.Advance(0.5); // it is gone once it has shrunk away
        await Assert.That(app.Notices.Count).IsEqualTo(0);
    }

    [Test]
    public async Task AnErrorToastStaysAndOnlyTheNewestFewShow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp();
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        app.Notices.Show("Upload failed.", NoticeKind.Error);
        app.Rerender();
        host.Settle();
        await Assert.That(host.Find("Upload failed.", Role.Alert).Is(SemanticState.Focused)).IsFalse();
        host.Advance(30);
        await Assert.That(Has(host, "Upload failed.", Role.Alert)).IsTrue();
        for (int i = 0; i < 4; i++)
        {
            app.Notices.Show($"Note {i}");
        }

        app.Rerender();
        host.Settle();
        // Three show (the newest); the error waits above them, its place kept.
        await Assert.That(Has(host, "Upload failed.", Role.Alert)).IsFalse();
        await Assert.That(Has(host, "Note 0", Role.Notification)).IsFalse();
        await Assert.That(Has(host, "Note 3", Role.Notification)).IsTrue();
        await Assert.That(Has(host, "Note 1", Role.Notification)).IsTrue();
        // The waiting ones' time hasn't run: as the newer ones go they show for their full time.
        host.Advance(5.5);
        host.Settle();
        await Assert.That(Has(host, "Note 0", Role.Notification)).IsTrue();
        await Assert.That(Has(host, "Upload failed.", Role.Alert)).IsTrue();
        host.Advance(5.5);
        host.Settle();
        await Assert.That(Has(host, "Upload failed.", Role.Alert)).IsTrue();
        await Assert.That(app.Notices.Count).IsEqualTo(1);
    }

    [Test]
    [Arguments(false, 1f)]
    [Arguments(true, 1f)]
    [Arguments(false, 2f)]
    [Arguments(true, 2f)]
    public async Task NoticesAndSectionsMatchTheirGolden(bool dark, float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp { Theme = dark ? Theme.Dark : Theme.Light, Advanced = true, OpenSection = 2 };
        app.Notices.Show("Draft saved.", NoticeKind.Info);
        app.Notices.Show("Message sent.", NoticeKind.Success, "Undo");
        using HeadlessHost host = Open(app, fonts, scale);
        host.Settle();
        host.PointerMove(4, NoticesApp.Height - 4);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, $"notices-{(dark ? "dark" : "light")}@{scale:0}x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test, NotInParallel("atspi")]
    public async Task ScreenReadersSeeBannersAnExpanderAndHearAToast()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("AT-SPI is Linux only");
        }

        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new NoticesApp(), new HeadlessOptions
        {
            Width = NoticesApp.Width,
            Height = NoticesApp.Height,
            Fonts = fonts,
            Render = false,
            Accessibility = true,
        });
        var (code, log) = AccessibilityTests.RunAtSpi(host, "notices");
        await Assert.That(code).IsEqualTo(0).Because(log);
        await Assert.That(log).Contains("OK");
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task ToastsAndExpandersAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new NoticesApp();
        app.ToastEvents.Capacity = 4096;
        using HeadlessHost host = Open(app, fonts);
        host.Settle();
        // Places found once: finding reads the whole tree.
        SemanticNode advanced = host.Find("Advanced", Role.Button), section = host.Find("General", Role.Button);
        SemanticNode show = host.Find("Show toast", Role.Button);
        Press(host, show);
        host.Settle();
        SemanticNode undo = host.Find("Undo", Role.Button);
        Press(host, undo);
        host.Settle();
        void Round()
        {
            Press(host, advanced);
            host.Settle();
            Press(host, advanced);
            host.Settle();
            Press(host, section);
            host.Settle();
            Press(host, section);
            host.Settle();
            Press(host, show);  // times out
            host.Settle();
            host.Advance(6);
            host.Settle();
            Press(host, show);  // undone
            host.Settle();
            Press(host, undo);
            host.Settle();
            Press(host, show);  // F6 to it, and its action from the keyboard
            host.Settle();
            host.Key(Keys.F6);
            host.Key(Keys.Enter);
            host.Settle();
            host.Advance(6);
            host.Settle();
        }

        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++)
        {
            Round();
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(app.Notices.Count).IsEqualTo(0);
        await Assert.That(app.Advanced).IsFalse();
        await Assert.That(app.ToastEvents.Count).IsGreaterThanOrEqualTo(60);
        await Allocations.AssertNone(bytes);
    }

    // An id on an expander names the whole control; Focus by that id goes on to its header, the part that takes it.
    [Test]
    public async Task FocusFindsAnExpanderByItsKey()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new KeyedExpanderApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click("Go to advanced", Role.Button);
        host.Settle();
        await Assert.That(string.Join("\n", host.TakeNotes())).IsEqualTo("");
        await Assert.That(host.Find("Advanced", Role.Button).Is(SemanticState.Focused)).IsTrue();
    }
}

// A banner of the page's own words: a bold title before the reason, then an action, as a failure banner reads.
internal sealed class OwnWordsBannerApp : ComponentApp<NoticeMsg>
{
    public int Closed;
    public bool Dismissible { get; init; } = true;
    public bool PageOnClose { get; init; }
    public int PageClosed;

    protected override void Render()
    {
        Root.Fill(Colors.Background).Pad(24);
        NoticeMsg? close = Dismissible ? new NoticeMsg(NoticesApp.BannerClosed) : null;
        Container<NoticeMsg> banner = BannerWithContent(NoticeKind.Error, close: close, id: 1);
        if (PageOnClose)
        {
            banner.OnClose((_, _) => PageClosed++);
        }

        using (banner)
        {
            using (Paragraph(id: 1))
            {
                Span("Couldn't open notes.zip.", id: 1).Bold();
                Span(" It could not be read as an archive.", id: 2);
            }

            Button("Retry", new NoticeMsg(NoticesApp.Restart), id: 2);
        }
    }

    protected override void Update(UiContext ui, NoticeMsg message)
    {
        if (message.Kind == NoticesApp.BannerClosed)
        {
            Closed++;
        }
    }
}

public class OwnWordsBannerTests
{
    [Test]
    [Arguments(true, false)]
    [Arguments(false, false)]
    [Arguments(true, true)] // the page's own OnClose doesn't take the close button's place
    public async Task ABannerOfThePagesOwnWordsIsNamedByThemAndTakesItsRoom(bool dismissible, bool pageOnClose)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new OwnWordsBannerApp { Dismissible = dismissible, PageOnClose = pageOnClose };
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 300, Fonts = fonts });
        host.Settle();
        const string Words = "Couldn't open notes.zip. It could not be read as an archive.";
        SemanticNode banner = host.Find(Words, Role.Alert);
        RectF retry = host.Find("Retry", Role.Button).Bounds;
        await Assert.That(banner.Name).IsEqualTo(Words);
        // The words take the space left over by the buttons.
        await Assert.That(retry.X).IsGreaterThan(banner.Bounds.X + (banner.Bounds.Width / 2));
        await Assert.That(host.Check()).IsEmpty();

        if (!dismissible)
        {
            await Assert.That(Semantics.FindAll(host.Semantics(), "Dismiss", Role.Button)).IsEmpty();
            return;
        }

        RectF dismiss = host.Find("Dismiss", Role.Button).Bounds;
        await Assert.That(dismiss.X).IsGreaterThan(retry.Right);
        await Assert.That(banner.Bounds.Right - dismiss.Right).IsLessThan(12);
        await Assert.That(app.PageClosed > 0).IsEqualTo(pageOnClose);
        host.Click("Dismiss", Role.Button);
        host.Settle();
        await Assert.That(app.Closed).IsEqualTo(1);
    }
}
