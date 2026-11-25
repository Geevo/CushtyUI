using GpuCs.Text;
using GpuCs.Text.FreeType;

namespace GpuCs.Tests;

/// <summary>Real HarfBuzz + FreeType on the bundled fonts, so it runs on any machine.</summary>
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
        using FontLibrary fonts = Headless.BundledFonts();
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        using FreeTypeRasterizer raster = fonts.CreateRasterizer();

        FontMetrics metrics = shaper.GetMetrics(FontId.Regular, 16);
        await Assert.That(metrics.Ascent).IsGreaterThan(8f);
        await Assert.That(metrics.Descent).IsGreaterThan(0f);

        var glyphs = new ShapedGlyph[64];
        int count = shaper.Shape("Hello, world", FontId.Regular, 16, ref glyphs);
        await Assert.That(count).IsEqualTo(12);
        await Assert.That(glyphs[count - 1].X).IsGreaterThan(60f);
        await Assert.That(glyphs[0].Glyph).IsNotEqualTo(0u); // 'H' has a glyph (not .notdef)

        using var noGc = NoGc.Region();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            shaper.Shape("Hello, world", FontId.Regular, 16, ref glyphs);
        }

        await Allocations.AssertNone(GC.GetAllocatedBytesForCurrentThread() - before);

        (bool ok, int width, int height) = Rasterize(raster, glyphs[0].Glyph);
        await Assert.That(ok).IsTrue();
        await Assert.That(width).IsGreaterThan(4);
        await Assert.That(height).IsGreaterThan(8);

        var cache = new GlyphCache(raster, 256, 1024);
        for (int i = 0; i < count; i++)
        {
            cache.Get(FontId.Regular, glyphs[i].Glyph, 16, 0);
        }

        await Assert.That(cache.GlyphCount).IsGreaterThanOrEqualTo(8);
    }

    [Test]
    [NotInParallel] // allocation counters
    public async Task AFontAddedLaterGrowsTheRasterizerAndIsCountedAsGrowth()
    {
        // The render loop calls an allocating frame steady state unless a growth counter moved. A fallback font
        // registered after the first frame grows the rasterizer's per-font tables when its first glyph is drawn.
        using FontLibrary fonts = Headless.BundledFonts();
        fonts.DiscoverFallbacks = false;
        using HarfBuzzShaper shaper = fonts.CreateShaper();
        using FreeTypeRasterizer raster = fonts.CreateRasterizer();
        var glyphs = new ShapedGlyph[16];
        int count = shaper.Shape("Hello", FontId.Regular, 16, ref glyphs);
        var cache = new GlyphCache(raster, 256, 1024);
        for (int i = 0; i < count; i++)
        {
            cache.Get(FontId.Regular, glyphs[i].Glyph, 16, 0);
        }

        string? path = UnregisteredFont(fonts);
        if (path is null)
        {
            Console.WriteLine("No second font file found; skipping.");
            return;
        }

        FontId later = fonts.Add(path);
        int growths = cache.Growths, size = cache.Size;
        long before = GC.GetAllocatedBytesForCurrentThread();
        cache.Get(later, glyphs[0].Glyph, 16, 0);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsGreaterThan(0L);
        await Assert.That(raster.Growths).IsGreaterThan(0);
        await Assert.That(cache.Growths != growths || cache.Size != size).IsTrue();

        // Once grown, more glyphs from either font allocate nothing.
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i < count; i++)
        {
            cache.Get(later, glyphs[i].Glyph, 16, 0);
            cache.Get(FontId.Regular, glyphs[i].Glyph, 16, 1);
        }

        await Allocations.AssertNone(GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static string? UnregisteredFont(FontLibrary fonts)
    {
        var known = new HashSet<string>(fonts.Paths);
        string[] dirs =
        [
            "/usr/share/fonts",
            Environment.GetFolderPath(Environment.SpecialFolder.Fonts),
            "/System/Library/Fonts",
        ];
        foreach (string dir in dirs)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(dir, "*.ttf", SearchOption.AllDirectories))
            {
                if (!known.Contains(file))
                {
                    return file;
                }
            }
        }

        return null;
    }
}
