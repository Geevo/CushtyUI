using GpuCs.Text;
using GpuCs.Text.FreeType;

namespace GpuCs.Tests;

/// <summary>Real HarfBuzz + FreeType. Skipped (passes trivially) when no system font is found.</summary>
public class FreeTypeSmokeTests
{
    private static (bool, int, int) Rasterize(FreeTypeRasterizer raster, uint glyph)
    {
        bool ok = raster.TryRasterize(FontId.Regular, glyph, 16, 0, out GlyphImage img);
        return (ok, img.Width, img.Height);
    }

    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task ShapesRasterisesAndReshapesWithoutAllocating()
    {
        using FontLibrary? fonts = FontLibrary.CreateDefault();
        if (fonts is null) { Console.WriteLine("No system fonts found; skipping."); return; }
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        using FreeTypeRasterizer raster = fonts.CreateRasterizer();

        FontMetrics m = shaper.GetMetrics(FontId.Regular, 16);
        await Assert.That(m.Ascent).IsGreaterThan(8f);
        await Assert.That(m.Descent).IsGreaterThan(0f);

        var glyphs = new ShapedGlyph[64];
        int n = shaper.Shape("Hello, world", FontId.Regular, 16, ref glyphs);
        await Assert.That(n).IsEqualTo(12);
        await Assert.That(glyphs[n - 1].X).IsGreaterThan(60f);
        await Assert.That(glyphs[0].Glyph).IsNotEqualTo(0u); // 'H' has a glyph (not .notdef)

        using var noGc = NoGc.Region();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) shaper.Shape("Hello, world", FontId.Regular, 16, ref glyphs);
        await Assert.That(GC.GetAllocatedBytesForCurrentThread() - before).IsEqualTo(0L);

        (bool ok, int w, int h) = Rasterize(raster, glyphs[0].Glyph);
        await Assert.That(ok).IsTrue();
        await Assert.That(w).IsGreaterThan(4);
        await Assert.That(h).IsGreaterThan(8);

        var cache = new GlyphCache(raster, 256, 1024);
        for (int i = 0; i < n; i++) cache.Get(FontId.Regular, glyphs[i].Glyph, 16, 0);
        await Assert.That(cache.GlyphCount).IsGreaterThanOrEqualTo(8);
    }
}
