using GpuCs.Diagnostics;
using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Monospace shaper: every char is one glyph (its code point) with advance size/2.</summary>
internal sealed class FakeShaper : ITextShaper
{
    public int ShapeCalls;

    public FontMetrics GetMetrics(FontId font, float size) => new(size * 0.8f, size * 0.2f, 0);

    public int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs)
    {
        ShapeCalls++;
        if (glyphs.Length < text.Length) glyphs = new ShapedGlyph[text.Length * 2];
        for (int i = 0; i < text.Length; i++)
            glyphs[i] = new ShapedGlyph { Glyph = text[i], X = i * size * 0.5f, Advance = size * 0.5f, Cluster = i };
        return text.Length;
    }
}

/// <summary>Solid boxes, sized from the pixel size (spaces are empty).</summary>
internal sealed class FakeRasterizer : IGlyphRasterizer
{
    private byte[] _pixels = new byte[64 * 64];
    public int Calls;
    public int Growths { get; private set; }

    /// <summary>
    /// Glyph ids at or above this come back as colour (BGRA) images, like emoji, and so do surrogates
    /// (FakeShaper's glyphs for an emoji).
    /// </summary>
    public const uint FirstColorGlyph = 0x1F000;

    public bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)
    {
        Calls++;
        int w = glyph == ' ' ? 0 : Math.Max(1, (int)(pixelSize * 0.4f)), h = glyph == ' ' ? 0 : (int)(pixelSize * 0.7f);
        bool color = glyph >= FirstColorGlyph || char.IsSurrogate((char)glyph);
        int bpp = color ? 4 : 1;
        if (_pixels.Length < w * h * bpp) { _pixels = new byte[w * h * bpp]; Growths++; }
        Array.Fill(_pixels, (byte)255);
        image = new GlyphImage(_pixels.AsSpan(0, w * h * bpp), w, h, w * bpp, 0, h, color);
        return true;
    }
}

public class TextLayoutTests
{
    private static readonly FakeShaper Shaper = new();

    private static TextStyle Style(bool wrap = false, bool ellipsis = false, TextAlign align = TextAlign.Start) =>
        new() { Size = 10, Wrap = wrap, Ellipsis = ellipsis, Align = align };

    [Test]
    public async Task WrapsAtSpacesAndIgnoresTrailingSpaceWidth()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "aaaa bbbb cc", Style(wrap: true), wrapWidth: 50); // 5 px per char
        await Assert.That(layout.LineCount).IsEqualTo(2);
        await Assert.That(layout.Lines[0].Width).IsEqualTo(45f);   // "aaaa bbbb" without the trailing space
        await Assert.That(layout.Lines[1].Width).IsEqualTo(10f);   // "cc"
        await Assert.That(layout.Height).IsEqualTo(20f);           // 2 lines × (8 + 2)
        await Assert.That(layout.Width).IsEqualTo(45f);
    }

    [Test]
    public async Task BreaksLongWordsAndHardNewlines()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "abcdefghij\nxy", Style(wrap: true), wrapWidth: 20);
        await Assert.That(layout.LineCount).IsEqualTo(4); // abcd / efgh / ij / xy
        await Assert.That(layout.Glyphs.Length).IsEqualTo(12);
    }

    [Test]
    public async Task EllipsisTruncatesToTheBox()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "abcdefghij", Style(ellipsis: true), 0);
        var output = new LayoutGlyph[4];
        int n = layout.Place(Shaper, contentWidth: 30, contentHeight: 10, ref output);
        // 30 px holds the ellipsis (5) plus 5 glyphs of 5 px.
        await Assert.That(n).IsEqualTo(6);
        await Assert.That(output[5].Glyph).IsEqualTo((uint)'…');
        await Assert.That(output[5].X + output[5].Advance).IsLessThanOrEqualTo(30f);
    }

    [Test]
    public async Task AlignmentAndVerticalCentring()
    {
        var layout = new TextLayout();
        layout.Layout(Shaper, "ab", Style(align: TextAlign.Center), 0);
        var output = new LayoutGlyph[4];
        layout.Place(Shaper, contentWidth: 100, contentHeight: 30, ref output);
        await Assert.That(output[0].X).IsEqualTo(45f);   // (100 - 10) / 2
        await Assert.That(output[0].Y).IsEqualTo(18f);   // baseline 8 + (30 - 10) / 2
    }

    [Test]
    public async Task UnchangedInputsNeedNoLayout()
    {
        var layout = new TextLayout();
        TextStyle style = Style();
        layout.Layout(Shaper, "hello", style, 0);
        await Assert.That(layout.NeedsLayout("hello", style, 0)).IsFalse();
        await Assert.That(layout.NeedsLayout("hellp", style, 0)).IsTrue();
        await Assert.That(layout.NeedsLayout("hello", style with { Size = 11 }, 0)).IsTrue();
    }
}

internal sealed class RecordingSink : ICompositorSink
{
    public readonly Compositor Compositor;
    public int Commands, TextRuns, Glyphs, Scrolls, Reveals;
    public CompositorCommand LastTextColor, LastBorderWidth;

    public RecordingSink(GlyphCache? cache = null) => Compositor = new Compositor(cache);

    private readonly int[] _byKind = new int[64];

    /// <summary>Commands of this kind sent so far.</summary>
    public int Count(CommandKind kind) => _byKind[(int)kind];

    public void Send(in CompositorCommand c)
    {
        Compositor.Apply(c);
        Commands++;
        _byKind[(int)c.Kind]++;
        switch (c.Kind)
        {
            case CommandKind.SetText: TextRuns++; break;
            case CommandKind.TextGlyph: Glyphs++; break;
            case CommandKind.ScrollBy: Scrolls++; break;
            case CommandKind.ScrollIntoView: Reveals++; break;
            case CommandKind.SetProperty when c.Property == VisualProperty.TextColor: LastTextColor = c; break;
            case CommandKind.SetProperty when c.Property == VisualProperty.BorderWidth: LastBorderWidth = c; break;
        }
    }

    public void Reset() { Commands = TextRuns = Glyphs = Scrolls = Reveals = 0; Array.Clear(_byKind); }
}

public class TextTreeTests
{
    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, RecordingSink Sink) Make(GlyphCache? cache = null)
    {
        var sink = new RecordingSink(cache);
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        return (new ElementTree<Msg>(sink) { Shaper = new FakeShaper() }, new Ui<Msg>(), sink);
    }

    [Test]
    public async Task TextMeasuresToItsShapedSizePlusPadding()
    {
        var (tree, ui, _) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        ui.Text("hello").FontSize(10).Padding(4);
        tree.Update(ui, 0);
        RectF r = tree.LayoutRect(tree.ChildAt(ElementTree<Msg>.RootVisualId, 0));
        await Assert.That(r.Width).IsEqualTo(25f + 8);  // 5 chars × 5 px + padding
        await Assert.That(r.Height).IsEqualTo(10f + 8); // one 10 px line + padding
    }

    private static void RenderLabels(Ui<Msg> ui, int count, int changing)
    {
        ui.Reset(400, 300);
        for (int i = 0; i < 20; i++) ui.Text("static label").Key(i);
        ui.Text($"{count} items, {changing:D3} changed").Key(100);
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task UnchangedLabelsReRenderWithoutAllocatingOrSending()
    {
        var (tree, ui, sink) = Make();
        RenderLabels(ui, 5, 1);
        tree.Update(ui, 0);
        RenderLabels(ui, 5, 1);
        tree.Update(ui, 1); // warm

        sink.Reset();
        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++)
        {
            RenderLabels(ui, 5, 1);
            tree.Update(ui, 2 + i);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Allocations.AssertNone(allocated);
        await Assert.That(sink.Commands).IsEqualTo(0);
    }

    [Test]
    public async Task ChangedLabelResendsOnlyItsOwnGlyphs()
    {
        var (tree, ui, sink) = Make();
        RenderLabels(ui, 5, 1);
        tree.Update(ui, 0);
        sink.Reset();
        RenderLabels(ui, 6, 1);
        tree.Update(ui, 1);
        await Assert.That(sink.TextRuns).IsEqualTo(1);
        await Assert.That(sink.Glyphs).IsEqualTo("6 items, 001 changed".Length);
    }

    [Test]
    public async Task TextColourAnimatesOnAnimatedElements()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        ColorF colour = ColorF.White;
        var app = new SceneApp(ui =>
        {
            ui.Text("MMMM").Key(1).FontSize(40).TextColor(colour).Animate(SpringSpec.Snappy);
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        int white = GreenOfTheText(host);
        colour = new ColorF(1, 0, 0);
        app.Rerender();
        host.Advance(0.03);
        int mid = GreenOfTheText(host);
        host.Settle();
        int red = GreenOfTheText(host);

        // White to red takes the green out: drawn part way through, the text is pink.
        string seen = $"green {white}, then {mid}, then {red}";
        await Assert.That(white).IsGreaterThan(200).Because(seen);
        await Assert.That(red).IsLessThan(40).Because(seen);
        await Assert.That(mid).IsLessThan(white - 20).And.IsGreaterThan(red + 20).Because(seen);
    }

    // The most green in the text's pixels that are red enough to be ink, not the dark background.
    private static int GreenOfTheText(HeadlessHost host)
    {
        RectF text = host.Find("MMMM", Role.Text).Bounds;
        RgbaImage image = host.Capture();
        int green = 0;
        for (int y = (int)text.Y; y < (int)text.Bottom; y++)
        {
            for (int x = (int)text.X; x < (int)text.Right; x++)
            {
                Span<byte> pixel = image.Pixel(x, y);
                if (pixel[0] > 200)
                {
                    green = Math.Max(green, pixel[1]);
                }
            }
        }

        return green;
    }

    [Test]
    public async Task AnimatedFontSizeRasterizesBucketsThenSettlesSharp()
    {
        // An app growing a paragraph from 12 to 48 px over 0.5 s, one size per 240 Hz frame.
        var raster = new FakeRasterizer();
        var cache = new GlyphCache(raster, 256, 1024);
        var (tree, ui, sink) = Make(cache);
        const string text = "the quick brown fox jumps over the lazy dog";
        var scene = new SceneT();
        double t = 0;
        for (int frame = 0; frame <= 120; frame++)
        {
            t = frame / 240.0;
            ui.Reset(400, 300);
            ui.Text(text).FontSize(12 + 36 * frame / 120f);
            tree.Update(ui, t);
            sink.Compositor.BuildScene(scene, t);
        }
        Console.WriteLine($"[font-size animation] rasterizations {raster.Calls}, resets {cache.Resets}, glyphs cached {cache.GlyphCount}");
        await Assert.That(cache.Resets).IsEqualTo(0);
        await Assert.That(raster.Calls).IsLessThan(700);

        // Still moving: drawn from a bucket, scaled and unsnapped.
        int scaled = 0;
        foreach (ref readonly QuadPrimitive q in scene.Quads) if (q.Kind == QuadPrimitive.KindGlyph && q.GlyphScale != 0) scaled++;
        await Assert.That(scaled).IsGreaterThan(0);

        // Once it stops, one more frame comes due and draws every glyph at its exact size.
        double due = sink.Compositor.NextDeadline(t);
        await Assert.That(due).IsLessThanOrEqualTo(t + Compositor.FontSizeSettle + 1e-9);
        sink.Compositor.CheckTimers(due);
        await Assert.That(sink.Compositor.NeedsRedraw).IsTrue();
        sink.Compositor.BuildScene(scene, due);
        int unsharp = 0;
        foreach (ref readonly QuadPrimitive q in scene.Quads) if (q.Kind == QuadPrimitive.KindGlyph && q.GlyphScale != 0) unsharp++;
        await Assert.That(unsharp).IsEqualTo(0);
        await Assert.That(sink.Compositor.NextDeadline(due)).IsEqualTo(double.PositiveInfinity);
    }

    [Test]
    public async Task AOneOffFontSizeChangeDrawsSharpAtOnce()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 256, 1024);
        var (tree, ui, sink) = Make(cache);
        var scene = new SceneT();
        ui.Reset(400, 300); ui.Text("abc").FontSize(14); tree.Update(ui, 0); sink.Compositor.BuildScene(scene, 0);
        ui.Reset(400, 300); ui.Text("abc").FontSize(18); tree.Update(ui, 5); sink.Compositor.BuildScene(scene, 5);
        int unsharp = 0;
        foreach (ref readonly QuadPrimitive q in scene.Quads) if (q.Kind == QuadPrimitive.KindGlyph && q.GlyphScale != 0) unsharp++;
        await Assert.That(unsharp).IsEqualTo(0);
        await Assert.That(sink.Compositor.NextDeadline(5)).IsEqualTo(double.PositiveInfinity);
    }

    [Test]
    public async Task CompositorEmitsGlyphQuadsFromTheAtlas()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128);
        var (tree, ui, sink) = Make(cache);
        ui.Reset(400, 300);
        ui.Text("ab ab").FontSize(20);
        tree.Update(ui, 0);
        var scene = new SceneT();
        sink.Compositor.BuildScene(scene, 0);
        await Assert.That(sink.Compositor.LastGlyphCount).IsEqualTo(4); // the space has no bitmap
        int glyphQuads = 0;
        foreach (ref readonly QuadPrimitive q in scene.Quads) if (q.Kind == QuadPrimitive.KindGlyph) glyphQuads++;
        await Assert.That(glyphQuads).IsEqualTo(4);
        await Assert.That(cache.GlyphCount).IsGreaterThanOrEqualTo(2);
    }

    [Test]
    public async Task AGlyphLargerThanTheAtlasIsDroppedWithoutClearing()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128);
        GlyphEntry a = cache.Get(FontId.Regular, 'a', 20, 0);
        // 400 px: 160×280 texels, more than a 128² page can ever hold.
        GlyphEntry huge = cache.Get(FontId.Regular, 'b', 400, 0);
        await Assert.That(huge.Width).IsEqualTo((ushort)0);
        await Assert.That(cache.Oversized).IsEqualTo(1);
        await Assert.That(cache.Resets).IsEqualTo(0);
        await Assert.That(cache.Get(FontId.Regular, 'a', 20, 0)).IsEqualTo(a); // still cached, atlas intact
        cache.Get(FontId.Regular, 'b', 400, 0);
        await Assert.That(cache.Oversized).IsEqualTo(1); // the miss is cached too
    }

    [Test]
    public async Task OnlyTheUsedRowsOfAnAtlasPageHoldGlyphs()
    {
        // A recreated texture (growth, clear, device loss) is uploaded only down to UsedHeight; nothing
        // below it may be non-zero.
        var cache = new GlyphCache(new FakeRasterizer(), 64, 256);
        await Assert.That(cache.Gray.UsedHeight).IsEqualTo(0);
        cache.Get(FontId.Regular, 'a', 20, 0); // 8×14 texels plus padding
        await Assert.That(cache.Gray.UsedHeight).IsEqualTo(15);
        int version = cache.Gray.Version;
        for (uint g = 'a'; g < 'a' + 60; g++) cache.Get(FontId.Regular, g, 20 + g % 7, (int)(g % 4));
        await Assert.That(cache.Gray.Version).IsNotEqualTo(version); // it grew
        await Assert.That(cache.Resets).IsEqualTo(0);
        AtlasPage page = cache.Gray;
        int lastInk = -1;
        for (int y = 0; y < page.Size; y++)
            for (int x = 0; x < page.Size; x++)
                if (page.Pixels[y * page.Size + x] != 0) lastInk = y;
        await Assert.That(lastInk).IsLessThan(page.UsedHeight);
        await Assert.That(page.UsedHeight).IsLessThan(page.Size); // the upload is smaller than the page
    }

    [Test]
    public async Task ColourGlyphsGoToTheColourPageAndColourQuads()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128, 32, 64);
        await Assert.That(cache.Color).IsNull(); // no colour page until a colour glyph is seen
        GlyphEntry gray = cache.Get(FontId.Regular, 'a', 20, 0);
        GlyphEntry color = cache.Get(FontId.Regular, FakeRasterizer.FirstColorGlyph + 1, 20, 0);
        await Assert.That(gray.Color).IsFalse();
        await Assert.That(color.Color).IsTrue();
        await Assert.That(cache.Color).IsNotNull();
        await Assert.That(cache.Color!.BytesPerPixel).IsEqualTo(4);
        await Assert.That(cache.Color.Pixels.Length).IsEqualTo(32 * 32 * 4);
        await Assert.That(cache.Color.TryTakeDirty(out _, out _, out int w, out int h)).IsTrue();
        await Assert.That((w, h)).IsEqualTo((color.Width, color.Height));
        // Both glyphs start at the origin of their own page.
        await Assert.That((gray.X, gray.Y, color.X, color.Y)).IsEqualTo(((ushort)0, (ushort)0, (ushort)0, (ushort)0));

        // Text with an emoji: a coverage quad, and colour quads for the emoji (FakeShaper gives a glyph a code unit).
        var (tree, ui, sink) = Make(cache);
        ui.Reset(400, 300);
        ui.Text("a\U0001F600").FontSize(20);
        tree.Update(ui, 0);
        var scene = new SceneT();
        sink.Compositor.BuildScene(scene, 0);
        int glyphQuads = 0, colorQuads = 0;
        foreach (ref readonly QuadPrimitive q in scene.Quads)
        {
            if (q.Kind == QuadPrimitive.KindGlyph) glyphQuads++;
            if (q.Kind == QuadPrimitive.KindColorGlyph) colorQuads++;
        }
        await Assert.That((glyphQuads, colorQuads)).IsEqualTo((1, 2));
    }

    [Test]
    public async Task AFullColourPageClearsBothPages()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128, 32, 64);
        cache.Get(FontId.Regular, 'a', 20, 0);
        int grayVersion = cache.Gray.Version;
        for (uint g = 0; g < 200; g++) cache.Get(FontId.Regular, FakeRasterizer.FirstColorGlyph + g, 24, 0);
        await Assert.That(cache.Color!.Size).IsEqualTo(64);
        await Assert.That(cache.Resets).IsGreaterThan(0);
        await Assert.That(cache.Gray.Version).IsGreaterThan(grayVersion); // cleared with it: entries point into both
        await Assert.That(cache.Gray.Size).IsEqualTo(64);
    }

    [Test]
    public async Task GlyphAtlasIsBounded()
    {
        var raster = new FakeRasterizer();
        var cache = new GlyphCache(raster, 64, 128);
        for (uint g = 0; g < 2000; g++) cache.Get(FontId.Regular, g + 1000, 24, 0);
        await Assert.That(cache.Size).IsEqualTo(128);
        await Assert.That(cache.Pixels.Length).IsEqualTo(128 * 128);
        await Assert.That(cache.Resets).IsGreaterThan(0);
    }
}

public class ScrollAndFocusTests
{
    private static (ElementTree<Msg> Tree, Ui<Msg> Ui, RecordingSink Sink) Make()
    {
        var sink = new RecordingSink();
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        return (new ElementTree<Msg>(sink) { Shaper = new FakeShaper() }, new Ui<Msg>(), sink);
    }

    // A 200 px tall list of 100 × 20 px rows (2000 px of content).
    private static void RenderList(Ui<Msg> ui)
    {
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Begin())
            for (int i = 0; i < 100; i++)
                ui.Box().Key(i).Height(20).Fill(ColorF.White).OnClick(Msg.Toggle);
    }

    private static int List(ElementTree<Msg> tree) => tree.FindChild(ElementTree<Msg>.RootVisualId, 1);
    private static int Row(ElementTree<Msg> tree, int i) => tree.FindChild(List(tree), i);

    private static void Settle(Compositor c, ref double t)
    {
        var scene = new SceneT();
        for (int i = 0; i < 2000 && (c.Tick(t) || i < 2); i++)
        {
            c.BuildScene(scene, t);
            t += 1 / 240.0;
        }
        c.BuildScene(scene, t);
    }

    [Test]
    public async Task ScrollContainerDoesNotGrowWithContentAndCullsOffscreenRows()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui);
        tree.Update(ui, 0);
        await Assert.That(tree.LayoutRect(List(tree)).Height).IsEqualTo(200f);
        var scene = new SceneT();
        sink.Compositor.BuildScene(scene, 0);
        await Assert.That(sink.Compositor.LastCulledCount).IsEqualTo(90); // 10 rows visible
    }

    [Test]
    public async Task WheelScrollsOnTheRenderSideAndHitTestingFollows()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui);
        tree.Update(ui, 0);
        sink.Reset();

        await Assert.That(tree.Wheel(Row(tree, 3), 0, 100, 0)).IsTrue();
        await Assert.That(sink.Scrolls).IsEqualTo(1);
        await Assert.That(sink.Commands).IsEqualTo(1); // nothing else: no re-render, no layout

        double t = 0;
        Settle(sink.Compositor, ref t);
        await Assert.That(sink.Compositor.GetScrollOffset(List(tree), t).Y).IsEqualTo(100f);
        sink.Compositor.TryGetPresented(Row(tree, 5), t, out RectF row5, out _);
        await Assert.That(row5.Y).IsEqualTo(0f); // 5 × 20 − 100

        var snapshot = new PresentationSnapshot();
        sink.Compositor.WriteSnapshot(snapshot, t);
        await Assert.That(snapshot.HitTest(10, 5)).IsEqualTo(Row(tree, 5));
        await Assert.That(snapshot.HitTest(10, 250)).IsEqualTo(ElementTree<Msg>.RootVisualId); // rows 12+ lie here but are clipped by the list
    }

    [Test]
    public async Task OverscrollRubberBandsAndSpringsBack()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui);
        tree.Update(ui, 0);
        tree.Wheel(Row(tree, 0), 0, -200, 0); // past the top
        double t = 0.05;
        var scene = new SceneT();
        sink.Compositor.Tick(t);
        sink.Compositor.BuildScene(scene, t);
        float during = sink.Compositor.GetScrollOffset(List(tree), t).Y;
        await Assert.That(during).IsLessThan(0f);
        await Assert.That(during).IsGreaterThan(-200f * (float)Compositor.OverscrollResistance - 0.01f);

        Settle(sink.Compositor, ref t);
        await Assert.That(sink.Compositor.GetScrollOffset(List(tree), t).Y).IsEqualTo(0f);
        await Assert.That(sink.Compositor.IsAnimating).IsFalse();
    }

    // The bounce back from overscroll ends slowly, well under a pixel a frame. With the offset snapped to whole pixels
    // the page held still for frames and then jumped a pixel, a judder the user saw as it came to rest; now its text
    // moves every frame the offset does, between pixels, and rests on whole pixels, sharp.
    [Test]
    public async Task TextGlidesAsOverscrollSpringsBackAndRestsOnWholePixels()
    {
        var sink = new RecordingSink(new GlyphCache(new FakeRasterizer(), 256, 1024));
        sink.Compositor.Apply(CompositorCommand.Viewport(400, 300, 1, 0));
        var tree = new ElementTree<Msg>(sink) { Shaper = new FakeShaper() };
        var ui = new Ui<Msg>();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(200, 200).Scroll().Begin())
            for (int i = 0; i < 20; i++)
                ui.Text("ab").Key(i).Height(20);
        tree.Update(ui, 0);
        tree.Wheel(Row(tree, 0), 0, -200, 0); // past the top

        var scene = new SceneT();
        double t = 0;
        float lastOffset = float.NaN, lastY = float.NaN;
        int slow = 0, held = 0, between = 0;
        for (int i = 0; i < 2000 && (sink.Compositor.Tick(t) || i < 2); i++, t += 1 / 240.0)
        {
            sink.Compositor.BuildScene(scene, t);
            float offset = sink.Compositor.GetScrollOffset(List(tree), t).Y, y = FirstGlyphY(scene);
            float moved = MathF.Abs(offset - lastOffset);
            if (moved is > 0.05f and < 1f)
            {
                slow++;
                if (y == lastY) held++;
                if (y != MathF.Round(y)) between++;
            }
            (lastOffset, lastY) = (offset, y);
        }
        sink.Compositor.BuildScene(scene, t);
        await Assert.That(slow).IsGreaterThan(20);
        await Assert.That(held).IsEqualTo(0);
        await Assert.That(between).IsGreaterThan(slow / 2);

        float rest = FirstGlyphY(scene);
        await Assert.That(rest).IsEqualTo(MathF.Round(rest));
        int resampled = 0;
        foreach (ref readonly QuadPrimitive q in scene.Quads) if (q.Kind == QuadPrimitive.KindGlyph && q.GlyphScale != 0) resampled++;
        await Assert.That(resampled).IsEqualTo(0); // sharp, not resampled
    }

    private static float FirstGlyphY(SceneT scene)
    {
        foreach (ref readonly QuadPrimitive q in scene.Quads) if (q.Kind == QuadPrimitive.KindGlyph) return q.Bounds.Y;
        return float.NaN;
    }

    [Test]
    public async Task ScrollExtentClampsAtTheEnd()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui);
        tree.Update(ui, 0);
        tree.Wheel(Row(tree, 0), 0, 5000, 0);
        double t = 0;
        Settle(sink.Compositor, ref t);
        await Assert.That(sink.Compositor.GetScrollOffset(List(tree), t).Y).IsEqualTo(1800f); // 2000 − 200
    }

    [Test]
    public async Task TabMovesFocusInTreeOrderAndRevealsInsideScroll()
    {
        var (tree, ui, sink) = Make();
        RenderList(ui);
        tree.Update(ui, 0);
        await Assert.That(tree.FocusNext(backward: false, 0)).IsTrue();
        await Assert.That(tree.FocusedVisualId).IsEqualTo(Row(tree, 0));
        tree.FocusNext(backward: true, 0); // wraps to the last row
        await Assert.That(tree.FocusedVisualId).IsEqualTo(Row(tree, 99));
        await Assert.That(sink.Reveals).IsGreaterThan(0);

        double t = 0;
        Settle(sink.Compositor, ref t);
        await Assert.That(sink.Compositor.GetScrollOffset(List(tree), t).Y).IsEqualTo(1800f);

        await Assert.That(tree.TryActivateFocused(out Msg msg)).IsTrue();
        await Assert.That(msg).IsEqualTo(Msg.Toggle);

        tree.PointerDown(-1, 1); // pointer interaction clears the focus ring
        await Assert.That(tree.FocusedVisualId).IsEqualTo(-1);
    }

    [Test]
    public async Task FocusRingIsDrawnAsABorder()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SceneApp(ui =>
        {
            ui.Root.AlignItems(Align.Start).Padding(20).Gap(8);
            for (int i = 0; i < 3; i++)
            {
                ui.Box().Key(i).Size(200, 30).Fill(ColorF.White).OnClick(Msg.Toggle)
                    .Role(Role.Button).Label(i == 0 ? "First" : "Other");
            }
        });
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        RectF row = host.Find("First", Role.Button).Bounds;
        int edgeX = (int)row.X + 1;
        int middleY = (int)(row.Y + row.Height / 2);
        string before = Describe(host.Capture().Pixel(edgeX, middleY));
        host.Key(Keys.Tab);
        host.Settle();

        // The row's own edge, white before, is the ring's blue once it has the focus; its middle stays white.
        RgbaImage image = host.Capture();
        Span<byte> edge = image.Pixel(edgeX, middleY);
        Span<byte> middle = image.Pixel((int)(row.X + row.Width / 2), middleY);
        string seen = $"edge {before} then {Describe(edge)}, middle {Describe(middle)}";
        bool edgeBlue = edge[2] > edge[0] + 80;
        bool middleWhite = middle[0] > 240 && middle[2] > 240;
        await Assert.That(edgeBlue).IsTrue().Because(seen);
        await Assert.That(middleWhite).IsTrue().Because(seen);
    }

    private static string Describe(Span<byte> pixel) => $"{pixel[0]},{pixel[1]},{pixel[2]}";

    [Test]
    public async Task ClipNestsInsideAnAncestorClip()
    {
        var (tree, ui, sink) = Make();
        ui.Reset(400, 300);
        ui.Root.AlignItems(Align.Start);
        using (ui.Column().Key(1).Size(100, 100).Clip().Begin())
            using (ui.Column().Key(1).Size(300, 50).Clip().Begin())
                ui.Box().Key(1).Size(500, 500);
        tree.Update(ui, 0);
        int outer = tree.FindChild(ElementTree<Msg>.RootVisualId, 1), inner = tree.FindChild(outer, 1), leaf = tree.FindChild(inner, 1);
        sink.Compositor.TryGetPresented(leaf, 0, out _, out RectF clip);
        await Assert.That(clip).IsEqualTo(new RectF(0, 0, 100, 50));
    }
}
