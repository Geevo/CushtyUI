using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Graphics.WebGpu;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// The textures as big as the window (what glass blurs, and the layers faded groups are drawn into) are made with room
// to spare and kept while the window still fits them: made again at every step of a drag on a window's edge, they
// were 5 ms of each frame. A window smaller than its textures must draw as one that fits.
public class KeptTextureTests
{
    private const int Small = 160, Large = 220;

    [Test]
    public async Task ATextureIsKeptWhileTheWindowFitsItWithLittleToSpare()
    {
        const uint Limit = 8192;
        await Assert.That(WebGpuRenderer.Room(0, 900, Limit)).IsEqualTo(1024u);
        await Assert.That(WebGpuRenderer.Room(1024, 912, Limit)).IsEqualTo(1024u); // a drag's next step: kept
        await Assert.That(WebGpuRenderer.Room(1024, 1024, Limit)).IsEqualTo(1024u);
        await Assert.That(WebGpuRenderer.Room(1024, 1025, Limit)).IsEqualTo(1152u); // outgrown
        await Assert.That(WebGpuRenderer.Room(1024, 769, Limit)).IsEqualTo(1024u);
        await Assert.That(WebGpuRenderer.Room(1024, 768, Limit)).IsEqualTo(768u);   // 256 to spare: let go
        await Assert.That(WebGpuRenderer.Room(0, 8100, Limit)).IsEqualTo(8192u);
        await Assert.That(WebGpuRenderer.Room(0, 8100, 8100)).IsEqualTo(8100u);     // never past the device's largest
    }

    // Glass and a faded group against the window's right and bottom edges, where the blur and the lens read past the
    // window: stripes under them, so a read of what lies beyond in a bigger texture shows.
    private static HeadlessHost Open(SceneApp app, FontLibrary fonts, int size)
        => new(app, new HeadlessOptions { Width = size, Height = size, Fonts = fonts });

    private static SceneApp Scene() => new(ui =>
    {
        ui.Root.Fill(new ColorF(0, 0, 0));
        for (int stripe = 0; stripe < Large / 12; stripe++)
        {
            ui.Box().Key(stripe + 1).Absolute(stripe * 12, 0).Size(6, Large).Fill(new ColorF(1, 1, 1));
        }

        ui.Box().Key(100).Absolute(60, 50).Size(100, 110).Radius(12).Glass(Theme.Dark.Glass);
        using (ui.Box().Key(101).Absolute(0, 110).Size(50, 50).Fill(new ColorF(1, 0, 0)).Opacity(0.5f).Begin())
        {
            ui.Box().Key(102).Size(50, 50).Fill(new ColorF(0, 0, 1));
        }
    })
    { Theme = Theme.Dark };

    [Test]
    public async Task AWindowMadeSmallerDrawsAsOneThatWasAlwaysThatSize()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        SceneApp fresh = Scene();
        using HeadlessHost small = Open(fresh, fonts, Small);
        fresh.Rerender();
        small.Settle();
        RgbaImage expected = small.Capture();

        SceneApp resized = Scene();
        using HeadlessHost shrunk = Open(resized, fonts, Large);
        resized.Rerender();
        shrunk.Settle();
        shrunk.Capture();
        shrunk.Resize(Small, Small); // its textures, made for the larger window, are kept
        resized.Rerender();
        shrunk.Settle();
        RgbaImage actual = shrunk.Capture();

        await Assert.That(actual.Width).IsEqualTo(Small);
        await Assert.That(actual.Pixels.AsSpan().SequenceEqual(expected.Pixels)).IsTrue();
    }
}
