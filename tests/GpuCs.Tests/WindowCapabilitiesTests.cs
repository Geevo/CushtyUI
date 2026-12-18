using GpuCs.Hosting;
using GpuCs.Platform;
using GpuCs.Platform.Sdl3;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>
/// A window's own title bar draws no button the system won't act on: a Wayland compositor's
/// <c>xdg_toplevel.wm_capabilities</c> without minimise (a tiling one) leaves the minimise button out.
/// </summary>
public class WindowCapabilitiesTests
{
    private enum Act { Share }

    private sealed class FramedApp : ComponentApp<Act>
    {
        protected override void Render()
        {
            using (TitleBar().Id(1))
            {
                Text("Notes").Id(1).Grow().PadX(12);
                WindowButtons();
            }
        }

        protected override void Update(UiContext ui, Act message)
        {
        }
    }

    private static bool Has(HeadlessHost host, string name) => host.Dump().Contains($"\"{name}\"");

    // The buttons were drawn whatever the compositor said, and a click on minimise did nothing where it can't.
    [Test]
    public async Task TheButtonsFollowWhatTheCompositorAllows()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new FramedApp();
        using var host = new HeadlessHost(app, new HeadlessOptions
        {
            Width = 600,
            Height = 200,
            Fonts = fonts,
            Frame = WindowFrame.Custom,
            FrameStyle = FrameStyle.Breeze([]),
        });
        host.Settle();
        await Assert.That((Has(host, "Minimize"), Has(host, "Maximize"), Has(host, "Close")))
            .IsEqualTo((true, true, true));

        host.WindowControls.Capabilities = WindowCapabilities.WindowMenu | WindowCapabilities.Maximize;
        host.Settle();
        await Assert.That((Has(host, "Minimize"), Has(host, "Maximize"), Has(host, "Close")))
            .IsEqualTo((false, true, true));

        host.WindowControls.Capabilities = WindowCapabilities.None;
        host.Settle();
        await Assert.That((Has(host, "Minimize"), Has(host, "Maximize"), Has(host, "Close")))
            .IsEqualTo((false, false, true));

        host.WindowControls.Capabilities = WindowCapabilities.All;
        host.Settle();
        await Assert.That((Has(host, "Minimize"), Has(host, "Maximize"))).IsEqualTo((true, true));
    }

    // A window asked for without a minimise or maximise button draws neither in its own title bar.
    [Test]
    public async Task AButtonTheWindowLeavesOutIsNotDrawn()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var window = new WindowOptions
        {
            Width = 600,
            Height = 200,
            Frame = WindowFrame.Custom,
            MinimizeButton = false,
            MaximizeButton = false,
        };
        using var host = new HeadlessHost(new FramedApp(), new HeadlessOptions
        {
            Window = window,
            Fonts = fonts,
            FrameStyle = FrameStyle.Breeze([]),
        });
        host.Settle();
        await Assert.That((Has(host, "Minimize"), Has(host, "Maximize"), Has(host, "Close")))
            .IsEqualTo((false, false, true));
    }

    // The protocol's values: window_menu 1, maximize 2, fullscreen 3, minimize 4; one it doesn't know is passed over.
    [Test]
    public async Task TheCompositorsValuesReadAsFlags()
    {
        WindowCapabilities everyButton = WindowCapabilities.WindowMenu | WindowCapabilities.Maximize
            | WindowCapabilities.FullScreen | WindowCapabilities.Minimize;
        await Assert.That(WindowMove.ParseCapabilities([1, 2, 3, 4])).IsEqualTo(everyButton);
        await Assert.That(WindowMove.ParseCapabilities([2, 1, 9])).IsEqualTo(
            WindowCapabilities.Maximize | WindowCapabilities.WindowMenu);
        await Assert.That(WindowMove.ParseCapabilities([4])).IsEqualTo(WindowCapabilities.Minimize);
        await Assert.That(WindowMove.ParseCapabilities([])).IsEqualTo(WindowCapabilities.None);
    }
}
