using GpuCs.Desktop;
using GpuCs.Platform;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// A window with a frame of its own (WindowFrame.Custom): the app's title bar does what the system's would.
public class WindowFrameTests
{
    private readonly record struct FrameMsg(int Act);

    private sealed class FramedApp : UiApp<FrameMsg>
    {
        public int Acted, CloseAsked;

        protected override void Render(Ui<FrameMsg> ui)
        {
            using (ui.Column().Key(1).Grow().Begin())
            {
                using (ui.TitleBar().Key(1).Begin())
                {
                    ui.Text("Notes").Key(1).Grow().Padding(12, 0);
                    ui.Button(new FrameMsg(1), "Share").Key(2);
                    ui.WindowButtons();
                }
                ui.Box().Key(2).Grow();
            }
        }

        protected override void Update(UiContext ui, FrameMsg m) => Acted += m.Act;

        public override bool OnCloseRequested(UiContext ui)
        {
            CloseAsked++;
            return false;
        }
    }

    private static HeadlessHost Open(FramedApp app, FontLibrary fonts, WindowFrame frame = WindowFrame.Custom)
    {
        var host = new HeadlessHost(app, new HeadlessOptions { Width = 600, Height = 300, Fonts = fonts, Frame = frame });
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
        await Assert.That(host.Find("Maximize", Role.Button).Bounds.Width).IsEqualTo(46f);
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
