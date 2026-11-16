using System.Numerics;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

/// <summary>A UiApp whose render and update are supplied by the test.</summary>
internal sealed class SceneApp(Action<Ui<Msg>> render, Action<Msg>? update = null) : UiApp<Msg>
{
    protected override void Render(Ui<Msg> ui) => render(ui);
    protected override void Update(UiContext ui, Msg message) => update?.Invoke(message);
    public new ElementTree<Msg> Tree => base.Tree;
    public void Rerender() => Invalidate();
}

internal static class Scenes
{
    public static readonly ColorF Panel = new(0.13f, 0.14f, 0.17f);
    public static readonly ColorF Accent = new(0.30f, 0.55f, 1f);

    /// <summary>Rounded boxes, borders, opacity, a clipped scroll container and nested clipping.</summary>
    public static void Shapes(Ui<Msg> ui) => Shapes(ui, 0, 0);

    public static void Shapes(Ui<Msg> ui, float dx, float dy)
    {
        ui.Root.Padding(new Edges(16 + dx, 16 + dy, 16, 16)).Gap(12);
        using (ui.Row().Gap(12).Begin())
        {
            ui.Box().Size(60, 60).Fill(Accent);
            ui.Box().Size(60, 60).Fill(Accent).Radius(12);
            ui.Box().Size(60, 60).Fill(Panel).Radius(30).Border(3, new ColorF(1, 0.6f, 0.2f));
            ui.Box().Size(60, 60).Fill(new ColorF(0.2f, 0.85f, 0.4f)).Opacity(0.5f).Radius(6);
            ui.Box().Size(61.5f, 33.25f).Fill(new ColorF(0.9f, 0.3f, 0.3f)).Radius(4); // fractional size
        }
        using (ui.Column().Key(1).Width(200).Height(90).Fill(Panel).Radius(8).Padding(8).Gap(6).Scroll().Begin())
            for (int i = 0; i < 6; i++)
                ui.Box().Height(24).Fill(new ColorF(0.25f + i * 0.1f, 0.3f, 0.5f)).Radius(4);
    }

    /// <summary>Drop shadows (blur, offset, spread, none-blur, on a translucent card) and linear and radial gradients.</summary>
    public static void Effects(Ui<Msg> ui) => Effects(ui, 0, 0);

    public static void Effects(Ui<Msg> ui, float dx, float dy)
    {
        ui.Root.Padding(new Edges(24 + dx, 24 + dy, 24, 24)).Gap(28).Fill(new ColorF(0.93f, 0.94f, 0.96f));
        var ink = new ColorF(0.05f, 0.08f, 0.15f, 0.35f);
        using (ui.Row().Gap(28).Begin())
        {
            ui.Box().Size(70, 60).Fill(ColorF.White).Radius(10).Shadow(0, 4, 16, ink);
            ui.Box().Size(70, 60).Fill(ColorF.White).Radius(2).Shadow(6, 6, 0, ink);
            ui.Box().Size(70, 60).Fill(ColorF.White).Radius(30).Shadow(0, 0, 8, new ColorF(0.3f, 0.55f, 1f, 0.8f), 4);
            ui.Box().Size(70, 60).Fill(new ColorF(1, 1, 1, 0.3f)).Radius(10).Shadow(0, 8, 24, ink); // no shadow under it
        }
        using (ui.Row().Gap(28).Begin())
        {
            ui.Box().Size(70, 60).LinearGradient(new ColorF(0.30f, 0.55f, 1f), new ColorF(0.55f, 0.2f, 0.85f)).Radius(10);
            ui.Box().Size(70, 60).LinearGradient(new ColorF(1f, 0.6f, 0.2f), new ColorF(0.9f, 0.2f, 0.4f, 0f), 90);
            ui.Box().Size(70, 60).RadialGradient(ColorF.White, new ColorF(0.2f, 0.7f, 0.5f)).Radius(30).Border(2, new ColorF(0.1f, 0.4f, 0.3f));
            ui.Box().Size(70, 60).LinearGradient(new ColorF(0.13f, 0.14f, 0.17f), new ColorF(0.25f, 0.27f, 0.33f), 45).Radius(8)
                .Shadow(0, 6, 12, ink);
        }
    }

    /// <summary>Labels at several sizes and weights, a wrapped paragraph and an ellipsis.</summary>
    public static void Text(Ui<Msg> ui) => Text(ui, 0, 0);

    public static void Text(Ui<Msg> ui, float dx, float dy)
    {
        ui.Root.Padding(new Edges(16 + dx, 16 + dy, 16, 16)).Gap(8);
        ui.Text("Headless golden — Quick brown fox 0123456789").FontSize(12);
        ui.Text("Headless golden — Quick brown fox 0123456789");
        ui.Text("Semibold 20 px: Ωμέγα Кириллица").FontSize(20).Bold();
        ui.Text("A wrapped paragraph that runs over several lines because the box it sits in is only two hundred and sixty pixels wide.")
            .Width(260).Wrap();
        ui.Text("An ellipsis cuts this long single line off at the end of its box").Width(220).Ellipsis()
            .TextColor(new ColorF(0.7f, 0.75f, 0.85f));
    }

    /// <summary>Paragraphs of styled runs: sizes, weights, italic, colours, lines, a wrapped link, right to left in left to right.</summary>
    public static void RichText(Ui<Msg> ui)
    {
        ui.Root.Padding(16).Gap(12).Selectable();
        var link = new ColorF(0.45f, 0.7f, 1f);
        using (ui.Paragraph().Width(360).Wrap().Begin())
        {
            ui.Span("Mixed ");
            ui.Span("large bold ").FontSize(24).Bold();
            ui.Span("italic ").Italic();
            ui.Span("bold italic ").Bold().Italic();
            ui.Span("small ").FontSize(10);
            ui.Span("coloured").TextColor(new ColorF(1f, 0.6f, 0.3f));
            ui.Span(" and ");
            ui.Span("struck out").Strikethrough();
            ui.Span(" on one baseline.");
        }
        using (ui.Paragraph().Width(260).Wrap().Begin())
        {
            ui.Span("A paragraph with ");
            ui.Span("an inline link that wraps onto the next line").Underline().TextColor(link).OnClick(Msg.Toggle)
                .Fill(new ColorF(0.3f, 0.5f, 1f, 0.18f)).Radius(3);
            ui.Span(" followed by plain text.");
        }
        using (ui.Paragraph().Width(360).FontSize(16).Begin())
        {
            ui.Span("Hebrew ");
            ui.Span("שלום ").Bold();
            ui.Span("עולם").Underline().TextColor(link);
            ui.Span(" inside English.");
        }
        ui.Text("A label after the paragraphs").Key(20);
        ui.Text("and another label below it").Key(21);
    }

    /// <summary>
    /// Selects from inside the second paragraph to inside the last label: across a wrapped link, the right-to-left
    /// paragraph and a label, as a drag does.
    /// </summary>
    public static void SelectAcrossRichText(HeadlessHost host, SceneApp app)
    {
        host.Settle();
        int from = app.Tree.ChildAt(ElementTree<Msg>.RootVisualId, 1), to = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 21);
        Vector2 a = PointAt(host, app, from, 6), b = PointAt(host, app, to, 7);
        host.DragTo(a.X, a.Y, b.X, b.Y);
        host.PointerMove(390, 290); // off the text, so nothing shows hover
        host.Settle();
    }

    private static Vector2 PointAt(HeadlessHost host, SceneApp app, int visual, int i)
    {
        host.Compositor.TryGetBounds(visual, host.Now, out RectF r);
        Text.TextLayout layout = app.Tree.GetTextLayout(visual)!;
        int line = layout.LineOf(i);
        return new Vector2(r.X + layout.CaretX(i, line), r.Y + layout.Lines[line].Top + layout.Lines[line].Height / 2);
    }

    public static readonly SliderState Volume = new(0, 100, 35);
    public static readonly TextEditor Field = new("Typed text");
    public static readonly TextEditor Empty = new();

    /// <summary>The controls in a fixed state.</summary>
    public static void Controls(Ui<Msg> ui)
    {
        ui.Root.Padding(16).Gap(10);
        ui.Checkbox(true, Msg.Toggle, "Checked box").Key(1);
        ui.Checkbox(false, Msg.Toggle, "Unchecked box").Key(2);
        ui.Switch(true, Msg.Toggle, "Switch on").Key(3);
        ui.Switch(false, Msg.Toggle, "Switch off").Key(4);
        ui.Slider(Volume, Msg.Inner).Key(5).Width(240);
        ui.TextField(Field).Key(6).Width(240);
        ui.TextField(Empty, "Placeholder").Key(7).Width(240);
    }
}

public class HeadlessTests
{
    private static HeadlessHost Host(Action<Ui<Msg>> render, FontLibrary? fonts, int w = 400, int h = 300, float scale = 1, bool gpu = true) =>
        new(new SceneApp(render), new HeadlessOptions { Width = w, Height = h, Scale = scale, Fonts = fonts, Render = gpu });

    [Test]
    public async Task ShapesMatchTheirGolden()
    {
        using var host = Host(Scenes.Shapes, null);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "shapes");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task ShadowsAndGradientsMatchTheirGolden()
    {
        using var host = Host(Scenes.Effects, null, 420, 220);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "effects");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task TextMatchesItsGolden()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = Host(Scenes.Text, fonts);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "text");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task RichTextMatchesItsGolden()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Scenes.RichText);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        Scenes.SelectAcrossRichText(host, app);
        ImageDiff diff = Headless.CheckGolden(host, "rich-text");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task RichTextAtScaleTwoMatchesItsGolden()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(Scenes.RichText);
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Scale = 2, Fonts = fonts });
        Scenes.SelectAcrossRichText(host, app);
        ImageDiff diff = Headless.CheckGolden(host, "rich-text@2x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task TextAtScaleOneAndAHalfMatchesItsGolden()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = Host(Scenes.Text, fonts, scale: 1.5f);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "text@1.5x");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    [Test]
    public async Task ControlsMatchTheirGolden()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = Host(Scenes.Controls, fonts);
        host.Settle();
        ImageDiff diff = Headless.CheckGolden(host, "controls");
        await Assert.That(diff.ToString()).IsEqualTo(diff.Within ? diff.ToString() : "match");
    }

    // Metamorphic checks: properties that hold without any golden.

    [Test]
    [Arguments(7, 5)]
    [Arguments(-3, 11)]
    public async Task AnIntegerTranslationMovesTheImageUnchanged(int dx, int dy)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        void Both(Ui<Msg> ui, float ox, float oy)
        {
            Scenes.Shapes(ui, ox, oy);
            using (ui.Box().Absolute(220, 120).Begin()) // text drawn over the shapes' empty corner
                ui.Text("Translated text 0123 Ωμέγα").FontSize(13);
        }
        using var a = Host(ui => Both(ui, 0, 0), fonts);
        using var b = Host(ui => Both(ui, dx, dy), fonts);
        a.Settle();
        b.Settle();
        RgbaImage ia = a.Capture(), ib = b.Capture();
        int compared = 0, differing = 0;
        // Compare the region that is inside both images after the shift.
        for (int y = Math.Max(0, -dy); y < ia.Height - Math.Max(0, dy); y++)
            for (int x = Math.Max(0, -dx); x < ia.Width - Math.Max(0, dx); x++)
            {
                compared++;
                // One level of slack: lavapipe's fills vary by 1 with position; a geometry change is far larger.
                Span<byte> p = ia.Pixel(x, y), q = ib.Pixel(x + dx, y + dy);
                for (int c = 0; c < 4; c++)
                    if (Math.Abs(p[c] - q[c]) > 1) { differing++; break; }
            }
        if (differing > 0) Headless.SaveFailure($"translate{dx}_{dy}", ia, ib);
        await Assert.That(compared).IsGreaterThan(90_000);
        await Assert.That(differing).IsEqualTo(0);
    }

    [Test]
    public async Task ZeroOpacityDrawsChangeNothing()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var plain = Host(Scenes.Controls, fonts);
        using var covered = Host(ui =>
        {
            Scenes.Controls(ui);
            using (ui.Box().Absolute(0, 0).Size(400, 300).Fill(new ColorF(1, 0, 0)).Opacity(0).Begin())
                ui.Text("invisible").FontSize(40);
            ui.Box().Absolute(10, 10).Size(200, 100).Fill(new ColorF(0, 1, 0)).Opacity(0);
        }, fonts);
        plain.Settle();
        covered.Settle();
        RgbaImage ip = plain.Capture(), ic = covered.Capture();
        ImageDiff diff = ImageDiff.Compare(ip, ic, tolerance: 0);
        if (diff.MaxDelta > 0) Headless.SaveFailure("zero-opacity", ip, ic);
        await Assert.That(diff.MaxDelta).IsEqualTo(0);
    }

    [Test]
    public async Task AOnePixelMoveFailsTheGolden()
    {
        // The comparison must be sensitive enough to catch a geometry bug, not only a broken renderer.
        using var host = Host(ui => Scenes.Shapes(ui, 1, 0), null);
        host.Settle();
        RgbaImage golden = Png.Load(Path.Combine(GoldenPath, "shapes.png"));
        ImageDiff diff = ImageDiff.Compare(golden, host.Capture(), tolerance: 2);
        await Assert.That(diff.Within).IsFalse();
        await Assert.That(diff.PixelsOverTolerance).IsGreaterThan(100);
    }

    [Test]
    public async Task ControlsUnderAnInvisibleGroupTakeNoClicks()
    {
        bool hidden = true;
        int toggles = 0;
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(16);
            using (ui.Column().Opacity(hidden ? 0 : 1).Animate(GpuCs.Motion.SpringSpec.Snappy).Begin())
                ui.Checkbox(false, Msg.Toggle, "Hidden box").Key(1);
        }, m => { if (m == Msg.Toggle) toggles++; });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 300, Height = 100, Render = false });
        host.Settle();
        host.Click(26, 26);
        await Assert.That(toggles).IsEqualTo(0);
        hidden = false;
        app.Rerender();
        host.PointerMove(200, 80); // invalidation takes effect after the next event
        host.Settle();
        host.Click(26, 26);
        await Assert.That(toggles).IsEqualTo(1);
    }

    private static string GoldenPath => Headless.GoldenDir();

    [Test]
    [NotInParallel] // allocation counters
    public async Task HeadlessFramesAllocateNothingOnceWarm()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        bool on = false;
        int toggles = 0;
        var app = new SceneApp(ui =>
        {
            ui.Root.Padding(16).Gap(10);
            ui.Checkbox(on, Msg.Toggle, "Grow").Key(1);
            ui.Box().Key(2).Size(on ? 300 : 40, 40).Fill(Scenes.Accent).Radius(8).Animate(GpuCs.Motion.SpringSpec.Snappy);
            ui.Text(on ? "Wide" : "Narrow").Key(3);
        }, m => { if (m == Msg.Toggle) { on = !on; toggles++; } });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 200, Fonts = fonts });
        host.Settle();
        long worst = 0;
        int frames = 0;
        for (int round = 0; round < 6; round++)
        {
            host.Click(26, 26);
            int start = host.FramesRendered;
            for (int i = 0; i < 60; i++)
            {
                host.Clock.Set(host.Now + 1.0 / 60);
                host.Pump();
                if (round >= 2 && host.FramesRendered > start + i) worst = Math.Max(worst, host.LastFrameAllocatedBytes);
            }
            frames += host.FramesRendered - start;
        }
        await Assert.That(toggles).IsEqualTo(6);
        await Assert.That(frames).IsGreaterThan(60);
        await Allocations.AssertNone(worst);
    }
}
