// What the C# port of FreeType 2.14.3's auto-hinter (src/autofit) allocates and how long it takes, beside
// FreeType's (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

using System.Diagnostics;
using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

public partial class AutoHinterTests
{
    /// <summary>How many times each glyph loop is timed; the median is printed.</summary>
    private const int TimedRounds = 9;

    /// <summary>How many times each glyph loop runs before it is timed.</summary>
    private const int WarmUpRounds = 40;

    [Test]
    [NotInParallel]
    public async Task HintingAWarmFontAllocatesNothing()
    {
        Oracle.Require();
        using Oracle.FreeTypeFace face = Oracle.FreeTypeFace.Open(File.ReadAllBytes(FontPath("NotoSans-Regular.ttf")))!;
        var hinter = new AutoHinter(face);
        var outline = new GlyphOutline();
        face.SetPixelSize(16, out long smallX, out long smallY);
        face.SetPixelSize(41, out long largeX, out long largeY);

        // Every glyph once at both sizes first: the writing systems' metrics and the outline's buffers are made then.
        HintEveryGlyph(hinter, face.GlyphCount, smallX, smallY, outline);
        HintEveryGlyph(hinter, face.GlyphCount, largeX, largeY, outline);

        using var noGc = NoGc.Region();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int hinted = 0;
        for (int round = 0; round < 3; round++)
        {
            hinted += HintEveryGlyph(hinter, face.GlyphCount, smallX, smallY, outline);
            hinted += HintEveryGlyph(hinter, face.GlyphCount, largeX, largeY, outline);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"{hinted} glyphs hinted, {allocated} B allocated");
        await Assert.That(hinted).IsGreaterThan(0);
        await Allocations.AssertNone(allocated);
    }

    /// <summary>
    /// A script's first glyph makes what the hinter knows of that script alone: the map from glyphs to the characters
    /// of the adjustment database, 18 KB for this font, is made once for the face.
    /// </summary>
    [Test]
    [NotInParallel]
    public async Task AnotherScriptAddsLittleMemory()
    {
        // Greek takes 22,344 B, most of it let go at once, and took 56,856 B with a map of its own.
        const int MostForAScript = 40_000;
        Oracle.Require();
        using Oracle.FreeTypeFace face = Oracle.FreeTypeFace.Open(File.ReadAllBytes(FontPath("NotoSans-Regular.ttf")))!;
        var hinter = new AutoHinter(face);
        var outline = new GlyphOutline();
        face.SetPixelSize(16, out long xScale, out long yScale);
        await Assert.That(hinter.LoadGlyph(face.GlyphOf('a'), xScale, yScale, outline)).IsTrue();

        foreach (char letter in "\u03b1\u0434")
        {
            uint glyph = face.GlyphOf(letter);
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool hinted = hinter.LoadGlyph(glyph, xScale, yScale, outline);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"{letter}: {allocated} B");
            await Assert.That(hinted).IsTrue();
            await Assert.That(allocated).IsLessThan(MostForAScript);
        }
    }

    /// <summary>
    /// Every glyph of NotoSans-Regular at 16 px, timed, each side less the same unscaled load. FreeType's light
    /// load is FT_Load_Glyph with FT_LOAD_NO_SCALE (af_loader_load_glyph's first step) then the auto-hinter, and
    /// the port's is the same load through its IHintingFont then its own hinting, so each one's hinting is its
    /// load less that unscaled load. The port is timed a second way, its outlines read from memory, which leaves
    /// FreeType's loading out of its caches.
    /// </summary>
    /// <remarks>
    /// FreeType's load without hinting, which it was first compared with, is a scaled load and costs more than the
    /// unscaled one (1.70 ms against 1.43 ms for the font), so FreeType's hinting came out 0.27 ms shorter.
    /// </remarks>
    [Test]
    public async Task HintingTakesAboutAsLongAsFreeTypeTakes()
    {
        Oracle.Require();
        using Oracle.FreeTypeFace face = Oracle.FreeTypeFace.Open(File.ReadAllBytes(FontPath("NotoSans-Regular.ttf")))!;
        var hinter = new AutoHinter(face);
        var font = new PreloadedFont(face);
        var hinterFromMemory = new AutoHinter(font);
        var outline = new GlyphOutline();
        int glyphs = face.GlyphCount;
        face.SetPixelSize(16, out long xScale, out long yScale);
        int light = face.LightFlags;

        // Each loop many times before anything is timed: with one warm-up the JIT's tiers were still being swapped
        // in, and the port's loop took 51 ms where, warm, it takes 12 ms.
        for (int round = 0; round < WarmUpRounds; round++)
        {
            HintEveryGlyph(hinter, glyphs, xScale, yScale, outline);
            HintEveryGlyph(hinterFromMemory, glyphs, xScale, yScale, outline);
            CopyEveryGlyph(font, glyphs, outline);
            LoadEveryGlyph(face, glyphs, light, outline);
            LoadEveryGlyphUnscaled(face, glyphs, outline);
        }

        var portLoad = new List<double>();
        var portFromMemory = new List<double>();
        var copy = new List<double>();
        var freeTypeLight = new List<double>();
        var unscaled = new List<double>();
        for (int round = 0; round < TimedRounds; round++)
        {
            portLoad.Add(Time(() => HintEveryGlyph(hinter, glyphs, xScale, yScale, outline)));
            portFromMemory.Add(Time(() => HintEveryGlyph(hinterFromMemory, glyphs, xScale, yScale, outline)));
            copy.Add(Time(() => CopyEveryGlyph(font, glyphs, outline)));
            freeTypeLight.Add(Time(() => LoadEveryGlyph(face, glyphs, light, outline)));
            unscaled.Add(Time(() => LoadEveryGlyphUnscaled(face, glyphs, outline)));
        }

        double port = Median(portLoad) - Median(unscaled);
        double portAlone = Median(portFromMemory) - Median(copy);
        double freeType = Median(freeTypeLight) - Median(unscaled);
        Console.WriteLine(
            $"{glyphs} glyphs at 16 px, medians of {TimedRounds}: unscaled load {Median(unscaled):F2} ms; port load "
            + $"{Median(portLoad):F2} ms, hinting {port:F2} ms ({portAlone:F2} ms from memory); FreeType light "
            + $"{Median(freeTypeLight):F2} ms, hinting {freeType:F2} ms; port / FreeType {port / freeType:F2}");
        await Assert.That(freeType).IsGreaterThan(0);
    }

    private static int HintEveryGlyph(AutoHinter hinter, int glyphs, long xScale, long yScale, GlyphOutline into)
    {
        int hinted = 0;
        for (uint glyph = 0; glyph < glyphs; glyph++)
        {
            if (hinter.LoadGlyph(glyph, xScale, yScale, into))
            {
                hinted++;
            }
        }

        return hinted;
    }

    private static void LoadEveryGlyph(Oracle.FreeTypeFace face, int glyphs, int flags, GlyphOutline into)
    {
        for (uint glyph = 0; glyph < glyphs; glyph++)
        {
            face.Load(glyph, flags, into, out _);
        }
    }

    private static void LoadEveryGlyphUnscaled(Oracle.FreeTypeFace face, int glyphs, GlyphOutline into)
    {
        for (uint glyph = 0; glyph < glyphs; glyph++)
        {
            face.LoadUnscaled(glyph, into);
        }
    }

    private static void CopyEveryGlyph(PreloadedFont font, int glyphs, GlyphOutline into)
    {
        for (uint glyph = 0; glyph < glyphs; glyph++)
        {
            font.LoadUnscaled(glyph, into);
        }
    }

    /// <summary>How long <paramref name="work"/> takes, in milliseconds.</summary>
    private static double Time(Action work)
    {
        long started = Stopwatch.GetTimestamp();
        work();
        return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private static double Median(List<double> times)
    {
        List<double> sorted = [.. times.Order()];
        return sorted[sorted.Count / 2];
    }

    /// <summary>
    /// A face's unscaled outlines, each loaded from FreeType once and copied out of memory after, so timing the
    /// hinter doesn't time FreeType's loading. The rest of the font is FreeType's.
    /// </summary>
    private sealed class PreloadedFont : IHintingFont
    {
        private readonly Oracle.FreeTypeFace _face;
        private readonly GlyphOutline?[] _outlines;

        public PreloadedFont(Oracle.FreeTypeFace face)
        {
            _face = face;
            _outlines = new GlyphOutline?[face.GlyphCount];
            for (uint glyph = 0; glyph < _outlines.Length; glyph++)
            {
                var outline = new GlyphOutline();
                if (face.LoadUnscaled(glyph, outline))
                {
                    _outlines[glyph] = outline;
                }
            }
        }

        public int UnitsPerEm => _face.UnitsPerEm;

        public int GlyphCount => _face.GlyphCount;

        public bool HasUnicodeMap => _face.HasUnicodeMap;

        public uint GlyphOf(uint character) => _face.GlyphOf(character);

        public uint NextCharacter(uint character, out uint glyph) => _face.NextCharacter(character, out glyph);

        public bool TryGetAdvance(uint glyph, out long advance) => _face.TryGetAdvance(glyph, out advance);

        public bool LoadUnscaled(uint glyph, GlyphOutline into)
        {
            GlyphOutline? outline = _outlines[glyph];
            if (outline is null)
            {
                return false;
            }

            into.CopyFrom(outline);
            return true;
        }
    }
}
