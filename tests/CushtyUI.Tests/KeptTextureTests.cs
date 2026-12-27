using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Rendering;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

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
        var room = new WindowRoom();
        await Assert.That(room.For(0, 900, Limit)).IsEqualTo(1024u);
        await Assert.That(room.For(1024, 912, Limit)).IsEqualTo(1024u); // a drag's next step: kept
        await Assert.That(room.For(1024, 1024, Limit)).IsEqualTo(1024u);
        await Assert.That(room.For(1024, 1025, Limit)).IsEqualTo(1152u); // outgrown
        await Assert.That(room.For(1024, 769, Limit)).IsEqualTo(1024u);
        await Assert.That(room.For(1024, 768, Limit)).IsEqualTo(768u);   // 256 to spare: let go
        await Assert.That(room.For(0, 8100, Limit)).IsEqualTo(8192u);
        await Assert.That(room.For(0, 8100, 8100)).IsEqualTo(8100u);     // never past the device's largest
    }

    // Dragged out and back, the window made a texture at each 128 px and let it go at each 256, and the driver held
    // on to them for 5 s: the Gallery, resized from 700 to 2200 px wide and back, went from 103 MB to 326.
    [Test]
    public async Task AWindowBeingResizedMakesFewTexturesAndTheyFitOnceItSettles()
    {
        const uint Limit = 16384;
        var room = new WindowRoom();
        long now = 0;
        uint texture = 0;
        int made = 0;

        void Draw(uint width)
        {
            room.Follow(width, 500, now);
            uint wanted = room.For(texture, width, Limit);
            made += wanted == texture ? 0 : 1;
            texture = wanted;
            now += 16;
        }

        for (int sweep = 0; sweep < 5; sweep++)
        {
            for (uint width = 700; width < 2200; width += 20)
            {
                Draw(width);
            }

            for (uint width = 2200; width > 700; width -= 20)
            {
                Draw(width);
            }
        }

        await Assert.That(made).IsLessThanOrEqualTo(4); // 91 before
        now += 1000;
        Draw(720);
        await Assert.That(texture).IsEqualTo(768u);
    }

    // Nothing on a page at rest asks for a frame, and only a frame cuts the textures to fit: the Gallery kept 50 MB
    // it had no use for till it was next used.
    [Test]
    public async Task AWindowLeftAloneAfterAResizeDrawsTheFramesThatFitItsTextures()
    {
        var compositor = new Compositor();
        var scene = new CushtyUI.Scene.Scene();
        compositor.Apply(CompositorCommand.Viewport(800, 600, 1, 0));
        compositor.BuildScene(scene, 0);
        await Assert.That(compositor.NextDeadline(0)).IsEqualTo(double.PositiveInfinity); // opening isn't a resize

        compositor.Apply(CompositorCommand.Viewport(900, 600, 1, 5));
        compositor.Apply(CompositorCommand.Viewport(1000, 600, 1, 5.5));
        compositor.BuildScene(scene, 5.5);
        double due = compositor.NextDeadline(5.5);
        double settled = 5.5 + (WindowRoom.SettledAfter / 1000.0);
        await Assert.That(due).IsGreaterThan(settled).And.IsLessThan(settled + 1);

        int frames = 0;
        for (; frames < 10 && !double.IsPositiveInfinity(due); frames++)
        {
            compositor.CheckTimers(due);
            await Assert.That(compositor.NeedsRedraw).IsTrue();
            compositor.BuildScene(scene, due);
            due = compositor.NextDeadline(due);
        }

        await Assert.That(frames).IsEqualTo(3); // one to fit them, two for the GPU to be done with the old
    }

    [Test]
    public async Task AWindowMadeLargerAtOnceGetsTexturesThatFit()
    {
        var room = new WindowRoom();
        room.Follow(700, 500, 0);
        room.Follow(1900, 1000, 5000); // maximized
        await Assert.That(room.For(768, 1900, 16384)).IsEqualTo(1920u);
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
            ui.Box().Id(stripe + 1).Absolute(stripe * 12, 0).Size(6, Large).Fill(new ColorF(1, 1, 1));
        }

        ui.Box().Id(100).Absolute(60, 50).Size(100, 110).Radius(12).Glass(Theme.Dark.Glass);
        using (ui.Column().Id(101).Absolute(0, 110).Size(50, 50).Fill(new ColorF(1, 0, 0)).Opacity(0.5f))
        {
            ui.Box().Id(102).Size(50, 50).Fill(new ColorF(0, 0, 1));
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
