using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

// A window with a frame of its own (WindowFrame.Custom): the app's title bar does what the system's would.
public class WindowFrameTests
{
    private readonly record struct FrameMsg(int Act);

    private sealed class FramedApp : App<FrameMsg>
    {
        public int Acted, CloseAsked;
        public bool Asking;
        public bool BarMenu;
        public float BarHeight;

        public FramedApp() => Theme = Theme.Dark;

        protected override void Render()
        {
            using (Column().Id(1).Grow())
            {
                Element<FrameMsg> bar = TitleBar().Id(1);
                if (BarHeight > 0)
                {
                    bar.Height(BarHeight);
                }

                if (BarMenu)
                {
                    bar.OnContextMenu(new FrameMsg(100));
                }

                using (Within(bar))
                {
                    WindowButtons(TitleBarSide.Start);
                    Text("Notes").Id(1).Grow().PadX(12);
                    Button("Share", new FrameMsg(1)).Id(2);
                    WindowButtons();
                }

                Box().Id(2).Grow();
            }

            if (Asking)
            {
                using (Dialog(id: 2, label: "Discard changes?").DialogTop(100).OnDismiss(new FrameMsg(0)))
                {
                    Text("Your edits will be lost.").Id(1);
                }
            }
        }

        protected override void Update(UiContext ui, FrameMsg message) => Acted += message.Act;

        public override bool OnCloseRequested(UiContext ui, CloseReason reason)
        {
            CloseAsked++;
            return false;
        }
    }

    // Breeze with KWin's default layout: minimize, maximize and close at the end.
    private static readonly FrameStyle Breeze = FrameStyle.Breeze([]);

    private static HeadlessHost Open(FramedApp app, FontLibrary fonts, WindowFrame frame = WindowFrame.Custom,
        FrameStyle? style = null)
    {
        var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 600,
            Height = 300,
            Fonts = fonts,
            Frame = frame,
            FrameStyle = style ?? Breeze,
        });
        host.Settle();
        return host;
    }

    [Test]
    public async Task TheTitleBarMovesTheWindowOnlyOnceThePointerHasMoved()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FramedApp();
        using HeadlessHost host = Open(app, fonts);
        RectF title = host.Find("Notes").Bounds;
        host.PointerDown(title.X + 20, title.Center.Y);
        host.PointerMove(title.X + 22, title.Center.Y + 2); // within 4 px: still a press, which may be a double click
        host.Pump();
        await Assert.That(host.WindowControls.Moves).IsEqualTo(0);
        host.PointerMove(title.X + 30, title.Center.Y);
        host.Pump();
        await Assert.That(host.WindowControls.Moves).IsEqualTo(1);
        host.PointerUp(title.X + 30, title.Center.Y);

        // A press on a button in the bar is the button's: it clicks and doesn't move the window.
        host.Click("Share", Role.Button);
        host.Settle();
        await Assert.That(app.Acted).IsEqualTo(1);
        await Assert.That(host.WindowControls.Moves).IsEqualTo(1);
    }

    [Test]
    public async Task ADoubleClickMaximizesAndTheButtonThenRestores()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FramedApp();
        using HeadlessHost host = Open(app, fonts);
        RectF title = host.Find("Notes").Bounds;
        host.Click(title.X + 20, title.Center.Y);
        host.Click(title.X + 20, title.Center.Y, clicks: 2);
        host.Settle();
        await Assert.That(host.WindowControls.IsMaximized).IsTrue();
        await Assert.That(host.WindowControls.Moves).IsEqualTo(0);
        host.Click("Restore", Role.Button); // the maximize button says so while maximized
        host.Settle();
        await Assert.That(host.WindowControls.IsMaximized).IsFalse();
        await Assert.That(host.Find("Maximize", Role.Button).Bounds.Width).IsEqualTo(20f);
    }

    private static string TempKwinrc(string kwinrc)
    {
        string dir = Path.Combine(Path.GetTempPath(), "cushtyui-buttons-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "kwinrc"), kwinrc);
        return dir;
    }

    // An app's own top bar taller than the desktop's, 40 px.
    private sealed class TallBarApp : App
    {
        protected override void Render()
        {
            using (Column(id: 1).Grow())
            {
                using (Row(id: 1).Height(40).FillWidth().AlignItems(Align.Center).WindowDrag())
                {
                    Text("Notes", id: 1).Grow();
                    WindowButtons();
                }

                Box(id: 2).Grow();
            }
        }
    }

    // The buttons sat 4 px from the top of a 40 px bar, as in Breeze's 28 px one, 12 px above the middle.
    [Test]
    public async Task InABarTallerThanTheDesktopsTheButtonsAreInTheMiddle()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new TallBarApp(), new HeadlessOptions
        {
            Width = 600,
            Height = 300,
            Fonts = fonts,
            Frame = WindowFrame.Custom,
            FrameStyle = Breeze,
        });
        host.Settle();
        await Assert.That(host.Find("Close", Role.Button).Bounds).IsEqualTo(new RectF(576, 10, 20, 20));
    }

    [Test]
    public async Task TheButtonsAreTheDesktopsOwnWhereItPutsThem()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        // Breeze under Noto Sans 10 pt: a 28 px bar, 20 px buttons 4 px from the top and the side and 4 apart.
        using (HeadlessHost host = Open(new FramedApp(), fonts))
        {
            RectF min = host.Find("Minimize", Role.Button).Bounds, max = host.Find("Maximize", Role.Button).Bounds,
                close = host.Find("Close", Role.Button).Bounds;
            await Assert.That(close).IsEqualTo(new RectF(576, 4, 20, 20));
            await Assert.That((max.X, max.Width, min.X)).IsEqualTo((552f, 20f, 528f));
            await Assert.That(host.Find("Notes").Bounds.Height).IsLessThanOrEqualTo(28f);
        }
        // KWin's own layout: close first on the left, then maximize and minimize on the right.
        string dir = TempKwinrc("[org.kde.kdecoration2]\nButtonsOnLeft=XM\nButtonsOnRight=AI\n");
        try
        {
            using HeadlessHost host = Open(new FramedApp(), fonts, style: FrameStyle.Breeze([dir]));
            await Assert.That(host.Find("Close", Role.Button).Bounds.X).IsEqualTo(4f);
            await Assert.That(host.Find("Maximize", Role.Button).Bounds.X).IsEqualTo(552f);
            await Assert.That(host.Find("Minimize", Role.Button).Bounds.X).IsEqualTo(576f);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        // libadwaita: GNOME's default is close alone, a 34 px button 6 px from the top and the side of a 47 px bar.
        using (HeadlessHost host = Open(new FramedApp(), fonts, style: FrameStyle.Adwaita))
        {
            await Assert.That(host.Find("Close", Role.Button).Bounds).IsEqualTo(new RectF(560, 6, 34, 34));
            await Assert.That(host.Dump().Contains("Minimize")).IsFalse();
        }

        FrameStyle closeFirst = FrameStyle.WithGtkLayout(FrameStyle.Adwaita, "close:minimize,maximize");
        using (HeadlessHost host = Open(new FramedApp(), fonts, style: closeFirst))
        {
            await Assert.That(host.Find("Close", Role.Button).Bounds.X).IsEqualTo(6f);
            await Assert.That(host.Find("Maximize", Role.Button).Bounds.X).IsEqualTo(560f);
            await Assert.That(host.Find("Minimize", Role.Button).Bounds.X).IsEqualTo(523f); // 3 px apart
        }
    }

    [Test]
    public async Task WindowsPutsItsFlatButtonsInTheTopRightCornerOfAThirtyPixelBar()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        // A system window on Windows 11 at 100%, measured: its caption buttons are 46 px wide, run from the window's
        // top edge down 30 px with no gap, and the last is flush with the right edge. Nothing at the start of the bar.
        using HeadlessHost host = Open(new FramedApp(), fonts, style: FrameStyle.Windows);
        RectF min = host.Find("Minimize", Role.Button).Bounds, max = host.Find("Maximize", Role.Button).Bounds,
            close = host.Find("Close", Role.Button).Bounds;
        await Assert.That(close).IsEqualTo(new RectF(554, 0, 46, 30));
        await Assert.That(max).IsEqualTo(new RectF(508, 0, 46, 30));
        await Assert.That(min).IsEqualTo(new RectF(462, 0, 46, 30));
        await Assert.That(host.Find("Notes").Bounds.Height).IsLessThanOrEqualTo(30f);
        await Assert.That(host.Ui.FrameStyle.TitleBarHeight).IsEqualTo(30f);
        await Assert.That(host.Ui.FrameStyle.Margin).IsEqualTo(0);
    }

    // An app's own bar taller than Windows' 30 px (a chat app's is 44): the buttons run its whole height, as Windows'
    // own do in a taller caption, so the close button's red reaches the window's top edge and the bar's bottom.
    [Test]
    public async Task WindowsButtonsRunTheWholeHeightOfATallerBar()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new FramedApp { BarHeight = 44 }, fonts, style: FrameStyle.Windows);
        await Assert.That(host.Find("Close", Role.Button).Bounds).IsEqualTo(new RectF(554, 0, 46, 44));
        await Assert.That(host.Find("Minimize", Role.Button).Bounds).IsEqualTo(new RectF(462, 0, 46, 44));
        RectF close = host.Find("Close", Role.Button).Bounds;
        host.PointerMove(close.X + 23, close.Y + 22);
        ColorF bottom = PixelAt(host.Capture(), close.X + 4, close.Bottom - 2);
        await Assert.That(MathF.Round(bottom.R * 255)).IsEqualTo(196f);
    }

    [Test]
    public async Task WindowsButtonsShadeTowardsTheTextAndCloseGoesRedAsTheSystemsDo()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new FramedApp(), fonts, style: FrameStyle.Windows);
        RectF max = host.Find("Maximize", Role.Button).Bounds, close = host.Find("Close", Role.Button).Bounds;
        // A corner of each button, clear of its 10 px glyph in the middle.
        float restAt = Level(PixelAt(host.Capture(), max.X + 4, max.Y + 4));
        host.PointerMove(max.X + 23, max.Y + 15);
        float hovered = Level(PixelAt(host.Capture(), max.X + 4, max.Y + 4));
        // The dark theme shades by 6% of its text colour, as the system's own buttons do.
        await Assert.That(hovered).IsGreaterThan(restAt + 8);
        await Assert.That(hovered).IsLessThan(restAt + 40);
        host.PointerMove(close.X + 23, close.Y + 15);
        ColorF red = PixelAt(host.Capture(), close.X + 4, close.Y + 4);
        // #C42B1C
        await Assert.That((MathF.Round(red.R * 255), MathF.Round(red.G * 255), MathF.Round(red.B * 255)))
            .IsEqualTo((196f, 43f, 28f));
        // Its glyph turns white on the red.
        ColorF glyph = PixelAt(host.Capture(), close.X + 23, close.Y + 15);
        await Assert.That(glyph.G).IsGreaterThan(0.6f);
    }

    // The white cross shows with the focus on Close too, so the red has to be under it there as well.
    [Test]
    public async Task CloseIsRedUnderItsWhiteCrossWhileItHasTheFocus()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new FramedApp(), fonts, style: FrameStyle.Windows);
        host.Key(Keys.Tab); // the keyboard is in use, so the focus shows
        int button = host.WindowSemantics().First(node => node.Name == "Close").VisualId;
        host.WindowActions.Focus(button); // as a screen reader moves it
        host.Settle();
        await Assert.That(host.Focused?.Name).IsEqualTo("Close");
        RectF close = host.Find("Close", Role.Button).Bounds;
        ColorF red = PixelAt(host.Capture(), close.X + 8, close.Y + 8);
        await Assert.That((MathF.Round(red.R * 255), MathF.Round(red.G * 255), MathF.Round(red.B * 255)))
            .IsEqualTo((196f, 43f, 28f));
    }

    [Test]
    public async Task WindowsDimsTheTitleBarsContentsWhileTheWindowIsInactive()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new FramedApp(), fonts, style: FrameStyle.Windows);
        RectF max = host.Find("Maximize", Role.Button).Bounds;
        // The maximise glyph's top edge, a row of the 10 px box at its middle, in the text colour (light on the dark
        // theme).
        float x = max.X + 23, y = max.Y + 10;
        float active = Level(PixelAt(host.Capture(), x, y));
        host.SetWindowActive(false);
        host.Settle();
        float inactive = Level(PixelAt(host.Capture(), x, y));
        float bar = Level(PixelAt(host.Capture(), max.X + 4, max.Y + 4));
        await Assert.That(active).IsGreaterThan(200f);
        // 57.6% of the way from the bar's colour to the glyph's, as measured on a system window.
        await Assert.That(inactive).IsEqualTo(bar + (active - bar) * 0.576f).Within(6f);
        host.SetWindowActive(true);
        host.Settle();
        await Assert.That(Level(PixelAt(host.Capture(), x, y))).IsEqualTo(active).Within(1f);
    }

    [Test]
    public async Task TheFrameStyleIsWindowsOnWindowsOrWhenAskedFor()
    {
        await Assert.That(FrameStyle.Detect("windows", null).Name).IsEqualTo("windows");
        await Assert.That(FrameStyle.Detect("WINDOWS", "KDE").Name).IsEqualTo("windows");
        await Assert.That(FrameStyle.Detect("adwaita", null).Name).IsEqualTo("adwaita");
        await Assert.That(FrameStyle.Detect(null, "KDE").Name).IsEqualTo("breeze");
        if (OperatingSystem.IsWindows())
        {
            await Assert.That(FrameStyle.Current.Name).IsEqualTo("windows");
        }
    }

    private static ColorF PixelAt(RgbaImage image, float x, float y)
    {
        Span<byte> pixel = image.Pixel((int)x, (int)y);
        return new ColorF(pixel[0] / 255f, pixel[1] / 255f, pixel[2] / 255f, pixel[3] / 255f);
    }

    private static float Level(ColorF colour) => colour.R * 255;

    [Test]
    public async Task BreezesCircleLightsAtOnceFromAnywhereOnTheButton()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FramedApp();
        using HeadlessHost host = Open(app, fonts);
        RectF max = host.Find("Maximize", Role.Button).Bounds;
        // (10, 15) of the 20 px button is inside its 18 px circle and clear of the chevron.
        float before = Level(PixelAt(host.Capture(), max.X + 10, max.Y + 15));
        host.PointerMove(max.X + 0.5f, max.Y + 0.5f); // the button's corner, outside the circle
        float hovered = Level(PixelAt(host.Capture(), max.X + 10, max.Y + 15));
        await Assert.That(before).IsLessThan(40f);
        // The title's colour, the first frame.
        await Assert.That(hovered).IsEqualTo(Level(Theme.Dark.Text)).Within(1.5f);
    }

    [Test]
    public async Task AdwaitasCircleFadesOverGtksTransition()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using HeadlessHost host = Open(new FramedApp(), fonts, style: FrameStyle.Adwaita);
        RectF close = host.Find("Close", Role.Button).Bounds;
        float x = close.X + 17, y = close.Y + 7.5f; // inside the 24 px circle, above the icon
        float rest = Level(PixelAt(host.Capture(), x, y));
        host.PointerMove(close.X + 1, close.Y + 1); // outside the circle
        host.Advance(0.6);
        float hovered = Level(PixelAt(host.Capture(), x, y));
        float text = Level(Theme.Dark.Text), under = (rest - 0.10f * text) / 0.90f;
        await Assert.That(rest).IsEqualTo(under + 0.10f * (text - under)).Within(1f);
        await Assert.That(hovered).IsEqualTo(under + 0.15f * (text - under)).Within(1f); // 10% to 15%
    }

    private sealed class SwatchApp : App<FrameMsg>
    {
        protected override void Render()
        {
            Box().Id(1).OnClick(new FrameMsg(1))
                .Size(100, 100)
                .Fill(ColorF.Black).HoverFill(ColorF.White).PaintSpring(SpringSpec.Decay(0.071));
        }

        protected override void Update(UiContext ui, FrameMsg message) { }
    }

    [Test]
    public async Task PaintSpringMovesHoverOnItsOwnCurve()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(new SwatchApp(),
            new HeadlessOptions { Width = 200, Height = 200, Fonts = fonts });
        host.Settle();
        host.PointerMove(50, 50);
        host.Advance(0.1);
        // 100 ms into a decay of 71 ms it is 1 - e^(-0.1 / 0.071) = 76% of the way, as GTK's 200 ms ease-out-quad is
        // 75%.
        await Assert.That(PixelAt(host.Capture(), 50, 50).R).IsEqualTo(0.755f).Within(0.05f);
        host.Advance(0.6);
        await Assert.That(PixelAt(host.Capture(), 50, 50).R).IsEqualTo(1f).Within(0.01f);
    }

    [Test]
    public async Task AnInactiveWindowsBarFadesToHalfUnderAdwaitaAndStaysUnderBreeze()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using (HeadlessHost host = Open(new FramedApp(), fonts, style: FrameStyle.Adwaita))
        {
            RectF close = host.Find("Close", Role.Button).Bounds;
            float under = Level(PixelAt(host.Capture(), 300, 2));
            float glyph = Level(PixelAt(host.Capture(), close.Center.X, close.Center.Y));
            host.SetWindowActive(false);
            host.Advance(0.6);
            float dimmed = Level(PixelAt(host.Capture(), close.Center.X, close.Center.Y));
            // Half way to the bar, as GTK fades the header bar: as one layer, so the circle under the icon doesn't show
            // through it (faded element by element, it did, 5.5 levels lighter).
            await Assert.That(dimmed).IsEqualTo((glyph + under) / 2).Within(1f);
            await Assert.That(dimmed).IsLessThan(glyph - 50);
        }

        using (HeadlessHost host = Open(new FramedApp(), fonts))
        {
            RectF close = host.Find("Close", Role.Button).Bounds;
            float glyph = Level(PixelAt(host.Capture(), close.Center.X, close.Center.Y));
            host.SetWindowActive(false);
            host.Advance(0.6);
            await Assert.That(Level(PixelAt(host.Capture(), close.Center.X, close.Center.Y)))
                .IsEqualTo(glyph).Within(1f);
        }
    }

    [Test]
    public async Task ARightClickOrAltSpaceOpensTheWindowMenu()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FramedApp();
        using HeadlessHost host = Open(app, fonts);
        RectF title = host.Find("Notes").Bounds;
        host.ContextClick(title.X + 20, title.Center.Y);
        host.Pump();
        await Assert.That(host.WindowControls.Menus.Count).IsEqualTo(1);
        await Assert.That(host.WindowControls.Menus[0].X).IsEqualTo(title.X + 20);
        host.Key(Keys.Space, KeyModifiers.Alt);
        host.Pump();
        await Assert.That(host.WindowControls.Menus.Count).IsEqualTo(2);
    }

    // Breeze puts the app's icon at the start of its title bar (KWin's ButtonsOnLeft, M by default), a click on it
    // opening the window menu below it; a custom frame left it out. With no icon given there's none, as before.
    [Test]
    public async Task BreezeShowsTheAppsIconAtTheStartAndItOpensTheWindowMenu()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        byte[] disc = System.Text.Encoding.UTF8.GetBytes(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\">"
            + "<circle cx=\"12\" cy=\"12\" r=\"12\" fill=\"#2060c0\"/></svg>");
        var app = new FramedApp();
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 600,
            Height = 300,
            Fonts = fonts,
            Frame = WindowFrame.Custom,
            FrameStyle = Breeze,
            Icon = disc,
        });
        host.Settle();
        RectF icon = host.Find("Window menu", Role.Button).Bounds;
        await Assert.That(icon).IsEqualTo(new RectF(4, 4, 20, 20));
        // Drawn: the disc's blue in the middle of the button.
        CushtyUI.Diagnostics.RgbaImage shot = host.Capture();
        byte[] middle = shot.Pixel(14, 14).ToArray();
        await Assert.That(middle[2]).IsGreaterThan((byte)150);
        await Assert.That(middle[0]).IsLessThan((byte)80);

        host.Click(icon.Center.X, icon.Center.Y);
        host.Pump();
        await Assert.That(host.WindowControls.Menus.Count).IsEqualTo(1);
        await Assert.That(host.WindowControls.Menus[0]).IsEqualTo(new System.Numerics.Vector2(4, 24));
        await Assert.That(app.Acted).IsEqualTo(0);

        using HeadlessHost none = Open(new FramedApp(), fonts);
        await Assert.That(none.Dump().Contains("Window menu")).IsFalse();
    }

    [Test]
    public async Task CaptionButtonsMinimizeAndAskTheAppBeforeClosing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FramedApp();
        using HeadlessHost host = Open(app, fonts);
        host.Click("Minimize", Role.Button);
        host.Settle();
        await Assert.That(host.WindowControls.Minimized).IsEqualTo(1);
        host.Click("Close", Role.Button);
        host.Settle();
        await Assert.That(app.CloseAsked).IsEqualTo(1); // as the system's close button asks
        await Assert.That(app.Acted).IsEqualTo(0); // neither reached Update
    }

    // A dialog's scrim took every press over the window, the app's title bar's too: the window couldn't be moved,
    // maximized, minimized or closed while a dialog was open, as one with the system's frame can.
    [Test]
    public async Task TheBarStillMovesAndItsButtonsWorkUnderADialog()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FramedApp();
        using HeadlessHost host = Open(app, fonts);
        RectF title = host.Find("Notes").Bounds;
        RectF minimize = host.Find("Minimize", Role.Button).Bounds;
        RectF close = host.Find("Close", Role.Button).Bounds;
        RectF share = host.Find("Share", Role.Button).Bounds;
        app.Asking = true;
        app.Invalidate();
        host.Settle();
        await Assert.That(host.Find("Discard changes?", Role.Dialog)).IsNotNull();

        host.PointerDown(title.X + 20, title.Center.Y);
        host.PointerMove(title.X + 40, title.Center.Y);
        host.Pump();
        host.PointerUp(title.X + 40, title.Center.Y);
        await Assert.That(host.WindowControls.Moves).IsEqualTo(1);
        host.Click(title.X + 20, title.Center.Y);
        host.Click(title.X + 20, title.Center.Y, clicks: 2);
        host.Settle();
        await Assert.That(host.WindowControls.IsMaximized).IsTrue();

        host.Click(minimize.Center.X, minimize.Center.Y);
        host.Settle();
        await Assert.That(host.WindowControls.Minimized).IsEqualTo(1);
        host.Click(close.Center.X, close.Center.Y);
        host.Settle();
        await Assert.That(app.CloseAsked).IsEqualTo(1);

        // The app's own button in the bar is behind the dialog like the rest of the page.
        host.Click(share.Center.X, share.Center.Y);
        host.Settle();
        await Assert.That(app.Acted).IsEqualTo(0);
        await Assert.That(host.Find("Discard changes?", Role.Dialog)).IsNotNull();
    }

    // The app's own menu on its title bar won a right click there, as it should, and under a dialog too: the press,
    // let through to move the window, ran the app's command behind the dialog, and the window's menu didn't open.
    [Test]
    public async Task ARightClickOnTheBarUnderADialogOpensTheWindowsMenuNotTheApps()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FramedApp { BarMenu = true };
        using HeadlessHost host = Open(app, fonts);
        RectF title = host.Find("Notes").Bounds;
        host.ContextClick(title.X + 20, title.Center.Y);
        host.Settle();
        await Assert.That(app.Acted).IsEqualTo(100);
        await Assert.That(host.WindowControls.Menus.Count).IsEqualTo(0);

        app.Asking = true;
        app.Invalidate();
        host.Settle();
        host.ContextClick(title.X + 20, title.Center.Y);
        host.Settle();
        await Assert.That(app.Acted).IsEqualTo(100);
        await Assert.That(host.WindowControls.Menus.Count).IsEqualTo(1);
    }

    [Test]
    public async Task WithTheSystemsFrameTheBarIsAnOrdinaryRow()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FramedApp();
        using HeadlessHost host = Open(app, fonts, WindowFrame.System);
        await Assert.That(host.Dump().Contains("Minimize")).IsFalse();
        RectF title = host.Find("Notes").Bounds;
        host.PointerDown(title.X + 20, title.Center.Y);
        host.PointerMove(title.X + 60, title.Center.Y);
        host.PointerUp(title.X + 60, title.Center.Y);
        host.Click(title.X + 20, title.Center.Y, clicks: 2);
        host.Pump();
        await Assert.That(host.WindowControls.Moves).IsEqualTo(0);
        await Assert.That(host.WindowControls.IsMaximized).IsFalse();
    }
}
