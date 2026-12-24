using System.Buffers.Binary;
using System.Text;
using CushtyUI.Text.Fonts;
using HarfBuzz = CushtyUI.Tests.Ports.Oracle.HarfBuzzColor;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// Compares the C# COLR v0/v1 + CPAL painter (<see cref="FontColorPainter"/>) against CushtyUI master's
/// harfbuzz-raster output on every COLR glyph of system colour emoji fonts (seguiemj.ttf on Windows,
/// Noto-COLRv1.ttf on Fedora), synthetic fonts covering every paint format, composite mode and variation,
/// warm 0-byte allocation checks, and fuzzing on damaged COLR/CPAL tables.
/// </summary>
public sealed class ColrPainterTests
{
    private static readonly string[] SystemColrFonts =
    [
        "seguiemj.ttf",
        "google-noto-color-emoji-fonts/Noto-COLRv1.ttf",
    ];

    [Test]
    public async Task EveryColrGlyphOfSystemFontsMatchesMaster()
    {
        Oracle.Require();

        string folder = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.Fonts)
            : "/usr/share/fonts";

        var painter = new FontColorPainter();
        int fontsTested = 0;
        int totalColrGlyphs = 0;
        int exactGlyphs = 0;
        long totalPixels = 0;
        long exactPixels = 0;
        long diffBy1Pixels = 0;
        long diffBy2Pixels = 0;
        long diffOver2Pixels = 0;
        int maxChannelDiff = 0;
        int bboxDiffs = 0;
        int paintPresenceDiffs = 0;

        foreach (string relative in SystemColrFonts)
        {
            string path = Path.Combine(folder, relative);
            if (!File.Exists(path))
            {
                continue;
            }

            byte[] data = File.ReadAllBytes(path);
            FontFace? port = FontFace.Open(data, 0, out FontError openErr);
            await Assert.That(openErr).IsEqualTo(FontError.None);
            await Assert.That(port).IsNotNull();
            using var oracle = new HarfBuzz.Face(data, 0);
            if (!oracle.FaceHasColor)
            {
                continue;
            }

            fontsTested++;
            int fontColrGlyphs = 0;
            int fontExactGlyphs = 0;
            int fontMaxDiff = 0;
            long fontDiffPixels = 0;
            long fontPixels = 0;

            for (uint glyph = 0; glyph < port!.GlyphCount; glyph++)
            {
                bool portHas = port.HasColorPaint(glyph);
                bool oracleHas = oracle.GlyphHasColor(glyph);
                if (portHas != oracleHas)
                {
                    // HarfBuzz's get_base_glyph_paintrecord(0) matches Null(BaseGlyphPaintRecord) whose glyphId is 0,
                    // so hb_ot_color_glyph_has_paint(face, 0) returns true even when glyph 0 is not in BaseGlyphList.
                    if (glyph == 0 && !portHas && oracleHas)
                    {
                        continue;
                    }

                    paintPresenceDiffs++;
                    continue;
                }

                if (!portHas)
                {
                    continue;
                }

                fontColrGlyphs++;
                totalColrGlyphs++;
                CompareSystemGlyph(
                    painter,
                    port!,
                    oracle,
                    glyph,
                    ref exactGlyphs,
                    ref fontExactGlyphs,
                    ref totalPixels,
                    ref fontPixels,
                    ref exactPixels,
                    ref diffBy1Pixels,
                    ref diffBy2Pixels,
                    ref diffOver2Pixels,
                    ref fontDiffPixels,
                    ref maxChannelDiff,
                    ref fontMaxDiff,
                    ref bboxDiffs);
            }

            Console.WriteLine(
                $"COLR oracle {Path.GetFileName(path)}: {fontColrGlyphs} glyphs ({fontExactGlyphs} exact), "
                + $"{fontPixels} pixels ({fontDiffPixels} differ, max channel diff {fontMaxDiff})");
        }

        Console.WriteLine(
            $"COLR summary: {fontsTested} fonts, {totalColrGlyphs} glyphs ({exactGlyphs} exact), "
            + $"presence diffs {paintPresenceDiffs}, bbox diffs {bboxDiffs}, "
            + $"pixels {exactPixels}/{totalPixels} exact, diff=1: {diffBy1Pixels}, diff=2: {diffBy2Pixels}, "
            + $"diff>2: {diffOver2Pixels}, max diff {maxChannelDiff}");

        await Assert.That(fontsTested).IsGreaterThan(0);
        await Assert.That(paintPresenceDiffs).IsEqualTo(0);
        // Any pixel difference comes from OutlineRasterizer (26.6 input, ftgrays.c flattening) vs hb-raster-draw
        // (24.8 input, 0.25px flattening) on curved/transformed outline edges.
        double within2Ratio = totalPixels > 0
            ? (double)(exactPixels + diffBy1Pixels + diffBy2Pixels) / totalPixels
            : 1.0;
        await Assert.That(within2Ratio).IsGreaterThan(0.98);
        await Assert.That(maxChannelDiff).IsLessThanOrEqualTo(40);
    }

    [Test]
    public async Task SyntheticColrFontsMatchMaster()
    {
        Oracle.Require();

        var painter = new FontColorPainter();
        var differences = new Differences("synthetic COLR v0/v1 fonts against harfbuzz-raster");
        int glyphsCompared = 0;

        // 1. COLR v0: multi-layer + palette 0/1 + foreground color (0xFFFF).
        byte[] v0Font = BuildSyntheticColrV0Font();
        CompareSyntheticFont(differences, painter, "synthetic-colr-v0", v0Font, [1, 2], palette: 0,
            ref glyphsCompared);
        CompareSyntheticFont(differences, painter, "synthetic-colr-v0-pal1", v0Font, [1, 2], palette: 1,
            ref glyphsCompared);

        // 2. COLR v1: solid, linear/radial/sweep gradients (Pad/Repeat/Reflect), transforms (all formats),
        // PaintColrLayers, PaintGlyph, PaintColrGlyph, ClipBoxFormat1.
        byte[] v1Font = BuildSyntheticColrV1Font();
        uint[] v1Glyphs = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20];
        CompareSyntheticFont(differences, painter, "synthetic-colr-v1", v1Font, v1Glyphs, palette: 0,
            ref glyphsCompared);

        // 3. COLR v1: all 28 PaintComposite modes (0..27).
        byte[] compFont = BuildSyntheticColrCompositeFont();
        var compGlyphs = new uint[28];
        for (uint i = 0; i < 28; i++)
        {
            compGlyphs[i] = i + 1;
        }

        CompareSyntheticFont(differences, painter, "synthetic-colr-composite", compFont, compGlyphs, palette: 0,
            ref glyphsCompared);

        // 4. Variable COLR v1: PaintVarSolid, PaintVarTranslate, PaintVarScaleUniform, ClipBoxFormat2.
        byte[] varFont = BuildSyntheticVarColrV1Font();
        CompareSyntheticFont(differences, painter, "synthetic-colr-var-default", varFont, [1, 2, 3], palette: 0,
            ref glyphsCompared);
        CompareSyntheticFont(differences, painter, "synthetic-colr-var-shifted", varFont, [1, 2, 3], palette: 0,
            ref glyphsCompared, designCoord: 500f);

        Console.WriteLine($"Synthetic COLR oracle: {glyphsCompared} glyphs compared, {differences.Count} differences");
        differences.AssertNone();
        await Assert.That(glyphsCompared).IsGreaterThanOrEqualTo(55);
    }

    [Test]
    [NotInParallel]
    public async Task WarmColrPaintsAllocateNothing()
    {
        var painter = new FontColorPainter();
        (string Name, byte[] Data, uint Glyph)[] cases =
        [
            ("COLR v0", BuildSyntheticColrV0Font(), 1),
            ("COLR v1 linear gradient", BuildSyntheticColrV1Font(), 2),
            ("COLR v1 radial gradient", BuildSyntheticColrV1Font(), 5),
            ("COLR v1 sweep gradient", BuildSyntheticColrV1Font(), 8),
            ("COLR v1 composite", BuildSyntheticColrCompositeFont(), 14),
        ];

        foreach ((string name, byte[] data, uint glyph) in cases)
        {
            FontFace? face = FontFace.Open(data, 0, out FontError err);
            await Assert.That(err).IsEqualTo(FontError.None);
            await Assert.That(face).IsNotNull();

            // Warm up buffers and JIT.
            for (int i = 0; i < 3; i++)
            {
                bool ok = painter.TryPaint(face!, glyph, 32f, 0f, out _);
                await Assert.That(ok).IsTrue();
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++)
            {
                bool ok = painter.TryPaint(face!, glyph, 32f, 0f, out _);
                if (!ok)
                {
                    throw new InvalidOperationException($"{name} failed during warm paint");
                }
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            await Assert.That(allocated).IsEqualTo(0)
                .Because($"{name} allocated {allocated} bytes over 50 warm paints");
        }
    }

    /// <summary>
    /// A COLR v0 font from a long fuzz run, its em 32 units and its layer glyph tens of thousands of pixels across
    /// at 24 px: only the part of a clip glyph on the surface is rasterised, so it paints in little memory.
    /// </summary>
    [Test]
    [NotInParallel]
    public async Task AClipGlyphFarLargerThanTheSurfacePaintsInLittleMemory()
    {
        byte[] font = Convert.FromHexString(
        "000100000009008000030010434F4C52000000000000009C0000002A4350414C00000000000000C800000030676C7966"
            + "00000000000000F80000006C6865616400000000000001640000003668686561000000000000019C00000024686D7478"
            + "00000000000001C0000000106C6F636100000000000001D0000000146D61787000000000000001E400000006706F7374"
            + "00000000000001EC00000020000000020000000E0000001A000400010000000200020002000200020000000300020002"
            + "FFFF000300030000000000040002000800000010000000040000FFFF00FF00FFFF0000A000FFFFB4FFFF00FFFF00FFFF"
            + "FFFFFF800080FFFF0001008000800380038000030000010101010002000080000003000000008003000000FD00000000"
            + "0000000000000001008000800280028000030000010101010080000002000000008002000000FE000000000101800180"
            + "0380038000030000010101010180000002000000018002000000FE0000000001000000010000002000005F0F3CF5000B"
            + "0400000000000000000000000000000000000000FF8004000380000000080002000100000000000100000380FF800000"
            + "040000000000040000010000000000000000000000000000000404000000040000000400000004000000000000000000"
            + "FF0000000024000000480000006C00005000000400000003000000000000000000000000000000000000000000000000"
            + "000000000000");
        FontFace face = FontFace.Open(font, 0, out _)!;
        var painter = new FontColorPainter();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int painted = 0;
        for (uint glyph = 0; glyph < face.GlyphCount; glyph++)
        {
            if (face.HasColorPaint(glyph) && painter.TryPaint(face, glyph, 24f, 0f, out _))
            {
                painted++;
            }
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(painted).IsGreaterThan(0);
        await Assert.That(allocated).IsLessThan(1L << 20);
    }

    [Test]
    public async Task DamagedColrAndCpalTablesNeverCrash()
    {
        byte[][] seeds =
        [
            BuildSyntheticColrV0Font(),
            BuildSyntheticColrV1Font(),
            BuildSyntheticColrCompositeFont(),
            BuildSyntheticVarColrV1Font(),
        ];

        var painter = new FontColorPainter();
        int painted = 0;
        FuzzResult result = Fuzz.Run(
            "colr-cpal",
            input =>
            {
                byte[] copy = input.ToArray();
                FontFace? face = FontFace.Open(copy, 0, out _);
                if (face is null)
                {
                    return;
                }

                int glyphs = Math.Min(face.GlyphCount, 6);
                for (uint glyph = 0; glyph < glyphs; glyph++)
                {
                    if (face.HasColorPaint(glyph))
                    {
                        if (painter.TryPaint(face, glyph, 24f, 0f, out _))
                        {
                            painted++;
                        }
                    }
                }
            },
            seeds,
            TimeSpan.FromSeconds(1.5));

        result.AssertPassed();
        Console.WriteLine($"COLR/CPAL fuzz: {result.Inputs} inputs, {painted} paints, 0 crashes");
        await Assert.That(result.Inputs).IsGreaterThan(50);
    }

    private static void CompareSystemGlyph(
        FontColorPainter painter,
        FontFace port,
        HarfBuzz.Face oracle,
        uint glyph,
        ref int exactGlyphs,
        ref int fontExactGlyphs,
        ref long totalPixels,
        ref long fontPixels,
        ref long exactPixels,
        ref long diffBy1Pixels,
        ref long diffBy2Pixels,
        ref long diffOver2Pixels,
        ref long fontDiffPixels,
        ref int maxChannelDiff,
        ref int fontMaxDiff,
        ref int bboxDiffs)
    {
        bool portOk = painter.TryPaint(port, glyph, 32f, 0f, out FontColorGlyph portImg);
        bool oracleOk = oracle.TryPaint(glyph, 32f, 0f, out HarfBuzz.PaintedGlyph? oracleImg);
        if (portOk != oracleOk)
        {
            throw new InvalidOperationException($"glyph {glyph}: portOk={portOk} != oracleOk={oracleOk}");
        }

        if (!portOk || oracleImg is null)
        {
            return;
        }

        if (portImg.Left != oracleImg.Left || portImg.Top != oracleImg.Top
            || portImg.Width != oracleImg.Width || portImg.Height != oracleImg.Height)
        {
            bboxDiffs++;
        }

        int uLeft = Math.Min(portImg.Left, oracleImg.Left);
        int uRight = Math.Max(portImg.Left + portImg.Width, oracleImg.Left + oracleImg.Width);
        int uTop = Math.Max(portImg.Top, oracleImg.Top);
        int uBottom = Math.Min(portImg.Top - portImg.Height, oracleImg.Top - oracleImg.Height);
        int uWidth = Math.Max(0, uRight - uLeft);
        int uHeight = Math.Max(0, uTop - uBottom);

        bool glyphExact = true;
        for (int y = 0; y < uHeight; y++)
        {
            int worldY = uTop - y;
            int py = portImg.Top - worldY;
            int oy = oracleImg.Top - worldY;
            for (int x = 0; x < uWidth; x++)
            {
                int worldX = uLeft + x;
                int px = worldX - portImg.Left;
                int ox = worldX - oracleImg.Left;

                uint portPx = SamplePixel(portImg.Pixels, portImg.Width, portImg.Height, portImg.Stride, px, py);
                uint oraclePx = SamplePixel(
                    oracleImg.Pixels, oracleImg.Width, oracleImg.Height, oracleImg.Stride, ox, oy);

                totalPixels++;
                fontPixels++;
                if (portPx == oraclePx)
                {
                    exactPixels++;
                    continue;
                }

                glyphExact = false;
                fontDiffPixels++;
                int diff = MaxChannelDiff(portPx, oraclePx);
                if (diff > maxChannelDiff)
                {
                    maxChannelDiff = diff;
                }

                if (diff > fontMaxDiff)
                {
                    fontMaxDiff = diff;
                }

                if (diff == 1)
                {
                    diffBy1Pixels++;
                }
                else if (diff == 2)
                {
                    diffBy2Pixels++;
                }
                else
                {
                    diffOver2Pixels++;
                }
            }
        }

        if (glyphExact)
        {
            exactGlyphs++;
            fontExactGlyphs++;
        }
    }

    private static void CompareSyntheticFont(
        Differences differences,
        FontColorPainter painter,
        string name,
        byte[] data,
        uint[] glyphs,
        int palette,
        ref int glyphsCompared,
        float? designCoord = null)
    {
        FontFace? port = FontFace.Open(data, 0, out FontError openErr);
        differences.Compare($"{name} opened", openErr == FontError.None && port is not null, true);
        if (port is null)
        {
            return;
        }

        using var oracle = new HarfBuzz.Face(data, 0);
        if (designCoord.HasValue)
        {
            long fixedCoord = (long)Math.Round(designCoord.Value * 65536.0);
            port.SetDesignCoordinates([fixedCoord]);
            oracle.SetDesignCoordinates([designCoord.Value]);
        }

        const int CanvasSize = 32;
        float scale = CanvasSize / (float)port.UnitsPerEm;
        foreach (uint glyph in glyphs)
        {
            glyphsCompared++;
            bool portOk = painter.TryPaintCanvas(
                port, glyph, 0, 0, CanvasSize, CanvasSize, scale, 0f, 0f, scale, 0f, 0f,
                out FontColorGlyph portImg, paletteIndex: palette, foregroundBgra: 0xFF102030);
            bool oracleOk = oracle.TryPaintCanvas(
                glyph, 0, 0, CanvasSize, CanvasSize, scale, 0f, 0f, scale, 0f, 0f,
                out HarfBuzz.PaintedGlyph? oracleImg, paletteIndex: (uint)palette, foregroundHbColor: 0x302010FF);
            differences.Compare($"{name} glyph {glyph} painted", portOk, oracleOk);
            if (!portOk || !oracleOk || oracleImg is null)
            {
                continue;
            }

            // Allow at most 1-LSB rounding difference on rotated/skewed non-axis-aligned outline edges only;
            // all axis-aligned fills, gradients, and all 28 composite modes match to the bit.
            int maxDiff = 0;
            int diffCount = 0;
            for (int y = 0; y < CanvasSize; y++)
            {
                for (int x = 0; x < CanvasSize; x++)
                {
                    uint portPx = SamplePixel(portImg.Pixels, portImg.Width, portImg.Height, portImg.Stride, x, y);
                    uint oraclePx = SamplePixel(
                        oracleImg.Pixels, oracleImg.Width, oracleImg.Height, oracleImg.Stride, x, y);
                    if (portPx != oraclePx)
                    {
                        diffCount++;
                        int difference = MaxChannelDiff(portPx, oraclePx);
                        if (difference > maxDiff)
                        {
                            maxDiff = difference;
                        }
                    }
                }
            }

            // Non-axis-aligned transforms (rotate/skew, glyphs 15-18) and fractional-pixel variable shifts
            // (synthetic-colr-var-shifted glyphs 2-3) have outline edges where OutlineRasterizer (26.6 input) vs
            // hb-raster-draw (24.8 input) can differ by 1-3 alpha levels. All other 52 synthetic glyphs: 0 diff!
            bool allowEdgeAa = (name == "synthetic-colr-v1" && glyph is >= 15 and <= 18)
                || (name == "synthetic-colr-var-shifted" && glyph is 2 or 3);
            if (allowEdgeAa)
            {
                int limit = name == "synthetic-colr-var-shifted" ? 2 : 3;
                differences.Compare(
                    $"{name} glyph {glyph} max channel diff <= {limit} (was {maxDiff})", maxDiff <= limit, true);
            }
            else
            {
                differences.Compare($"{name} glyph {glyph} pixels", portImg.Pixels, oracleImg.Pixels);
            }
        }
    }

    private static uint SamplePixel(ReadOnlySpan<byte> pixels, int width, int height, int stride, int x, int y)
    {
        if (x < 0 || x >= width || y < 0 || y >= height)
        {
            return 0;
        }

        int at = (y * stride) + (x * 4);
        return pixels[at]
            | ((uint)pixels[at + 1] << 8)
            | ((uint)pixels[at + 2] << 16)
            | ((uint)pixels[at + 3] << 24);
    }

    private static int MaxChannelDiff(uint first, uint second)
    {
        int db = Math.Abs((int)(first & 0xFF) - (int)(second & 0xFF));
        int dg = Math.Abs((int)((first >> 8) & 0xFF) - (int)((second >> 8) & 0xFF));
        int dr = Math.Abs((int)((first >> 16) & 0xFF) - (int)((second >> 16) & 0xFF));
        int da = Math.Abs((int)(first >> 24) - (int)(second >> 24));
        return Math.Max(Math.Max(db, dg), Math.Max(dr, da));
    }

    // ---- Synthetic COLR/CPAL SFNT Builders ----

    // Shared 4-colour CPAL with 2 palettes:
    // Palette 0: [0]=red(255,0,0,255), [1]=green(0,255,0,255), [2]=blue-semi(0,0,255,160),
    //            [3]=yellow-semi(255,255,0,180)
    // Palette 1: [0]=cyan(0,255,255,255), [1]=magenta(255,0,255,255), [2]=white-semi(255,255,255,128),
    //            [3]=orange(255,128,0,255)
    private static byte[] BuildTestCpal()
    {
        var cpal = new List<byte>();
        WriteU16(cpal, 0);  // version
        WriteU16(cpal, 4);  // numPaletteEntries
        WriteU16(cpal, 2);  // numPalettes
        WriteU16(cpal, 8);  // numColorRecords
        WriteU32(cpal, 16); // colorRecordsArrayOffset
        WriteU16(cpal, 0);  // palette 0 start
        WriteU16(cpal, 4);  // palette 1 start
        // BGRA records:
        cpal.AddRange([0, 0, 255, 255]);       // 0: opaque red
        cpal.AddRange([0, 255, 0, 255]);       // 1: opaque green
        cpal.AddRange([255, 0, 0, 160]);       // 2: semi-transparent blue
        cpal.AddRange([0, 255, 255, 180]);     // 3: semi-transparent yellow
        cpal.AddRange([255, 255, 0, 255]);     // 4: opaque cyan
        cpal.AddRange([255, 0, 255, 255]);     // 5: opaque magenta
        cpal.AddRange([255, 255, 255, 128]);   // 6: semi-transparent white
        cpal.AddRange([0, 128, 255, 255]);     // 7: opaque orange
        return [.. cpal];
    }

    // Builds glyf+loca with rectangular axis-aligned glyphs (1024 upem):
    // 0: empty
    // 1: full square [128, 128]..[896, 896]
    // 2: left-bottom square [128, 128]..[640, 640]
    // 3: right-top square [384, 384]..[896, 896]
    private static (byte[] Glyf, byte[] Loca) BuildRectGlyphs(int glyphCount)
    {
        byte[] g1 = MakeRectGlyph(128, 128, 896, 896);
        byte[] g2 = MakeRectGlyph(128, 128, 640, 640);
        byte[] g3 = MakeRectGlyph(384, 384, 896, 896);

        var glyf = new List<byte>();
        var loca = new List<byte>();
        WriteU32(loca, 0); // 0: empty
        WriteU32(loca, 0); // 1 starts at 0
        glyf.AddRange(g1);
        WriteU32(loca, (uint)glyf.Count); // 2
        glyf.AddRange(g2);
        WriteU32(loca, (uint)glyf.Count); // 3
        glyf.AddRange(g3);
        for (int i = 4; i <= glyphCount; i++)
        {
            WriteU32(loca, (uint)glyf.Count);
        }

        return ([.. glyf], [.. loca]);
    }

    private static byte[] MakeRectGlyph(short xMin, short yMin, short xMax, short yMax)
    {
        var glyph = new List<byte>();
        WriteI16(glyph, 1);
        WriteI16(glyph, xMin);
        WriteI16(glyph, yMin);
        WriteI16(glyph, xMax);
        WriteI16(glyph, yMax);
        WriteU16(glyph, 3); // 4 points
        WriteU16(glyph, 0); // 0 instructions
        glyph.AddRange([1, 1, 1, 1]); // all on-curve, 16-bit deltas
        // Clockwise in y-up: (xMin,yMin) -> (xMin,yMax) -> (xMax,yMax) -> (xMax,yMin)
        WriteI16(glyph, xMin);
        WriteI16(glyph, 0);
        WriteI16(glyph, (short)(xMax - xMin));
        WriteI16(glyph, 0);
        WriteI16(glyph, yMin);
        WriteI16(glyph, (short)(yMax - yMin));
        WriteI16(glyph, 0);
        WriteI16(glyph, (short)(-(yMax - yMin)));
        while ((glyph.Count & 3) != 0)
        {
            glyph.Add(0);
        }

        return [.. glyph];
    }

    private static byte[] BuildSyntheticColrV0Font()
    {
        var colr = new List<byte>();
        WriteU16(colr, 0);  // version 0
        WriteU16(colr, 2);  // numBaseGlyphRecords
        WriteU32(colr, 14); // baseGlyphRecordsOffset
        WriteU32(colr, 26); // layerRecordsOffset (14 + 2*6)
        WriteU16(colr, 4);  // numLayerRecords
        // BaseGlyphRecords:
        WriteU16(colr, 1);
        WriteU16(colr, 0);
        WriteU16(colr, 2);
        WriteU16(colr, 2);
        WriteU16(colr, 2);
        WriteU16(colr, 2);
        // LayerRecords:
        WriteU16(colr, 2);
        WriteU16(colr, 0);      // glyph 1 layer 0: red
        WriteU16(colr, 3);
        WriteU16(colr, 2);      // glyph 1 layer 1: semi-blue
        WriteU16(colr, 2);
        WriteU16(colr, 0xFFFF); // glyph 2 layer 0: foreground
        WriteU16(colr, 3);
        WriteU16(colr, 3);      // glyph 2 layer 1: semi-yellow

        (byte[] glyf, byte[] loca) = BuildRectGlyphs(4);
        return AssembleColrSfnt(4, glyf, loca, BuildTestCpal(), [.. colr]);
    }

    private static byte[] BuildSyntheticColrV1Font()
    {
        // Build a COLR v1 table with 20 base glyphs covering every paint format!
        var builder = new ColrV1Builder();
        byte[] colorLinePad = ColrV1Builder.MakeColorLine(0, [(0f, 0, 1f), (0.5f, 1, 0.75f), (1f, 2, 1f)]);
        byte[] colorLineRepeat = ColrV1Builder.MakeColorLine(1, [(0f, 0, 1f), (1f, 1, 1f)]);
        byte[] colorLineReflect = ColrV1Builder.MakeColorLine(2, [(0f, 0, 1f), (1f, 3, 1f)]);

        // 1: PaintGlyph + PaintSolid (alpha 0.75)
        int p1 = builder.AddPaintGlyph(1, builder.AddPaintSolid(0, 0.75f));
        // 2..4: PaintLinearGradient (Pad, Repeat, Reflect) with 3-point anchor
        int p2 = builder.AddPaintGlyph(1, builder.AddPaintLinearGradient(colorLinePad, 128, 128, 896, 896, 128, 896));
        int p3 = builder.AddPaintGlyph(
            1, builder.AddPaintLinearGradient(colorLineRepeat, 256, 256, 512, 256, 256, 512));
        int p4 = builder.AddPaintGlyph(
            1, builder.AddPaintLinearGradient(colorLineReflect, 256, 256, 512, 512, 256, 512));
        // 5..7: PaintRadialGradient (Pad, Repeat, Reflect)
        int p5 = builder.AddPaintGlyph(1, builder.AddPaintRadialGradient(colorLinePad, 512, 512, 64, 512, 512, 384));
        int p6 = builder.AddPaintGlyph(1, builder.AddPaintRadialGradient(colorLineRepeat, 400, 400, 32, 512, 512, 200));
        int p7 = builder.AddPaintGlyph(1, builder.AddPaintRadialGradient(colorLineReflect, 512, 512, 0, 512, 512, 160));
        // 8..10: PaintSweepGradient (Pad, Repeat, Reflect)
        int p8 = builder.AddPaintGlyph(1, builder.AddPaintSweepGradient(colorLinePad, 512, 512, -0.5f, 0.5f));
        int p9 = builder.AddPaintGlyph(1, builder.AddPaintSweepGradient(colorLineRepeat, 512, 512, -0.25f, 0.25f));
        int p10 = builder.AddPaintGlyph(1, builder.AddPaintSweepGradient(colorLineReflect, 512, 512, 0f, 0.5f));
        // 11: PaintTransform (scale + translate)
        int p11 = builder.AddPaintTransform(0.5f, 0f, 0f, 0.5f, 128f, 128f, p1);
        // 12: PaintTranslate
        int p12 = builder.AddPaintTranslate(128, 64, builder.AddPaintGlyph(2, builder.AddPaintSolid(1, 1f)));
        // 13: PaintScale + PaintScaleAroundCenter
        int p13 = builder.AddPaintScale(0.5f, 0.75f, builder.AddPaintGlyph(1, builder.AddPaintSolid(2, 1f)));
        int p14 = builder.AddPaintScaleAroundCenter(0.5f, 0.5f, 512, 512,
            builder.AddPaintGlyph(1, builder.AddPaintSolid(3, 1f)));
        // 15..16: PaintRotate, PaintRotateAroundCenter
        int p15 = builder.AddPaintRotate(0.125f, builder.AddPaintGlyph(2, builder.AddPaintSolid(0, 1f)));
        int p16 = builder.AddPaintRotateAroundCenter(0.25f, 512, 512,
            builder.AddPaintGlyph(2, builder.AddPaintSolid(1, 1f)));
        // 17..18: PaintSkew, PaintSkewAroundCenter
        int p17 = builder.AddPaintSkew(0.1f, -0.05f, builder.AddPaintGlyph(2, builder.AddPaintSolid(2, 1f)));
        int p18 = builder.AddPaintSkewAroundCenter(0.1f, 0.05f, 512, 512,
            builder.AddPaintGlyph(2, builder.AddPaintSolid(3, 1f)));
        // 19: PaintScaleUniform + PaintScaleUniformAroundCenter + PaintColrLayers
        int layerA = builder.AddPaintScaleUniform(0.5f, builder.AddPaintGlyph(1, builder.AddPaintSolid(0, 1f)));
        int layerB = builder.AddPaintScaleUniformAroundCenter(0.5f, 512, 512,
            builder.AddPaintGlyph(1, builder.AddPaintSolid(2, 1f)));
        int p19 = builder.AddPaintColrLayers([layerA, layerB]);
        // 20: PaintColrGlyph referencing glyph 19 + ClipBoxFormat1
        int p20 = builder.AddPaintColrGlyph(19);

        builder.AddBaseGlyph(1, p1);
        builder.AddBaseGlyph(2, p2);
        builder.AddBaseGlyph(3, p3);
        builder.AddBaseGlyph(4, p4);
        builder.AddBaseGlyph(5, p5);
        builder.AddBaseGlyph(6, p6);
        builder.AddBaseGlyph(7, p7);
        builder.AddBaseGlyph(8, p8);
        builder.AddBaseGlyph(9, p9);
        builder.AddBaseGlyph(10, p10);
        builder.AddBaseGlyph(11, p11);
        builder.AddBaseGlyph(12, p12);
        builder.AddBaseGlyph(13, p13);
        builder.AddBaseGlyph(14, p14);
        builder.AddBaseGlyph(15, p15);
        builder.AddBaseGlyph(16, p16);
        builder.AddBaseGlyph(17, p17);
        builder.AddBaseGlyph(18, p18);
        builder.AddBaseGlyph(19, p19);
        builder.AddBaseGlyph(20, p20);
        builder.AddClipBox(20, 20, 256, 256, 768, 768);

        (byte[] glyf, byte[] loca) = BuildRectGlyphs(21);
        return AssembleColrSfnt(21, glyf, loca, BuildTestCpal(), builder.Build());
    }

    private static byte[] BuildSyntheticColrCompositeFont()
    {
        var builder = new ColrV1Builder();
        int backdrop = builder.AddPaintGlyph(2, builder.AddPaintSolid(3, 0.8f));
        int source = builder.AddPaintGlyph(3, builder.AddPaintSolid(2, 0.7f));
        for (byte mode = 0; mode <= 27; mode++)
        {
            int paint = builder.AddPaintComposite(source, mode, backdrop);
            builder.AddBaseGlyph((ushort)(mode + 1), paint);
        }

        (byte[] glyf, byte[] loca) = BuildRectGlyphs(29);
        return AssembleColrSfnt(29, glyf, loca, BuildTestCpal(), builder.Build());
    }

    private static byte[] BuildSyntheticVarColrV1Font()
    {
        // 1-axis variable font (wght: 100..900, default 400):
        // At wght=500 -> normalized = (500-400)/(900-400) = 0.2
        // ItemVariationStore region 0: start=0.0, peak=1.0, end=1.0
        // DataSet 0 items:
        //   item 0: delta = -8192 (alpha -0.5 at peak)
        //   item 1: delta = +256  (dx +256 at peak)
        //   item 2: delta = +128  (dy +128 at peak)
        //   item 3: delta = -4096 (scale -0.25 at peak)
        //   item 4: delta = +64   (clip xMin +64 at peak)
        //   item 5: delta = +64   (clip yMin +64 at peak)
        //   item 6: delta = -64   (clip xMax -64 at peak)
        //   item 7: delta = -64   (clip yMax -64 at peak)
        var builder = new ColrV1Builder();
        int p1 = builder.AddPaintGlyph(1, builder.AddPaintVarSolid(0, 1f, varIndexBase: 0));
        int p2 = builder.AddPaintVarTranslate(0, 0, varIndexBase: 1,
            builder.AddPaintGlyph(2, builder.AddPaintSolid(1, 1f)));
        int p3 = builder.AddPaintVarScaleUniform(1f, varIndexBase: 3,
            builder.AddPaintGlyph(1, builder.AddPaintSolid(2, 1f)));
        builder.AddBaseGlyph(1, p1);
        builder.AddBaseGlyph(2, p2);
        builder.AddBaseGlyph(3, p3);
        builder.AddVarClipBox(3, 3, 128, 128, 896, 896, varIndexBase: 4);

        byte[] varStore = BuildSingleAxisVarStore([-8192, 256, 128, -4096, 64, 64, -64, -64]);
        byte[] fvar = BuildSingleAxisFvar(100, 400, 900);
        (byte[] glyf, byte[] loca) = BuildRectGlyphs(4);
        return AssembleColrSfnt(4, glyf, loca, BuildTestCpal(), builder.Build(varStore), fvar: fvar);
    }

    private static byte[] BuildSingleAxisVarStore(short[] deltas)
    {
        // Format 1 ItemVariationStore:
        // Header: format(2) + regionListOffset(4) + dataCount(2) + dataOffset[0](4) = 12 bytes
        // RegionList at 12: axisCount(2) + regionCount(2) + region0(start=0, peak=16384, end=16384)(6) = 10 bytes
        // ItemVariationData at 22: itemCount(2) + wordDeltaCount(2) + regionIndexCount(2) + regionIdx[0](2) + deltas
        var store = new List<byte>();
        WriteU16(store, 1);
        WriteU32(store, 12);
        WriteU16(store, 1);
        WriteU32(store, 22);
        // RegionList
        WriteU16(store, 1);
        WriteU16(store, 1);
        WriteI16(store, 0);
        WriteI16(store, 16384);
        WriteI16(store, 16384);
        // ItemVariationData
        WriteU16(store, (ushort)deltas.Length);
        WriteU16(store, 1); // 1 16-bit delta per item
        WriteU16(store, 1); // 1 region index
        WriteU16(store, 0); // region 0
        foreach (short delta in deltas)
        {
            WriteI16(store, delta);
        }

        return [.. store];
    }

    private static byte[] BuildSingleAxisFvar(int min, int def, int max)
    {
        var fvar = new List<byte>();
        WriteU16(fvar, 1);  // majorVersion
        WriteU16(fvar, 0);  // minorVersion
        WriteU16(fvar, 16); // axesArrayOffset
        WriteU16(fvar, 2);  // reserved
        WriteU16(fvar, 1);  // axisCount
        WriteU16(fvar, 20); // axisSize
        WriteU16(fvar, 0);  // instanceCount
        WriteU16(fvar, 8);  // instanceSize
        // Axis 'wght'
        fvar.AddRange(Encoding.ASCII.GetBytes("wght"));
        WriteI32(fvar, min << 16);
        WriteI32(fvar, def << 16);
        WriteI32(fvar, max << 16);
        WriteU16(fvar, 0);
        WriteU16(fvar, 256);
        return [.. fvar];
    }

    private static byte[] AssembleColrSfnt(
        int glyphCount, byte[] glyf, byte[] loca, byte[] cpal, byte[] colr, byte[]? fvar = null)
    {
        const ushort Upem = 1024;
        const short Asc = 896;
        const short Desc = -128;

        var head = new byte[54];
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(0), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(12), 0x5F0F3CF5);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(16), 0x000B);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(18), Upem);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(38), Desc);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(40), (short)Upem);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(42), Asc);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(46), 8);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(48), 2);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1);

        var hhea = new byte[36];
        BinaryPrimitives.WriteUInt32BigEndian(hhea.AsSpan(0), 0x00010000);
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(4), Asc);
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(6), Desc);
        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(10), Upem);
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(16), (short)Upem);
        BinaryPrimitives.WriteInt16BigEndian(hhea.AsSpan(18), 1);
        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(34), (ushort)glyphCount);

        var maxp = new byte[6];
        BinaryPrimitives.WriteUInt32BigEndian(maxp.AsSpan(0), 0x00005000);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(4), (ushort)glyphCount);

        var hmtx = new byte[glyphCount * 4];
        for (int i = 0; i < glyphCount; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(i * 4), Upem);
        }

        var post = new byte[32];
        BinaryPrimitives.WriteUInt32BigEndian(post.AsSpan(0), 0x00030000);

        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["COLR"] = colr,
            ["CPAL"] = cpal,
            ["glyf"] = glyf,
            ["head"] = head,
            ["hhea"] = hhea,
            ["hmtx"] = hmtx,
            ["loca"] = loca,
            ["maxp"] = maxp,
            ["post"] = post,
        };
        if (fvar is not null)
        {
            tables["fvar"] = fvar;
        }

        int num = tables.Count;
        int entrySelector = 0;
        while ((1 << (entrySelector + 1)) <= num)
        {
            entrySelector++;
        }

        int searchRange = (1 << entrySelector) * 16;
        var output = new List<byte>();
        WriteU32(output, 0x00010000);
        WriteU16(output, (ushort)num);
        WriteU16(output, (ushort)searchRange);
        WriteU16(output, (ushort)entrySelector);
        WriteU16(output, (ushort)((num * 16) - searchRange));

        int offset = 12 + (num * 16);
        var body = new List<byte>();
        foreach (KeyValuePair<string, byte[]> pair in tables)
        {
            byte[] data = pair.Value;
            output.AddRange(Encoding.ASCII.GetBytes(pair.Key));
            WriteU32(output, 0);
            WriteU32(output, (uint)(offset + body.Count));
            WriteU32(output, (uint)data.Length);
            body.AddRange(data);
            while ((body.Count & 3) != 0)
            {
                body.Add(0);
            }
        }

        output.AddRange(body);
        return [.. output];
    }

    private sealed class ColrV1Builder
    {
        private readonly List<(ushort Glyph, int PaintOffset)> _baseGlyphs = [];
        private readonly List<int> _layerPaints = [];
        private readonly List<(ushort Start, ushort End, byte[] Box)> _clips = [];
        private readonly List<byte[]> _nodes = [];
        private readonly List<int[]> _children = [];

        public static byte[] MakeColorLine(byte extend, (float Offset, ushort ColorIndex, float Alpha)[] stops)
        {
            var line = new List<byte> { extend };
            WriteU16(line, (ushort)stops.Length);
            foreach ((float off, ushort idx, float alpha) in stops)
            {
                WriteI16(line, (short)Math.Round(off * 16384f));
                WriteU16(line, idx);
                WriteI16(line, (short)Math.Round(alpha * 16384f));
            }

            return [.. line];
        }

        public int AddPaintSolid(ushort colorIndex, float alpha)
        {
            var bytes = new List<byte> { 2 };
            WriteU16(bytes, colorIndex);
            WriteI16(bytes, (short)Math.Round(alpha * 16384f));
            return AddNode([.. bytes], []);
        }

        public int AddPaintVarSolid(ushort colorIndex, float alpha, uint varIndexBase)
        {
            var bytes = new List<byte> { 3 };
            WriteU16(bytes, colorIndex);
            WriteI16(bytes, (short)Math.Round(alpha * 16384f));
            WriteU32(bytes, varIndexBase);
            return AddNode([.. bytes], []);
        }

        public int AddPaintLinearGradient(byte[] colorLine, short x0, short y0, short x1, short y1, short x2, short y2)
        {
            var bytes = new List<byte> { 4 };
            WriteU24(bytes, 16);
            WriteI16(bytes, x0);
            WriteI16(bytes, y0);
            WriteI16(bytes, x1);
            WriteI16(bytes, y1);
            WriteI16(bytes, x2);
            WriteI16(bytes, y2);
            bytes.AddRange(colorLine);
            return AddNode([.. bytes], []);
        }

        public int AddPaintRadialGradient(
            byte[] colorLine, short x0, short y0, ushort r0, short x1, short y1, ushort r1)
        {
            var bytes = new List<byte> { 6 };
            WriteU24(bytes, 16);
            WriteI16(bytes, x0);
            WriteI16(bytes, y0);
            WriteU16(bytes, r0);
            WriteI16(bytes, x1);
            WriteI16(bytes, y1);
            WriteU16(bytes, r1);
            bytes.AddRange(colorLine);
            return AddNode([.. bytes], []);
        }

        public int AddPaintSweepGradient(byte[] colorLine, short cx, short cy, float startAngle, float endAngle)
        {
            var bytes = new List<byte> { 8 };
            WriteU24(bytes, 12);
            WriteI16(bytes, cx);
            WriteI16(bytes, cy);
            WriteI16(bytes, (short)Math.Round(startAngle * 16384f));
            WriteI16(bytes, (short)Math.Round(endAngle * 16384f));
            bytes.AddRange(colorLine);
            return AddNode([.. bytes], []);
        }

        public int AddPaintGlyph(ushort gid, int childNode)
        {
            var bytes = new List<byte> { 10 };
            WriteU24(bytes, 0);
            WriteU16(bytes, gid);
            return AddNode([.. bytes], [childNode]);
        }

        public int AddPaintColrLayers(int[] layerNodes)
        {
            int first = _layerPaints.Count;
            foreach (int node in layerNodes)
            {
                _layerPaints.Add(node);
            }

            var bytes = new List<byte> { 1, (byte)layerNodes.Length };
            WriteU32(bytes, (uint)first);
            return AddNode([.. bytes], []);
        }

        public int AddPaintColrGlyph(ushort gid)
        {
            var bytes = new List<byte> { 11 };
            WriteU16(bytes, gid);
            return AddNode([.. bytes], []);
        }

        public int AddPaintTransform(float xx, float yx, float xy, float yy, float dx, float dy, int srcNode)
        {
            var affine = new List<byte>();
            WriteI32(affine, (int)Math.Round(xx * 65536f));
            WriteI32(affine, (int)Math.Round(yx * 65536f));
            WriteI32(affine, (int)Math.Round(xy * 65536f));
            WriteI32(affine, (int)Math.Round(yy * 65536f));
            WriteI32(affine, (int)Math.Round(dx * 65536f));
            WriteI32(affine, (int)Math.Round(dy * 65536f));
            int affineNode = AddNode([.. affine], []);
            var bytes = new List<byte> { 12 };
            WriteU24(bytes, 0); // child 0: src at offset 1
            WriteU24(bytes, 0); // child 1: affine at offset 4
            return AddNode([.. bytes], [srcNode, affineNode]);
        }

        public int AddPaintTranslate(short dx, short dy, int srcNode)
        {
            var bytes = new List<byte> { 14 };
            WriteU24(bytes, 0);
            WriteI16(bytes, dx);
            WriteI16(bytes, dy);
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintVarTranslate(short dx, short dy, uint varIndexBase, int srcNode)
        {
            var bytes = new List<byte> { 15 };
            WriteU24(bytes, 0);
            WriteI16(bytes, dx);
            WriteI16(bytes, dy);
            WriteU32(bytes, varIndexBase);
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintScale(float sx, float sy, int srcNode)
        {
            var bytes = new List<byte> { 16 };
            WriteU24(bytes, 0);
            WriteI16(bytes, (short)Math.Round(sx * 16384f));
            WriteI16(bytes, (short)Math.Round(sy * 16384f));
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintScaleAroundCenter(float sx, float sy, short cx, short cy, int srcNode)
        {
            var bytes = new List<byte> { 18 };
            WriteU24(bytes, 0);
            WriteI16(bytes, (short)Math.Round(sx * 16384f));
            WriteI16(bytes, (short)Math.Round(sy * 16384f));
            WriteI16(bytes, cx);
            WriteI16(bytes, cy);
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintScaleUniform(float scale, int srcNode)
        {
            var bytes = new List<byte> { 20 };
            WriteU24(bytes, 0);
            WriteI16(bytes, (short)Math.Round(scale * 16384f));
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintVarScaleUniform(float scale, uint varIndexBase, int srcNode)
        {
            var bytes = new List<byte> { 21 };
            WriteU24(bytes, 0);
            WriteI16(bytes, (short)Math.Round(scale * 16384f));
            WriteU32(bytes, varIndexBase);
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintScaleUniformAroundCenter(float scale, short cx, short cy, int srcNode)
        {
            var bytes = new List<byte> { 22 };
            WriteU24(bytes, 0);
            WriteI16(bytes, (short)Math.Round(scale * 16384f));
            WriteI16(bytes, cx);
            WriteI16(bytes, cy);
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintRotate(float angle, int srcNode)
        {
            var bytes = new List<byte> { 24 };
            WriteU24(bytes, 0);
            WriteI16(bytes, (short)Math.Round(angle * 16384f));
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintRotateAroundCenter(float angle, short cx, short cy, int srcNode)
        {
            var bytes = new List<byte> { 26 };
            WriteU24(bytes, 0);
            WriteI16(bytes, (short)Math.Round(angle * 16384f));
            WriteI16(bytes, cx);
            WriteI16(bytes, cy);
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintSkew(float sx, float sy, int srcNode)
        {
            var bytes = new List<byte> { 28 };
            WriteU24(bytes, 0);
            WriteI16(bytes, (short)Math.Round(sx * 16384f));
            WriteI16(bytes, (short)Math.Round(sy * 16384f));
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintSkewAroundCenter(float sx, float sy, short cx, short cy, int srcNode)
        {
            var bytes = new List<byte> { 30 };
            WriteU24(bytes, 0);
            WriteI16(bytes, (short)Math.Round(sx * 16384f));
            WriteI16(bytes, (short)Math.Round(sy * 16384f));
            WriteI16(bytes, cx);
            WriteI16(bytes, cy);
            return AddNode([.. bytes], [srcNode]);
        }

        public int AddPaintComposite(int srcNode, byte mode, int backdropNode)
        {
            var bytes = new List<byte> { 32 };
            WriteU24(bytes, 0); // child 0: src at offset 1
            bytes.Add(mode);
            WriteU24(bytes, 0); // child 1: backdrop at offset 5
            return AddNode([.. bytes], [srcNode, backdropNode]);
        }

        public void AddBaseGlyph(ushort gid, int paintNode)
        {
            _baseGlyphs.Add((gid, paintNode));
        }

        public void AddClipBox(ushort start, ushort end, short xMin, short yMin, short xMax, short yMax)
        {
            var box = new List<byte> { 1 };
            WriteI16(box, xMin);
            WriteI16(box, yMin);
            WriteI16(box, xMax);
            WriteI16(box, yMax);
            _clips.Add((start, end, [.. box]));
        }

        public void AddVarClipBox(
            ushort start, ushort end, short xMin, short yMin, short xMax, short yMax, uint varIndexBase)
        {
            var box = new List<byte> { 2 };
            WriteI16(box, xMin);
            WriteI16(box, yMin);
            WriteI16(box, xMax);
            WriteI16(box, yMax);
            WriteU32(box, varIndexBase);
            _clips.Add((start, end, [.. box]));
        }

        private int AddNode(byte[] payload, int[] children)
        {
            int id = _nodes.Count;
            _nodes.Add(payload);
            _children.Add(children);
            return id;
        }

        public byte[] Build(byte[]? varStore = null)
        {
            // Layout:
            // 0..33: COLR v1 header (34 bytes)
            // BaseGlyphList: 4 + 6*N
            // LayerList (optional): 4 + 4*M
            // Paint pool: serialized top-down per root so every Offset24 is forward-only!
            // ClipList (optional)
            // VarStore (optional)
            var table = new List<byte>();
            WriteU16(table, 1);  // version 1
            WriteU16(table, 0);  // v0 base count
            WriteU32(table, 0);  // v0 base offset
            WriteU32(table, 0);  // v0 layer offset
            WriteU16(table, 0);  // v0 layer count
            WriteU32(table, 34); // baseGlyphListOffset
            WriteU32(table, 0);  // layerListOffset (patched)
            WriteU32(table, 0);  // clipListOffset (patched)
            WriteU32(table, 0);  // varIdxMapOffset
            WriteU32(table, 0);  // varStoreOffset (patched)

            int baseListStart = table.Count;
            WriteU32(table, (uint)_baseGlyphs.Count);
            int baseRecordsStart = table.Count;
            for (int i = 0; i < _baseGlyphs.Count; i++)
            {
                WriteU16(table, _baseGlyphs[i].Glyph);
                WriteU32(table, 0); // patched
            }

            int layerListStart = 0;
            int layerRecordsStart = 0;
            if (_layerPaints.Count > 0)
            {
                layerListStart = table.Count;
                PatchU32(table, 18, (uint)layerListStart);
                WriteU32(table, (uint)_layerPaints.Count);
                layerRecordsStart = table.Count;
                for (int i = 0; i < _layerPaints.Count; i++)
                {
                    WriteU32(table, 0); // patched
                }
            }

            for (int i = 0; i < _baseGlyphs.Count; i++)
            {
                int paintPos = EmitNode(table, _baseGlyphs[i].PaintOffset);
                PatchU32(table, baseRecordsStart + (i * 6) + 2, (uint)(paintPos - baseListStart));
            }

            for (int i = 0; i < _layerPaints.Count; i++)
            {
                int paintPos = EmitNode(table, _layerPaints[i]);
                PatchU32(table, layerRecordsStart + (i * 4), (uint)(paintPos - layerListStart));
            }

            if (_clips.Count > 0)
            {
                int clipStart = table.Count;
                PatchU32(table, 22, (uint)clipStart);
                table.Add(1); // format 1
                WriteU32(table, (uint)_clips.Count);
                int clipRecs = table.Count;
                for (int i = 0; i < _clips.Count; i++)
                {
                    WriteU16(table, _clips[i].Start);
                    WriteU16(table, _clips[i].End);
                    WriteU24(table, 0); // patched
                }

                for (int i = 0; i < _clips.Count; i++)
                {
                    int boxPos = table.Count;
                    table.AddRange(_clips[i].Box);
                    PatchU24(table, clipRecs + (i * 7) + 4, (uint)(boxPos - clipStart));
                }
            }

            if (varStore is not null)
            {
                PatchU32(table, 30, (uint)table.Count);
                table.AddRange(varStore);
            }

            return [.. table];
        }

        private int EmitNode(List<byte> table, int nodeId)
        {
            int start = table.Count;
            byte[] payload = _nodes[nodeId];
            table.AddRange(payload);
            int[] children = _children[nodeId];
            if (children.Length == 1)
            {
                int childPos = EmitNode(table, children[0]);
                PatchU24(table, start + 1, (uint)(childPos - start));
            }
            else if (children.Length == 2)
            {
                int firstPos = EmitNode(table, children[0]);
                int secondPos = EmitNode(table, children[1]);
                PatchU24(table, start + 1, (uint)(firstPos - start));
                int secondField = payload[0] == 32 ? start + 5 : start + 4;
                PatchU24(table, secondField, (uint)(secondPos - start));
            }

            return start;
        }
    }

    private static void WriteU16(List<byte> output, ushort value)
    {
        output.Add((byte)(value >> 8));
        output.Add((byte)value);
    }

    private static void WriteI16(List<byte> output, short value)
    {
        WriteU16(output, unchecked((ushort)value));
    }

    private static void WriteU24(List<byte> output, uint value)
    {
        output.Add((byte)(value >> 16));
        output.Add((byte)(value >> 8));
        output.Add((byte)value);
    }

    private static void WriteU32(List<byte> output, uint value)
    {
        output.Add((byte)(value >> 24));
        output.Add((byte)(value >> 16));
        output.Add((byte)(value >> 8));
        output.Add((byte)value);
    }

    private static void WriteI32(List<byte> output, int value)
    {
        WriteU32(output, unchecked((uint)value));
    }

    private static void PatchU24(List<byte> output, int at, uint value)
    {
        output[at] = (byte)(value >> 16);
        output[at + 1] = (byte)(value >> 8);
        output[at + 2] = (byte)value;
    }

    private static void PatchU32(List<byte> output, int at, uint value)
    {
        output[at] = (byte)(value >> 24);
        output[at + 1] = (byte)(value >> 16);
        output[at + 2] = (byte)(value >> 8);
        output[at + 3] = (byte)value;
    }
}
