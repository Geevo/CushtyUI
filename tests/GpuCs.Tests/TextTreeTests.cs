using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Scene;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>Text in the element tree: measuring, re-rendering without sending glyphs again, animated size and colour,
/// and the glyph atlas.</summary>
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
        RectF bounds = tree.LayoutRect(tree.ChildAt(ElementTree<Msg>.RootVisualId, 0));
        await Assert.That(bounds.Width).IsEqualTo(25f + 8);  // 5 chars × 5 px + padding
        await Assert.That(bounds.Height).IsEqualTo(10f + 8); // one 10 px line + padding
    }

    private static void RenderLabels(Ui<Msg> ui, int count, int changing)
    {
        ui.Reset(400, 300);
        for (int i = 0; i < 20; i++)
        {
            ui.Text("static label").Key(i);
        }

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
        const string Sentence = "the quick brown fox jumps over the lazy dog";
        var scene = new SceneT();
        double time = 0;
        for (int frame = 0; frame <= 120; frame++)
        {
            time = frame / 240.0;
            ui.Reset(400, 300);
            ui.Text(Sentence).FontSize(12 + 36 * frame / 120f);
            tree.Update(ui, time);
            sink.Compositor.BuildScene(scene, time);
        }

        Console.WriteLine($"[font-size animation] rasterizations {raster.Calls}, resets {cache.Resets}, "
            + $"glyphs cached {cache.GlyphCount}");
        await Assert.That(cache.Resets).IsEqualTo(0);
        await Assert.That(raster.Calls).IsLessThan(700);

        // Still moving: drawn from a bucket, scaled and unsnapped.
        int scaled = 0;
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph && quad.GlyphScale != 0)
            {
                scaled++;
            }
        }

        await Assert.That(scaled).IsGreaterThan(0);

        // Once it stops, one more frame comes due and draws every glyph at its exact size.
        double due = sink.Compositor.NextDeadline(time);
        await Assert.That(due).IsLessThanOrEqualTo(time + Compositor.FontSizeSettle + 1e-9);
        sink.Compositor.CheckTimers(due);
        await Assert.That(sink.Compositor.NeedsRedraw).IsTrue();
        sink.Compositor.BuildScene(scene, due);
        int unsharp = 0;
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph && quad.GlyphScale != 0)
            {
                unsharp++;
            }
        }

        await Assert.That(unsharp).IsEqualTo(0);
        await Assert.That(sink.Compositor.NextDeadline(due)).IsEqualTo(double.PositiveInfinity);
    }

    [Test]
    public async Task AOneOffFontSizeChangeDrawsSharpAtOnce()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 256, 1024);
        var (tree, ui, sink) = Make(cache);
        var scene = new SceneT();
        ui.Reset(400, 300);
        ui.Text("abc").FontSize(14);
        tree.Update(ui, 0);
        sink.Compositor.BuildScene(scene, 0);
        ui.Reset(400, 300);
        ui.Text("abc").FontSize(18);
        tree.Update(ui, 5);
        sink.Compositor.BuildScene(scene, 5);
        int unsharp = 0;
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph && quad.GlyphScale != 0)
            {
                unsharp++;
            }
        }

        await Assert.That(unsharp).IsEqualTo(0);
        await Assert.That(sink.Compositor.NextDeadline(5)).IsEqualTo(double.PositiveInfinity);
    }

    private static readonly string[] Tokens = ["int ", "count ", "= ", "0;", "\n", "return ", "count", ";\n"];

    private static void HighlightedPage(Ui<Msg> ui, int spans)
    {
        ui.Reset(400, 300);
        using (ui.Paragraph().Key(1).Wrap().Begin())
        {
            for (int span = 0; span < spans; span++)
            {
                ui.Span(Tokens[span % Tokens.Length]);
            }
        }
    }

    // The 7-Zip port's preview of a highlighted 64 KB source file, a paragraph of a span a token, took 10 s to lay
    // out: each span's rectangles looked at every glyph of the paragraph. Eight times the spans took 31 times as long
    // with FakeShaper, 1,392 ms, and now take under 3 times, 86 ms.
    [Test]
    [NotInParallel] // timing
    public async Task AParagraphsLayoutGrowsWithItsSpansNotTheirSquare()
    {
        double few = BestLayoutMilliseconds(spans: 2000);
        double many = BestLayoutMilliseconds(spans: 16000);
        await Assert.That(many / few).IsLessThan(16);
    }

    private static double BestLayoutMilliseconds(int spans)
    {
        double best = double.MaxValue;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var (tree, ui, _) = Make();
            HighlightedPage(ui, spans);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            tree.Update(ui, 0);
            best = Math.Min(best, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        return best;
    }

    private static string ParagraphText(ElementTree<Msg> tree)
    {
        int paragraph = tree.ChildAt(ElementTree<Msg>.RootVisualId, 0);
        return tree.GetTextLayout(paragraph)!.Text.ToString();
    }

    private static void TwoSpans(Ui<Msg> ui, string first, string second, long version)
    {
        ui.Reset(400, 300);
        using (ui.Paragraph(spansVersion: version, key: 1).Begin())
        {
            ui.Span(first);
            ui.Span(second);
        }
    }

    // A paragraph given the version its spans had last render keeps them without looking at the ones given; a new
    // version or a new theme takes them again.
    [Test]
    public async Task AParagraphGivenTheSameSpansVersionKeepsItsSpans()
    {
        var (tree, ui, _) = Make();
        TwoSpans(ui, "alpha ", "beta", version: 1);
        tree.Update(ui, 0);
        TwoSpans(ui, "gamma ", "delta", version: 1);
        tree.Update(ui, 1);
        string kept = ParagraphText(tree);
        TwoSpans(ui, "gamma ", "delta", version: 2);
        tree.Update(ui, 2);
        string taken = ParagraphText(tree);
        ui.Theme = ui.Theme == Theme.Light ? Theme.Dark : Theme.Light;
        TwoSpans(ui, "epsilon ", "zeta", version: 2);
        tree.Update(ui, 3);
        await Assert.That(kept).IsEqualTo("alpha beta");
        await Assert.That(taken).IsEqualTo("gamma delta");
        await Assert.That(ParagraphText(tree)).IsEqualTo("epsilon zeta");
    }

    // The page gives the spans only when told the paragraph doesn't keep them (Ui.SpansKept).
    private static bool SpansWhenNeeded(Ui<Msg> ui, string first, string second, long version, float fontSize = 14)
    {
        ui.Reset(400, 300);
        bool kept;
        using (ui.Paragraph(spansVersion: version, key: 1, fontSize: fontSize).Begin())
        {
            kept = ui.SpansKept;
            if (!kept)
            {
                ui.Span(first);
                ui.Span(second);
            }
        }

        return kept;
    }

    // A page can leave out spans it is told are kept. Where the paragraph can't keep them after all, its style
    // changed, it keeps what it has for that update and asks for a render, which gives them; a new theme gives them
    // at once.
    [Test]
    public async Task APageLeavesOutTheSpansAParagraphKeeps()
    {
        var (tree, ui, _) = Make();
        bool firstKept = SpansWhenNeeded(ui, "alpha ", "beta", version: 1);
        tree.Update(ui, 0);
        bool againKept = SpansWhenNeeded(ui, "gamma ", "delta", version: 1);
        tree.Update(ui, 1);
        string leftOut = ParagraphText(tree);
        bool leftOutAsked = tree.TakeRenderRequest();
        bool restyledKept = SpansWhenNeeded(ui, "gamma ", "delta", version: 1, fontSize: 20);
        tree.Update(ui, 2);
        string restyled = ParagraphText(tree);
        bool restyledAsked = tree.TakeRenderRequest();
        bool askedKept = SpansWhenNeeded(ui, "gamma ", "delta", version: 1, fontSize: 20);
        tree.Update(ui, 3);
        string given = ParagraphText(tree);
        ui.Theme = ui.Theme == Theme.Light ? Theme.Dark : Theme.Light;
        bool themedKept = SpansWhenNeeded(ui, "epsilon ", "zeta", version: 1, fontSize: 20);
        tree.Update(ui, 4);
        await Assert.That(firstKept).IsFalse();
        await Assert.That(againKept).IsTrue();
        await Assert.That(leftOut).IsEqualTo("alpha beta");
        await Assert.That(leftOutAsked).IsFalse();
        await Assert.That(restyledKept).IsTrue();
        await Assert.That(restyled).IsEqualTo("alpha beta");
        await Assert.That(restyledAsked).IsTrue();
        await Assert.That(askedKept).IsFalse();
        await Assert.That(given).IsEqualTo("gamma delta");
        await Assert.That(themedKept).IsFalse();
        await Assert.That(ParagraphText(tree)).IsEqualTo("epsilon zeta");
    }

    // The 7-Zip port's preview of a 250 KB file, about 25,000 spans, cost about 49 ms of the tree's time every render,
    // a tooltip's included, though none of its spans changed. Here 16,000 keyed spans take
    // about 5 ms an update, and 0.5 ms kept.
    [Test]
    [NotInParallel] // timing
    public async Task KeptSpansCostARenderNothing()
    {
        BestRerenderMilliseconds(version: 0); // warm: the first runs on the JIT's quick code
        double taken = double.MaxValue;
        double kept = double.MaxValue;
        for (int round = 0; round < 3; round++)
        {
            // In turn, so a stall from the suite's other windows lands on both alike.
            taken = Math.Min(taken, BestRerenderMilliseconds(version: 0));
            kept = Math.Min(kept, BestRerenderMilliseconds(version: 1));
        }

        await Assert.That(kept).IsLessThan(taken / 5);
    }

    private static double BestRerenderMilliseconds(long version)
    {
        var (tree, ui, _) = Make();
        double best = double.MaxValue;
        for (int frame = 0; frame < 4; frame++)
        {
            ui.Reset(400, 300);
            using (ui.Paragraph(spansVersion: version, key: 1, wrap: true).Begin())
            {
                for (int span = 0; span < 16000; span++)
                {
                    ui.Span(Tokens[span % Tokens.Length], key: span);
                }
            }

            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            tree.Update(ui, frame);
            if (frame > 0)
            {
                best = Math.Min(best, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
        }

        return best;
    }

    private static readonly string Journal = string.Concat(
        Enumerable.Range(0, 1200).Select(day => $"Day {day}: walked the garden path and counted the stones.\n"));

    private static void JournalPage(Ui<Msg> ui)
    {
        ui.Root.Padding(8);
        using (ui.Column().Key(1).Width(294).Height(400).Scroll().Begin())
        {
            using (ui.Paragraph().Key(2).Wrap().Begin())
            {
                ui.Span(Journal);
            }
        }
    }

    private static readonly string[] JournalDays =
        [.. Enumerable.Range(0, 1200).Select(day => $"Day {day}: walked the garden path and counted the stones.\n")];

    // A line a span, coloured each, as highlighted code is: each span is a visual of its own.
    private static void SpannedJournalPage(Ui<Msg> ui)
    {
        ui.Root.Padding(8);
        using (ui.Column().Key(1).Width(294).Height(400).Scroll().Begin())
        {
            using (ui.Paragraph().Key(2).Wrap().Begin())
            {
                for (int day = 0; day < JournalDays.Length; day++)
                {
                    ColorF color = day % 2 == 0 ? Scenes.Accent : Scenes.Panel;
                    ui.Span(JournalDays[day], key: day, textColor: color);
                }
            }
        }
    }

    // The 7-Zip port's preview of a 250 KB highlighted file, 48,917 visuals, took about 8 ms a frame, a row's hover
    // fading in elsewhere too: a span had its paragraph's bounds, so every span was in its clip and went through the
    // emitting of its glyphs and boxes. A span is drawn where its pieces are, and those out of sight are culled.
    [Test]
    public async Task ASpanOutOfSightIsCulledWhereItsPiecesAre()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new SceneApp(SpannedJournalPage), new HeadlessOptions { Width = 400, Height = 440, Fonts = fonts });
        host.Settle();
        int culledAtTop = host.Compositor.LastCulledCount;
        int glyphsAtTop = host.Compositor.LastGlyphCount;
        for (int step = 0; step < 40; step++)
        {
            host.Wheel(100, 200, 0, 400);
        }

        host.Settle();
        await Assert.That(culledAtTop).IsGreaterThan(1100);
        await Assert.That(host.Compositor.LastCulledCount).IsGreaterThan(1100);
        await Assert.That(glyphsAtTop).IsBetween(300, 3000);
        await Assert.That(host.Compositor.LastGlyphCount).IsBetween(300, 3000);
    }

    // A text preview of 256 KB took about 57 ms a frame, a hover elsewhere too: each of its glyphs became a quad,
    // clipped away above and below the scroller. Only the lines in the clip are drawn, scrolled to the middle too.
    [Test]
    public async Task ALongParagraphDrawsOnlyTheLinesInItsClip()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        using var host = new HeadlessHost(
            new SceneApp(JournalPage), new HeadlessOptions { Width = 400, Height = 440, Fonts = fonts });
        host.Settle();
        int top = host.Compositor.LastGlyphCount;
        RgbaImage before = host.Capture();
        for (int step = 0; step < 40; step++)
        {
            host.Wheel(100, 200, 0, 400);
        }

        host.Settle();
        int middle = host.Compositor.LastGlyphCount;
        RgbaImage after = host.Capture();
        await Assert.That(ImageDiff.Compare(before, after, tolerance: 2).PixelsOverTolerance).IsGreaterThan(1000);
        await Assert.That(top).IsBetween(300, 3000);
        await Assert.That(middle).IsBetween(300, 3000);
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
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph)
            {
                glyphQuads++;
            }
        }

        await Assert.That(glyphQuads).IsEqualTo(4);
        await Assert.That(cache.GlyphCount).IsGreaterThanOrEqualTo(2);
    }

    [Test]
    public async Task AGlyphLargerThanTheAtlasIsDroppedWithoutClearing()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128);
        GlyphEntry small = cache.Get(FontId.Regular, 'a', 20, 0);
        // 400 px: 160×280 texels, more than a 128² page can ever hold.
        GlyphEntry huge = cache.Get(FontId.Regular, 'b', 400, 0);
        await Assert.That(huge.Width).IsEqualTo((ushort)0);
        await Assert.That(cache.Oversized).IsEqualTo(1);
        await Assert.That(cache.Resets).IsEqualTo(0);
        await Assert.That(cache.Get(FontId.Regular, 'a', 20, 0)).IsEqualTo(small); // still cached, atlas intact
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
        for (uint glyph = 'a'; glyph < 'a' + 60; glyph++)
        {
            cache.Get(FontId.Regular, glyph, 20 + glyph % 7, (int)(glyph % 4));
        }

        await Assert.That(cache.Gray.Version).IsNotEqualTo(version); // it grew
        await Assert.That(cache.Resets).IsEqualTo(0);
        AtlasPage page = cache.Gray;
        int lastInk = -1;
        for (int y = 0; y < page.Size; y++)
        {
            for (int x = 0; x < page.Size; x++)
            {
                if (page.Pixels[y * page.Size + x] != 0)
                {
                    lastInk = y;
                }
            }
        }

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
        await Assert.That(cache.Color.TryTakeDirty(out _, out _, out int width, out int height)).IsTrue();
        await Assert.That((width, height)).IsEqualTo((color.Width, color.Height));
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
        foreach (ref readonly QuadPrimitive quad in scene.Quads)
        {
            if (quad.Kind == QuadPrimitive.KindGlyph)
            {
                glyphQuads++;
            }

            if (quad.Kind == QuadPrimitive.KindColorGlyph)
            {
                colorQuads++;
            }
        }

        await Assert.That((glyphQuads, colorQuads)).IsEqualTo((1, 2));
    }

    [Test]
    public async Task AFullColourPageClearsBothPages()
    {
        var cache = new GlyphCache(new FakeRasterizer(), 64, 128, 32, 64);
        cache.Get(FontId.Regular, 'a', 20, 0);
        int grayVersion = cache.Gray.Version;
        for (uint glyph = 0; glyph < 200; glyph++)
        {
            cache.Get(FontId.Regular, FakeRasterizer.FirstColorGlyph + glyph, 24, 0);
        }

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
        for (uint glyph = 0; glyph < 2000; glyph++)
        {
            cache.Get(FontId.Regular, glyph + 1000, 24, 0);
        }

        await Assert.That(cache.Size).IsEqualTo(128);
        await Assert.That(cache.Pixels.Length).IsEqualTo(128 * 128);
        await Assert.That(cache.Resets).IsGreaterThan(0);
    }

    // Each member row's "Remove {name}" button: Label took only a string, so a name per row was a string per row per
    // render. Label(span) takes ui.Format's text and keeps the string it made while the name stays the same.
    [Test]
    public async Task ALabelFormattedPerRowKeepsItsStringAcrossRenders()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        string[] names = ["Maya", "Theo", "Priya"];
        int renders = 0;
        var app = new SceneApp(ui =>
        {
            using (ui.Column().Key(1).Padding(16).Gap(8).Begin())
            {
                ui.Button(Msg.Toggle, "Refresh").Key(1);
                ui.Text($"{renders++} renders").Key(2);
                for (int i = 0; i < names.Length; i++)
                {
                    ui.Button(Msg.None, "Remove", ButtonKind.Link).Key(10 + i).Label(ui.Format($"Remove {names[i]}"));
                }
            }
        })
        { Theme = Theme.Light };
        using var host = new HeadlessHost(app,
            new HeadlessOptions { Width = 300, Height = 240, Fonts = fonts, Render = false });
        host.Settle();
        SemanticNode theo = host.Find("Remove Theo", Role.Button);
        await Assert.That(host.Elements.TryInspect(theo.VisualId - 1, out ElementInfo before)).IsTrue();

        host.Click("Refresh");
        host.Settle();
        await Assert.That(renders).IsGreaterThan(1);
        int theoAgain = host.Find("Remove Theo", Role.Button).VisualId;
        await Assert.That(host.Elements.TryInspect(theoAgain - 1, out ElementInfo after)).IsTrue();
        await Assert.That(after.Label).IsEqualTo("Remove Theo");
        // The same string, not an equal one: what proves nothing was made, under the JIT too, where allocations
        // aren't counted.
        await Assert.That(ReferenceEquals(before.Label, after.Label)).IsTrue();
    }
}
