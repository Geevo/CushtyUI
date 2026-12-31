using CushtyUI.Hosting;
using CushtyUI.Hosting.Tray;
using CushtyUI.Imaging;
using CushtyUI.Platform;

namespace CushtyUI.Tests;

// An icon in the system's tray, described on the page: what the desktop is told of it and when, what a click and an
// item of its menu do, and that nothing of it is in the window. Runs anywhere: the desktop here is a list.
public sealed class TrayIconTests
{
    private static HeadlessHost Open(TrayApp app, SystemTray? tray = null, bool visible = true) =>
        new(app, new HeadlessOptions
        {
            Window = new WindowOptions { Width = 320, Height = 200, Visible = visible },
            Tray = tray,
            Render = false,
        });

    [Test]
    public async Task AnIconIsPutInTheTrayAndGoesWhenItIsNoLongerDescribed()
    {
        var tray = new ListedTray();
        var app = new TrayApp();
        using HeadlessHost host = Open(app, tray);
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("put Clips clicks");

        app.Hidden = true;
        app.RenderNow();
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("gone");

        app.Hidden = false;
        app.RenderNow();
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("put Clips clicks");
    }

    [Test]
    public async Task TheDesktopIsToldOnceOfEachChangeAndOfNothingElse()
    {
        var tray = new ListedTray();
        var app = new TrayApp();
        using HeadlessHost host = Open(app, tray);
        host.Pump();
        tray.Told();

        app.RenderNow();
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("");

        app.Name = "Clips, recording";
        app.RenderNow();
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("put Clips, recording clicks");

        app.Sound = true; // a tick in its menu
        app.RenderNow();
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("put Clips, recording clicks");

        app.Picture = TrayApp.Dot;
        app.RenderNow();
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("put Clips, recording clicks");
        await Assert.That(tray.Icons[0].Look.Shape).IsSameReferenceAs(TrayApp.Dot);

        app.Clicks = false;
        app.RenderNow();
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("put Clips, recording menu");
    }

    [Test]
    public async Task AClickRunsItsCommand()
    {
        var tray = new ListedTray();
        var app = new TrayApp();
        using HeadlessHost host = Open(app, tray);
        host.Pump();
        tray.Icons[0].Click();
        host.Pump();
        await Assert.That(app.Did).IsEqualTo("Show");
    }

    [Test]
    public async Task ItAnswersWhileADialogIsOverThePage()
    {
        var tray = new ListedTray();
        var app = new TrayApp { Asking = true };
        using HeadlessHost host = Open(app, tray);
        host.Pump();
        tray.Icons[0].Click();
        host.Pump();
        await Assert.That(app.Did).IsEqualTo("Show");
        tray.Icons[0].Choose([], 2, "Record sound");
        host.Pump();
        await Assert.That(app.Sound).IsTrue();
    }

    [Test]
    public async Task ItsMenuIsWhatIsInItsUsing()
    {
        var tray = new ListedTray();
        var app = new TrayApp { Sound = true };
        using HeadlessHost host = Open(app, tray);
        host.Pump();
        string menu = string.Join("; ", tray.Icons[0].Items([]).Select(Line));
        await Assert.That(menu).IsEqualTo(
            "Heading Clips off; Item Record; Check Record sound on; Item Size >; - Item Quit");
        string sizes = string.Join("; ", tray.Icons[0].Items([3]).Select(Line));
        await Assert.That(sizes).IsEqualTo("Radio Small on; Radio Large");
        await Assert.That(app.SizesOpen).IsFalse();
    }

    private static string Line(SystemMenuItem item)
    {
        string line = $"{(item.AfterSeparator ? "- " : "")}{item.Kind} {item.Name}";
        line += item.Checked ? " on" : "";
        line += item.Enabled ? "" : " off";
        return line + (item.HasMenu ? " >" : "");
    }

    [Test]
    public async Task AnItemOfItsMenuRunsItsCommand()
    {
        var tray = new ListedTray();
        var app = new TrayApp();
        using HeadlessHost host = Open(app, tray);
        host.Pump();
        tray.Icons[0].Choose([], 2, "Record sound");
        host.Pump();
        await Assert.That(app.Sound).IsTrue();
        tray.Icons[0].Choose([3], 1, "Large");
        host.Pump();
        await Assert.That(app.Did).IsEqualTo("Large");
        await Assert.That(app.SizesOpen).IsFalse();

        tray.Icons[0].Choose([], 1, "Quit"); // not what is there any more
        host.Pump();
        await Assert.That(app.Did).IsEqualTo("Large");
    }

    [Test]
    public async Task ItIsThereAndFollowsItsPageWhileTheWindowIsHidden()
    {
        var tray = new ListedTray();
        var app = new TrayApp();
        using HeadlessHost host = Open(app, tray, visible: false);
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("put Clips clicks");
        tray.Icons[0].Choose([], 1, "Record");
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("put Clips, recording clicks");
        await Assert.That(app.Own.IsVisible).IsFalse();
        tray.Icons[0].Click();
        host.Pump();
        await Assert.That(app.Own.IsVisible).IsTrue();
    }

    [Test]
    public async Task EachWindowsIconsGoWithIt()
    {
        var tray = new ListedTray();
        var app = new TrayApp();
        using HeadlessHost host = Open(app, tray);
        AppWindow second = app.OpenSecond();
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("put Clips clicks, put Second clicks");
        second.Close();
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("gone");
        await Assert.That(string.Join(",", tray.Icons.Select(icon => icon.Look.Name))).IsEqualTo("Clips");
    }

    [Test]
    public async Task TwoIconsAreTwo()
    {
        var tray = new ListedTray();
        var app = new TrayApp { Two = true };
        using HeadlessHost host = Open(app, tray);
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("put Clips clicks, put Level menu");
        app.Two = false;
        app.RenderNow();
        host.Pump();
        await Assert.That(tray.Told()).IsEqualTo("gone");
    }

    [Test]
    public async Task HasTrayFollowsTheDesktop()
    {
        var tray = new ListedTray { Has = false };
        var app = new TrayApp();
        using HeadlessHost host = Open(app, tray);
        host.Pump();
        await Assert.That(app.SeenTray).IsFalse();
        tray.Has = true;
        tray.HasTrayChanged!();
        host.Pump();
        await Assert.That(app.SeenTray).IsTrue();
    }

    [Test]
    public async Task NoneOfItIsInTheWindow()
    {
        var app = new TrayApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        SemanticNode below = host.Find("Below");
        await Assert.That((below.Bounds.X, below.Bounds.Y)).IsEqualTo((0f, 0f));
        string read = string.Join(",", host.WindowSemantics().Select(node => node.Name));
        await Assert.That(read).DoesNotContain("Clips").And.DoesNotContain("Quit").And.Contains("Below");
        host.Key(Keys.Tab);
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Below");
    }

    [Test]
    public async Task AScriptReachesItAndItsMenu()
    {
        var app = new TrayApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        var output = new StringWriter();
        const string Script = """
            find "Clips" trayicon
            actions "Clips" trayicon
            click "Clips" trayicon
            click "Record sound"
            tree "Clips" trayicon
            """;
        int exit = HeadlessScript.Execute(host, new StringReader(Script), output, interactive: false);
        await Assert.That(exit).IsEqualTo(0).Because(output.ToString());
        await Assert.That(app.Did).IsEqualTo("Show");
        await Assert.That(app.Sound).IsTrue();
        await Assert.That(output.ToString()).Contains("TrayApp.Show").And.Contains("CheckMenuItem");
    }

    [Test]
    public async Task CheckSaysAnIconHasNoName()
    {
        var app = new TrayApp { Name = "" };
        using HeadlessHost host = Open(app);
        host.Settle();
        ElementProblem problem = host.Check().Single(each => each.Code == "unnamed");
        await Assert.That(problem.ToString()).Contains("TrayIcon(icon, \"Notes\")");
    }

    [Test]
    public async Task CheckHasNothingToSayOfANamedOne()
    {
        var app = new TrayApp();
        using HeadlessHost host = Open(app);
        host.Settle();
        await Assert.That(string.Join("\n", host.Check())).IsEqualTo("");
    }

    [Test, NotInParallel]
    public async Task AnIconAllocatesNothingAtRestNorInARenderThatChangesNothing()
    {
        var app = new TrayApp();
        using HeadlessHost host = Open(app, new ListedTray());
        host.Settle();
        for (int i = 0; i < 20; i++)
        {
            app.RenderNow();
            host.Advance(0.02);
        }

        long bytes;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++)
            {
                app.RenderNow();
                host.Advance(0.02);
            }

            bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Allocations.AssertNone(bytes);
    }

    [Test]
    public async Task AShapeIsDrawnInTheTraysColourAndAPictureInItsOwn()
    {
        var shape = new TrayLook("", TrayApp.Square, null, false);
        byte[] drawn = shape.Draw(24, new ColorF(1, 0, 0));
        await Assert.That(shape.IsOneColor).IsTrue();
        await Assert.That(Pixel(drawn, 24, 12, 12)).IsEqualTo("255,0,0,255");
        await Assert.That(Pixel(drawn, 24, 1, 1)).IsEqualTo("0,0,0,0");

        byte[] blue = [.. Enumerable.Repeat((byte[])[0, 0, 255, 128], 64 * 64).SelectMany(static pixel => pixel)];
        var picture = new TrayLook("", null, ImageSource.FromPixels(64, 64, blue), false);
        await Assert.That(picture.IsOneColor).IsFalse();
        await Assert.That(Pixel(picture.Draw(16, default), 16, 8, 8)).IsEqualTo("0,0,255,128");
    }

    private static string Pixel(byte[] pixels, int side, int x, int y) =>
        string.Join(",", pixels.AsSpan(((y * side) + x) * 4, 4).ToArray());
}

/// <summary>A desktop's tray that is a list of what it was told.</summary>
internal sealed class ListedTray() : SystemTray(static () => { })
{
    private readonly List<string> _told = [];

    public bool Has { get; set; } = true;

    public IReadOnlyList<TrayEntry> Icons => Entries;

    public override bool HasTray => Has;

    /// <summary>What it was told since the last call.</summary>
    public string Told()
    {
        string told = string.Join(", ", _told);
        _told.Clear();
        return told;
    }

    protected override void Put(TrayEntry entry)
    {
        entry.Shown ??= new Taken(_told);
        _told.Add($"put {entry.Look.Name} {(entry.Look.Clicks ? "clicks" : "menu")}");
    }

    private sealed class Taken(List<string> told) : IDisposable
    {
        public void Dispose() => told.Add("gone");
    }
}

/// <summary>An app with an icon in the tray, for each test of one.</summary>
internal sealed partial class TrayApp : App
{
    public static readonly VectorPath Square = VectorPath.Parse("M4 4h16v16H4z");
    public static readonly VectorPath Dot = VectorPath.Parse("M12 4a8 8 0 1 0 0 16a8 8 0 1 0 0-16z");

    public string Name { get; set; } = "Clips";

    public VectorPath Picture { get; set; } = Square;

    public ImageSource? Photo { get; set; }

    public bool Hidden { get; set; }

    public bool Two { get; set; }

    public bool Asking { get; set; }

    public bool Clicks { get; set; } = true;

    public bool Sound { get; set; }

    public bool SizesOpen { get; private set; }

    public bool SeenTray { get; private set; }

    public string Did { get; private set; } = "";

    public AppWindow Own => Window;

    public void RenderNow() => Invalidate();

    public AppWindow OpenSecond() =>
        OpenWindow(new TrayApp { Name = "Second" }, new WindowOptions { Title = "Second", Width = 200, Height = 100 });

    [Command]
    private void Show()
    {
        Did = "Show";
        Window.Show();
    }

    [Command]
    private void Record() => (Did, Name) = ("Record", "Clips, recording");

    [Command]
    private void ToggleSound() => Sound = !Sound;

    [Command]
    private void ToggleSizes() => SizesOpen = !SizesOpen;

    [Command]
    private void PickSize(string size) => Did = size;

    [Command]
    private void Leave() => Quit();

    protected override void Render()
    {
        SeenTray = HasTray;
        if (!Hidden)
        {
            using (Described())
            {
                MenuHeading("Clips");
                MenuItem("Record", RecordCommand);
                MenuCheck("Record sound", Sound, ToggleSoundCommand);
                Sizes();
                MenuSeparator();
                MenuItem("Quit", LeaveCommand);
            }
        }

        if (Two)
        {
            using (TrayIcon(Dot, "Level"))
            {
                MenuItem("Mute", ToggleSoundCommand);
            }
        }

        Button("Below", RecordCommand);
        if (Asking)
        {
            Confirm("Leave?", "A clip is unsaved.", "Leave", LeaveCommand, RecordCommand);
        }
    }

    private Container Described()
    {
        if (Photo is { } photo)
        {
            return TrayIcon(photo, Name, ShowCommand);
        }

        return Clicks ? TrayIcon(Picture, Name, ShowCommand) : TrayIcon(Picture, Name);
    }

    private void Sizes()
    {
        using (SubMenu("Size", SizesOpen, ToggleSizesCommand))
        {
            if (SizesOpen)
            {
                using (Menu(PopupPlacement.End).OnDismiss(ToggleSizesCommand))
                {
                    MenuCheck("Small", true, PickSizeCommand("Small"), role: Role.RadioMenuItem);
                    MenuCheck("Large", false, PickSizeCommand("Large"), role: Role.RadioMenuItem);
                }
            }
        }
    }
}
