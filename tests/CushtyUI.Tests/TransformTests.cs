using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Diagnostics;
using CushtyUI.Graphics;
using CushtyUI.Hosting;
using CushtyUI.Motion;
using CushtyUI.Platform;
using CushtyUI.Text.FreeType;

namespace CushtyUI.Tests;

/// <summary>
/// Translate, scale and rotate on elements: drawing, equivalences with untransformed layouts, hit testing, motion and
/// allocations.
/// </summary>
public class TransformTests
{
    private static readonly ColorF Card = new(0.96f, 0.97f, 0.99f);
    private static readonly ColorF Ink = new(0.08f, 0.1f, 0.16f);
    private static readonly ColorF Edge = new(0.3f, 0.55f, 1f);
    private static readonly ColorF ShadowInk = new(0.05f, 0.08f, 0.15f, 0.35f);

    private static HeadlessHost Host(Action<Ui<Msg>> render, FontLibrary? fonts, int width = 400, int height = 300,
        float scale = 1, bool gpu = true) =>
        new(new SceneApp(render),
            new HeadlessOptions { Width = width, Height = height, Scale = scale, Fonts = fonts, Render = gpu });

    /// <summary>
    /// Translated, scaled, rotated and nested cards with borders, text, an icon and shadows, and a rotated card in a
    /// clipped scroller.
    /// </summary>
    private static void Scene(Ui<Msg> ui)
    {
        ui.Root.Fill(new ColorF(0.88f, 0.9f, 0.94f));
        // Translated (fractional) card.
        using (ui.Column()
            .Absolute(16, 16).Size(110, 60)
            .Fill(Card).Radius(8).Border(1, Edge)
            .Pad(8).Translate(4.5f, 3.25f))
        {
            ui.Text("Translated").FontSize(13).TextColor(Ink);
        }
        // Scaled card: its text is drawn at twice the size, sharp.
        using (ui.Column()
            .Absolute(170, 20).Size(70, 34)
            .Fill(Card).Radius(6)
            .Pad(6).Scale(1.6f).Shadow(0, 2, 6, ShadowInk))
        {
            ui.Text("Scale 1.6").FontSize(11).TextColor(Ink);
        }
        // Rotated 15° with a border, text, an icon and a shadow.
        using (ui.Row()
            .Absolute(24, 110).Size(150, 56)
            .Fill(Card).Radius(10).Border(2, Edge)
            .Pad(10).Gap(8).AlignItems(Align.Center)
            .Rotate(15).Shadow(0, 4, 12, ShadowInk))
        {
            ui.Icon(Icons.Heart).Size(24, 24).TextColor(new ColorF(0.95f, 0.3f, 0.4f));
            ui.Text("Rotated 15°").FontSize(14).TextColor(Ink);
        }
        // A quarter turn about the top-left corner.
        using (ui.Column()
            .Absolute(300, 100).Size(90, 36)
            .Fill(Edge).Radius(4)
            .Pad(8).Rotate(90).TransformOrigin(0, 0).Translate(30, 0))
        {
            ui.Text("Quarter").FontSize(12).TextColor(ColorF.White);
        }
        // Nested: a rotated card holding a scaled, counter-rotated badge.
        using (ui.Column()
            .Absolute(200, 140).Size(110, 70)
            .Fill(new ColorF(0.2f, 0.75f, 0.5f)).Radius(12)
            .Pad(10).Rotate(-20))
        using (ui.Column().Size(50, 24).Fill(Card).Radius(12).Pad(4).Scale(1.3f).Rotate(20))
        {
            ui.Text("Nest").FontSize(11).TextColor(Ink);
        }
        // Turned the other way: a gradient card holding an image and a paragraph with a link.
        using (ui.Row()
            .Absolute(206, 226).Size(180, 62)
            .LinearGradient(new ColorF(1f, 0.85f, 0.6f), new ColorF(0.95f, 0.55f, 0.65f), 90)
            .Radius(10).Pad(8).Gap(8).AlignItems(Align.Center).Rotate(-8))
        {
            ui.Image(TestImages.Photo).Size(56, 40).Radius(6).Label("Photo");
            using (ui.Paragraph().Width(96).Wrap())
            {
                ui.Span("Read ").FontSize(12).TextColor(Ink);
                ui.Span("the notes")
                    .FontSize(12).Underline().TextColor(new ColorF(0.1f, 0.25f, 0.75f))
                    .OnClick(Msg.Toggle);
            }
        }
        // A clipped scroll container whose rows are rotated: the clip cuts them.
        using (ui.Column()
            .Absolute(16, 200).Size(160, 84)
            .Fill(Scenes.Panel).Radius(8)
            .Pad(8).Gap(6).Scroll())
        {
            for (int i = 0; i < 5; i++)
            {
                ui.Box()
                    .Height(22)
                    .Fill(new ColorF(0.25f + i * 0.12f, 0.35f, 0.6f)).Radius(4).Rotate(i % 2 == 0 ? 6 : -6);
            }
        }
    }

    // Lavapipe differs from NVIDIA by 3 levels in one channel on a pixel or two where the rotated card's border and
    // shadow fringes overlap.
    private const int Tolerance = 3;

    [Test]
    [Arguments(1f)]
    [Arguments(2f)]
    public async Task TransformsMatchTheirGolden(float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = Host(Scene, fonts, scale: scale);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, Headless.GoldenAt("transforms", scale), Tolerance);
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    /// <summary>
    /// Counts pixels whose channels differ by more than <paramref name="slack"/> levels; saves both images if any do.
    /// </summary>
    private static int Differing(string name, RgbaImage first, RgbaImage second, int slack)
    {
        int differing = 0;
        for (int y = 0; y < first.Height; y++)
        {
            for (int x = 0; x < first.Width; x++)
            {
                Span<byte> firstPixel = first.Pixel(x, y), secondPixel = second.Pixel(x, y);
                for (int channel = 0; channel < 4; channel++)
                {
                    if (Math.Abs(firstPixel[channel] - secondPixel[channel]) > slack)
                    {
                        differing++;
                        break;
                    }
                }
            }
        }

        if (differing > 0)
        {
            Headless.SaveFailure(name, first, second);
        }

        return differing;
    }

    private static void Card10(Ui<Msg> ui, float x, float y)
    {
        using (ui.Row()
            .Absolute(x, y).Size(150, 50)
            .Fill(Card).Radius(8).Border(2, Edge)
            .Pad(8).Gap(6).AlignItems(Align.Center)
            .Shadow(0, 3, 10, ShadowInk))
        {
            ui.Icon(Icons.Heart).Size(20, 20).TextColor(new ColorF(0.95f, 0.3f, 0.4f));
            ui.Text("Card 0123 Ωμέγα").FontSize(13).TextColor(Ink);
        }
    }

    [Test]
    [Arguments(1, 0)]
    [Arguments(7, 3)]
    [Arguments(-5, 11)]
    public async Task AnIntegerTranslateDrawsTheSameAsMovingTheBox(int dx, int dy)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var moved = Host(ui => Card10(ui, 60 + dx, 80 + dy), fonts);
        using var translated = Host(ui =>
        {
            using (ui.Column().Absolute(60, 80).Size(150, 50).Translate(dx, dy))
            {
                Card10Inner(ui);
            }
        }, fonts);
        moved.Settle();
        translated.Settle();
        await Assert.That(Differing($"xlate{dx}_{dy}", moved.Capture(), translated.Capture(), 1)).IsEqualTo(0);
    }

    // The card's content laid out at the origin of a translated wrapper.
    private static void Card10Inner(Ui<Msg> ui) => Card10(ui, 0, 0);

    [Test]
    [Arguments(1f)]
    [Arguments(2f)]
    public async Task AQuarterTurnDrawsTheBoxWithItsSidesSwapped(float scale)
    {
        // An 80×40 box turned 90° about its centre (140, 120) covers 120..160 × 80..160: a 40×80 box there.
        static void Box(Ui<Msg> ui, float x, float y, float width, float height, float rotate) =>
            ui.Box()
                .Absolute(x, y).Size(width, height)
                .Fill(Edge).Radius(10).Border(3, Ink).Shadow(0, 0, 8, ShadowInk).Rotate(rotate);
        using var turned = Host(ui => Box(ui, 100, 100, 80, 40, 90), null, 300, 240, scale);
        using var plain = Host(ui => Box(ui, 120, 80, 40, 80, 0), null, 300, 240, scale);
        turned.Settle();
        plain.Settle();
        await Assert.That(Differing($"quarter{scale}", plain.Capture(), turned.Capture(), 1)).IsEqualTo(0);
    }

    [Test]
    public async Task ScaleTwoDrawsTheBoxLaidOutTwiceTheSize()
    {
        // 60×40 at (100, 60), centre (130, 80); doubled: 120×80 at (70, 40) with radius, border and blur doubled.
        using var scaled = Host(ui => ui.Box()
                .Absolute(100, 60).Size(60, 40)
                .Fill(Edge).Radius(8).Border(2, Ink).Shadow(0, 0, 6, ShadowInk).Scale(2),
            null, 300, 200);
        using var big = Host(ui => ui.Box()
                .Absolute(70, 40).Size(120, 80)
                .Fill(Edge).Radius(16).Border(4, Ink).Shadow(0, 0, 12, ShadowInk),
            null, 300, 200);
        scaled.Settle();
        big.Settle();
        await Assert.That(Differing("scale2", big.Capture(), scaled.Capture(), 1)).IsEqualTo(0);
    }

    [Test]
    public async Task HitTestsMatchTheInverseTransform()
    {
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1)
                .Absolute(100, 80).Size(140, 70)
                .Fill(Card).Pad(10).Rotate(30).TransformOrigin(0.25f, 0.75f))
            {
                ui.Box().Id(2).Size(50, 24).Fill(Edge).Translate(10, 5).Scale(1.5f);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 360, Height = 300, Render = false });
        host.Settle();
        int outer = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = app.Tree.FindChild(outer, 2);
        host.Compositor.TryGetBounds(outer, host.Now, out RectF outerBounds);
        host.Compositor.TryGetBounds(inner, host.Now, out RectF innerBounds);

        // The analytic window-to-local maps: rotate 30° clockwise about the origin point, then (for the inner) scale
        // 1.5 about its centre after a translate.
        Vector2 pivot = new(outerBounds.X + outerBounds.Width * 0.25f, outerBounds.Y + outerBounds.Height * 0.75f);
        Matrix3x2 outerM = Matrix3x2.CreateRotation(MathF.PI / 6, pivot);
        Vector2 ic = new(innerBounds.X + innerBounds.Width / 2, innerBounds.Y + innerBounds.Height / 2);
        Matrix3x2 innerM = Matrix3x2.CreateScale(1.5f, ic) * Matrix3x2.CreateTranslation(10, 5) * outerM;
        Matrix3x2.Invert(outerM, out Matrix3x2 outerInv);
        Matrix3x2.Invert(innerM, out Matrix3x2 innerInv);

        int checkedPoints = 0, wrong = 0, onInner = 0, onOuter = 0;
        for (float y = 0.5f; y < 300; y += 3)
        {
            for (float x = 0.5f; x < 360; x += 3)
            {
                Vector2 lo = Vector2.Transform(new Vector2(x, y), outerInv);
                Vector2 li = Vector2.Transform(new Vector2(x, y), innerInv);
                // Skip points within a hair of an edge, where float rounding can go either way.
                if (NearEdge(outerBounds, lo) || NearEdge(innerBounds, li))
                {
                    continue;
                }

                int expected = Inside(innerBounds, li) ? inner
                    : Inside(outerBounds, lo) ? outer
                    : ElementTree<Msg>.RootVisualId;
                int got = host.Snapshot.HitTest(x, y);
                checkedPoints++;
                if (expected == inner)
                {
                    onInner++;
                }
                else if (expected == outer)
                {
                    onOuter++;
                }

                if (got != expected)
                {
                    wrong++;
                }
            }
        }

        await Assert.That(onInner).IsGreaterThan(150);
        await Assert.That(onOuter).IsGreaterThan(600);
        await Assert.That(wrong).IsEqualTo(0);

        static bool Inside(RectF bounds, Vector2 point) =>
            point.X >= bounds.X && point.X < bounds.X + bounds.Width
            && point.Y >= bounds.Y && point.Y < bounds.Y + bounds.Height;
        static bool NearEdge(RectF bounds, Vector2 point) =>
            MathF.Abs(point.X - bounds.X) < 0.01f || MathF.Abs(point.X - bounds.X - bounds.Width) < 0.01f
            || MathF.Abs(point.Y - bounds.Y) < 0.01f || MathF.Abs(point.Y - bounds.Y - bounds.Height) < 0.01f;
    }

    [Test]
    public async Task AnimatedTransformsSettleToAFreshRenderThenDrawNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool turned = false;
        static void Render(Ui<Msg> ui, bool transformed)
        {
            ui.Root.Fill(new ColorF(0.88f, 0.9f, 0.94f));
            using (ui.Row()
                .Absolute(80, 90).Size(160, 54)
                .Fill(Card).Radius(10).Border(2, Edge)
                .Pad(10).Gap(8).AlignItems(Align.Center)
                .Shadow(0, 4, 12, ShadowInk)
                .Rotate(transformed ? 37 : 0).Scale(transformed ? 1.25f : 1)
                .Translate(transformed ? 12 : 0, transformed ? -6 : 0)
                .Animate(SpringSpec.Snappy))
            {
                ui.Icon(Icons.Heart).Size(22, 22).TextColor(new ColorF(0.95f, 0.3f, 0.4f));
                ui.Text("Spinning card").FontSize(14).TextColor(Ink);
            }

            using (ui.Column()
                .Absolute(60, 200).Size(90, 30)
                .Fill(Edge).Radius(6)
                .Pad(6).Scale(transformed ? 1.5f : 1).TransformOrigin(0, 0)
                .Animate(SpringSpec.Snappy))
            {
                ui.Text("Grow").FontSize(12).TextColor(ColorF.White);
            }
        }

        var app = new SceneApp(ui => Render(ui, turned));
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        turned = true;
        app.Rerender();
        int before = host.FramesRendered;
        host.Advance(0.1);
        await Assert.That(host.FramesRendered - before).IsGreaterThan(3); // it moves
        host.Settle();
        int settled = host.FramesRendered;
        host.Advance(1);
        await Assert.That(host.FramesRendered).IsEqualTo(settled); // and then draws nothing

        using var fresh = Host(ui => Render(ui, true), fonts);
        fresh.Settle();
        await Assert.That(Differing("settled", fresh.Capture(), host.Capture(), 1)).IsEqualTo(0);
    }

    // A camera worked out each frame (a slow push in, set with no spring) had its text snapped to whole pixels at every
    // frame, as if each were where it rests: the words wobbled up and down against their own page as it grew.
    [Test]
    public async Task ATransformSetEachFrameCarriesItsTextSmoothlyThenSharpens()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int step = 0;
        void Render(Ui<Msg> ui)
        {
            ui.Root.Fill(ColorF.White);
            using (ui.Column()
                .Absolute(0, 0).Size(300, 160)
                .Transform(new Transform2D(0, -step * 0.05f, 1.5f + (step * 0.001f), 1.5f + (step * 0.001f), 0))
                .TransformOrigin(0, 0).Snap())
            {
                ui.Text("Hamburg").Absolute(20, 60).FontSize(20).TextColor(ColorF.Black);
            }
        }

        var app = new SceneApp(Render);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 480, Height = 260, Fonts = fonts });
        host.Settle();
        var middles = new List<double>();
        for (step = 1; step <= 60; step++)
        {
            host.Clock.Set(host.Now + (1 / 60.0));
            app.Rerender();
            host.Pump();
            middles.Add(InkMiddle(host.Capture()));
        }

        step--;
        // The first two are the step that says it moves; the words' middle then goes by the same amount each frame.
        double each = (middles[^1] - middles[2]) / (middles.Count - 3);
        double worst = 0;
        for (int i = 3; i < middles.Count; i++)
        {
            worst = Math.Max(worst, Math.Abs(middles[i] - middles[i - 1] - each));
        }

        await Assert.That(worst).IsLessThan(0.1);

        host.Settle();
        host.Advance(0.5);
        int settled = host.FramesRendered;
        host.Advance(1);
        await Assert.That(host.FramesRendered).IsEqualTo(settled);
        using var fresh = Host(Render, fonts, 480, 260);
        fresh.Settle();
        await Assert.That(Differing("stepped", fresh.Capture(), host.Capture(), 1)).IsEqualTo(0);
    }

    // The height of the middle of the dark pixels, each counted by how dark it is.
    private static double InkMiddle(RgbaImage image)
    {
        double sum = 0, weight = 0;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                double ink = 255 - image.Pixels[((y * image.Width) + x) * 4];
                sum += ink * y;
                weight += ink;
            }
        }

        return sum / weight;
    }

    // A page zooming into place (the Gallery's Zoom transition) rested once its scale was within 0.00005 of 1. That
    // left its edges 700 px from the middle 0.035 px from where they rest, which at a sharp edge is 8 levels: the whole
    // page changed at once in the last frame, a pop after frames changing 2. Now its last frame changes no more than
    // they do.
    [Test]
    public async Task APageZoomingIntoPlaceEndsWithoutAPop()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool zoomed = false;
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(Card);
            using (ui.Column().Id(1)
                .Size(1400, 600).Pad(20).Gap(12)
                .Scale(zoomed ? 1 : 0.94f).Animate(Transition.DefaultSpring))
            {
                for (int i = 0; i < 12; i++)
                {
                    using (ui.Row().Id(i).Gap(12))
                    {
                        for (int j = 0; j < 6; j++)
                        {
                            ui.Text("Places to type").Id(j)
                                .Width(200).Height(30)
                                .Fill(Edge).Radius(4).Border(1, Ink).TextColor(Ink);
                        }
                    }
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 1440, Height = 640, Fonts = fonts });
        host.Settle();
        zoomed = true;
        app.Rerender();
        RgbaImage last = host.Capture();
        int lastChange = 0, frames = 0;
        for (int i = 0; i < 1000; i++)
        {
            int before = host.FramesRendered;
            host.Clock.Set(host.Now + 1 / 240.0);
            host.Pump();
            if (host.FramesRendered == before)
            {
                break;
            }

            RgbaImage image = host.Capture();
            lastChange = MaxChange(last, image);
            last = image;
            frames++;
        }

        await Assert.That(frames).IsGreaterThan(20);
        await Assert.That(lastChange).IsLessThanOrEqualTo(3);
    }

    private static int MaxChange(RgbaImage first, RgbaImage second)
    {
        int max = 0;
        for (int i = 0; i < first.Pixels.Length; i++)
        {
            max = Math.Max(max, Math.Abs(first.Pixels[i] - second.Pixels[i]));
        }

        return max;
    }

    // Where a spinning square's red corner piece is, as an angle about the square's centre (150, 150), in degrees.
    private static float RedAngle(RgbaImage image)
    {
        double sx = 0, sy = 0;
        int count = 0;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                Span<byte> pixel = image.Pixel(x, y);
                if (pixel[0] > 200 && pixel[1] < 80 && pixel[2] < 80)
                {
                    sx += x;
                    sy += y;
                    count++;
                }
            }
        }

        return count == 0 ? float.NaN : (float)(Math.Atan2(sy / count - 150, sx / count - 150) * 180 / Math.PI);
    }

    private static float Turned(float from, float to) => ((to - from) % 360 + 540) % 360 - 180;

    [Test]
    public async Task AHeldSpinStopsWhereItIsDrawsNothingAndGoesOnFromThere()
    {
        bool turning = true;
        var app = new SceneApp(ui =>
        {
            ui.Root.Fill(ColorF.White);
            using (ui.Column().Id(1)
                .Absolute(50, 50).Size(200, 200)
                .Fill(new ColorF(0.9f, 0.9f, 0.95f)).Spin(4, turning))
            {
                ui.Box().Id(1).Absolute(150, 80).Size(40, 40).Fill(new ColorF(1, 0, 0));
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 300 });
        host.Settle();
        host.Advance(1);
        int spinner = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        float angle = RedAngle(host.Capture());

        // Held: it stays where it was, a frame's turn at most, and draws nothing more.
        turning = false;
        app.Rerender();
        host.Pump();
        float held = RedAngle(host.Capture());
        await Assert.That(Math.Abs(Turned(angle, held))).IsLessThan(3f);
        int frames = host.FramesRendered;
        host.Advance(2);
        await Assert.That(host.FramesRendered).IsEqualTo(frames);
        await Assert.That(RedAngle(host.Capture())).IsEqualTo(held).Within(0.01f);
        // It is the same element, not a new one fading in over the old (as starting or stopping a spin makes it).
        await Assert.That(app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1)).IsEqualTo(spinner);

        // Turning again, it goes on from there: a quarter turn a second, not from where the clock would have put it.
        turning = true;
        app.Rerender();
        host.Pump();
        await Assert.That(Math.Abs(Turned(held, RedAngle(host.Capture())))).IsLessThan(3f);
        host.Advance(1);
        await Assert.That(Turned(held, RedAngle(host.Capture()))).IsEqualTo(90f).Within(4f);
        await Assert.That(host.FramesRendered).IsGreaterThan(frames + 30);
    }

    [Test]
    public async Task ACardMovingUnderAStillPointerBecomesHovered()
    {
        bool moved = false, turned = false;
        var app = new SceneApp(ui =>
        {
            ui.Box().Id(1)
                .Absolute(20, 20).Size(80, 50)
                .Fill(Card).HoverFill(Edge).Translate(moved ? 160 : 0, 0).Animate(SpringSpec.Snappy);
            ui.Box().Id(2).Absolute(20, 120).Size(80, 50).Fill(Card).HoverFill(Edge).Rotate(turned ? 90 : 0);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 200, Render = false });
        host.Settle();
        int slider = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
        int turner = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 2);
        host.PointerMove(220, 45);
        host.Pump();
        await Assert.That(app.Tree.HoveredVisualId).IsNotEqualTo(slider);
        moved = true;
        app.Rerender();
        host.Settle();
        await Assert.That(app.Tree.HoveredVisualId).IsEqualTo(slider); // it slid under the pointer (animated)

        // The other card turns a quarter about its centre (60, 145), snapped: (60, 110) is above it before and inside
        // after.
        host.PointerMove(60, 110);
        host.Pump();
        await Assert.That(app.Tree.HoveredVisualId).IsNotEqualTo(turner);
        turned = true;
        app.Rerender();
        host.Settle();
        await Assert.That(app.Tree.HoveredVisualId).IsEqualTo(turner);
    }

    [Test]
    public async Task ARotatedSliderFollowsThePointerAlongItsTrack()
    {
        var state = new SliderState(0, 100, 0);
        var app = new SceneApp(ui =>
        {
            // A 200 px slider turned to run bottom-to-top: its track is vertical on screen, around x = 150.
            using (ui.Column().Absolute(50, 140).Size(200, 24).Rotate(-90))
            {
                ui.Slider(state, Msg.Toggle).Width(200);
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 300, Render = false });
        host.Settle();
        // The box's centre (150, 152) stays put; its left end (value 0) is now at the bottom, y ≈ 252, its right end at
        // y ≈ 52.
        host.PointerDown(150, 152);
        host.Pump();
        await Assert.That(state.Value).IsBetween(45f, 55f);
        host.Post(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = 150, Y = 92 });
        host.Pump();
        await Assert.That(state.Value).IsBetween(75f, 85f);
        host.Post(new PlatformEvent { Kind = PlatformEventKind.PointerMove, X = 170, Y = 400 });
        host.Pump();
        await Assert.That(state.Value).IsEqualTo(0f);
        host.PointerUp(150, 400);
    }

    private static long Measure(HeadlessHost host, Action act)
    {
        using var _ = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        act();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task OneHundredAnimatingCardsAllocateNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        int phase = 0;
        var app = new SceneApp(ui =>
        {
            ui.Root.Pad(4);
            using (ui.Row().Wrap().Gap(4))
            {
                for (int i = 0; i < 100; i++)
                {
                    using (ui.Column().Id(i)
                        .Size(56, 40)
                        .Fill(Card).Radius(6).Border(1, Edge).Pad(4).Shadow(0, 2, 4, ShadowInk)
                        .Rotate(((phase + i) % 3 - 1) * 12).Scale((phase + i) % 2 == 0 ? 1 : 0.85f)
                        .Animate(SpringSpec.Snappy))
                    {
                        ui.Text("Card").FontSize(11).TextColor(Ink);
                    }
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 640, Height = 360, Fonts = fonts });
        host.Settle();
        long worst = 0;
        int frames = host.FramesRendered;
        for (int round = 0; round < 8; round++)
        {
            long bytes = Measure(host, () =>
            {
                phase++;
                app.Rerender();
                for (int frame = 0; frame < 20; frame++)
                {
                    host.Clock.Set(host.Now + 1.0 / 60);
                    host.Pump();
                }
            });
            if (round >= 3)
            {
                worst = Math.Max(worst, bytes);
            }
        }

        await Assert.That(host.FramesRendered - frames).IsGreaterThan(120);
        await Allocations.AssertNone(worst);
    }

    [Test, NotInParallel] // allocation counters, in a no-GC region
    public async Task ScrollingATransformedListAllocatesNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Id(1).Grow().Pad(20))
            using (var list = ui.Column().Id(2).Grow().Rotate(4).Scale(0.9f).Virtualize(400, 40))
            {
                foreach (int row in list.RowsOnScreen)
                {
                    using (ui.Row().Id(row)
                        .Height(40).Pad(6).Gap(6).AlignItems(Align.Center)
                        .Translate(row % 3 * 4, 0))
                    {
                        ui.Icon(Icons.Heart).Size(18, 18).TextColor(Edge);
                        ui.Text($"Row {row}").FontSize(13);
                    }
                }
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 300, Fonts = fonts });
        host.Settle();
        long worst = 0;
        for (int i = 0; i < 480; i++)
        {
            long bytes = Measure(host, () =>
            {
                host.Wheel(150, 150, 0, (i / 120) % 2 == 0 ? 40 : -40);
                host.Clock.Set(host.Now + 1.0 / 60);
                host.Pump();
            });
            if (i >= 240)
            {
                worst = Math.Max(worst, bytes);
            }
        }

        await Allocations.AssertNone(worst);
    }
}
