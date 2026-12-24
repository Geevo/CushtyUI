using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CushtyUI.Text.Fonts;
using FreeType = CushtyUI.Tests.Ports.Oracle.FreeTypeTables;

namespace CushtyUI.Tests.Ports;

public partial class FontTableTests
{
    private static readonly string[] ExtraBitmapFontPaths =
    [
        "/usr/share/fonts/google-noto-emoji-color-fonts/NotoColorEmoji.ttf",
        "/usr/share/fonts/google-noto-color-emoji-fonts/NotoColorEmoji.ttf",
        "/usr/share/fonts/noto-emoji/NotoColorEmoji.ttf",
        "/usr/share/fonts/truetype/noto/NotoColorEmoji.ttf",
        "/opt/android-studio/plugins/design-tools/resources/layoutlib/data/fonts/NotoColorEmojiFlags.ttf",
        "/var/lib/flatpak/runtime/org.freedesktop.Platform/x86_64/26.08/active/files/share/fonts/"
            + "noto-emoji/NotoColorEmoji.ttf",
    ];

    /// <summary>
    /// Every strike and every glyph of every colour or embedded-bitmap font available on this machine compared with
    /// FreeType 2.14.3's FT_Select_Size + FT_Load_Glyph(FT_LOAD_COLOR | FT_LOAD_RENDER): same fixed sizes, size
    /// metrics, glyph metrics and premultiplied BGRA (or mono/grey) pixels, 0 differences.
    /// </summary>
    [Test]
    public async Task ColorAndBitmapFontsMatchFreeType()
    {
        Oracle.Require();

        var differences = new Differences("colour and embedded bitmap glyphs against FreeType");
        var bitmap = new FontGlyphBitmap();
        int filesCompared = 0;
        int facesCompared = 0;
        int strikesCompared = 0;
        int glyphsCompared = 0;
        int colorGlyphsCompared = 0;

        foreach (Font font in LoadBitmapFonts())
        {
            int count = FontFile.CountFaces(font.Data);
            bool anyStrike = false;
            for (int faceIndex = 0; faceIndex < Math.Min(count, 64); faceIndex++)
            {
                string faceName = count > 1 ? $"{font.Name}#{faceIndex}" : font.Name;
                using FreeType.Face? oracle = FreeType.Face.Open(font.Data, faceIndex, out _);
                FontFace? port = FontFace.Open(font.Data, faceIndex, out _);
                if (oracle is null || port is null || (oracle.FaceFlags & TrickyFlag) != 0)
                {
                    continue;
                }

                if (oracle.FixedSizeCount == 0 && port.FixedSizeCount == 0)
                {
                    continue;
                }

                anyStrike = true;
                facesCompared++;
                CompareBitmapFace(
                    differences,
                    faceName,
                    port,
                    oracle,
                    bitmap,
                    ref strikesCompared,
                    ref glyphsCompared,
                    ref colorGlyphsCompared);
            }

            if (anyStrike)
            {
                filesCompared++;
            }
        }

        Console.WriteLine(
            $"Bitmap oracle: {filesCompared} files, {facesCompared} faces, {strikesCompared} strikes, "
            + $"{glyphsCompared} glyphs ({colorGlyphsCompared} BGRA)");
        differences.AssertNone();
        await Assert.That(filesCompared).IsGreaterThan(0);
        await Assert.That(colorGlyphsCompared).IsGreaterThan(0);
    }

    /// <summary>
    /// Synthetic CBDT/CBLC (formats 17/18/19, index 1..5, semi-transparent PNGs), sbix (RGBA/RGB/palette/16-bit/
    /// interlaced PNGs, dupe, flip, glyf contour bbox shift, overlay, missing bitmap, unsupported tags) and EBDT/EBLC
    /// (bit depths 1/2/4/8/32, byte/bit aligned, compound formats 8/9) compared against FreeType, 0 differences.
    /// </summary>
    [Test]
    public async Task SyntheticSbixCbdtAndEbdtFontsMatchFreeType()
    {
        Oracle.Require();

        (string Name, byte[] Data)[] fonts =
        [
            ("synthetic-sbix.ttf", BuildSyntheticSbixFont(overlay: false)),
            ("synthetic-sbix-overlay.ttf", BuildSyntheticSbixFont(overlay: true)),
            ("synthetic-cbdt.ttf", BuildSyntheticCbdtFont()),
            ("synthetic-ebdt.ttf", BuildSyntheticEbdtFont()),
        ];

        var differences = new Differences("synthetic bitmap fonts against FreeType");
        var bitmap = new FontGlyphBitmap();
        int strikesCompared = 0;
        int glyphsCompared = 0;
        int colorGlyphsCompared = 0;

        foreach ((string name, byte[] data) in fonts)
        {
            using FreeType.Face? oracle = FreeType.Face.Open(data, 0, out int oracleErr);
            FontFace? port = FontFace.Open(data, 0, out FontError portErr);
            differences.Compare($"{name} opened (port {portErr}, FreeType {oracleErr})", port != null, oracle != null);
            if (oracle is null || port is null)
            {
                continue;
            }

            CompareBitmapFace(
                differences,
                name,
                port,
                oracle,
                bitmap,
                ref strikesCompared,
                ref glyphsCompared,
                ref colorGlyphsCompared);
        }

        Console.WriteLine(
            $"Synthetic bitmap oracle: {fonts.Length} fonts, {strikesCompared} strikes, "
            + $"{glyphsCompared} glyphs ({colorGlyphsCompared} BGRA)");
        differences.AssertNone();
        await Assert.That(glyphsCompared).IsGreaterThan(20);
        await Assert.That(colorGlyphsCompared).IsGreaterThan(10);
    }

    /// <summary>
    /// Warm bitmap glyph loads (CBDT PNG, sbix PNG + flip, EBDT mono/grey/compound) allocate 0 bytes.
    /// </summary>
    [Test]
    [NotInParallel]
    public async Task WarmBitmapGlyphLoadsAllocateNothing()
    {
        (string Name, byte[] Data, int Strike, uint Glyph)[] cases =
        [
            ("CbdtTest 32", OwnFont("CbdtTest.ttf"), 0, 1),
            ("CbdtTest 64", OwnFont("CbdtTest.ttf"), 1, 1),
            ("sbix png", BuildSyntheticSbixFont(overlay: false), 0, 1),
            ("sbix flip", BuildSyntheticSbixFont(overlay: false), 0, 3),
            ("ebdt mono", BuildSyntheticEbdtFont(), 0, 1),
            ("ebdt compound", BuildSyntheticEbdtFont(), 0, 4),
        ];

        var bitmap = new FontGlyphBitmap();
        foreach ((string name, byte[] data, int strike, uint glyph) in cases)
        {
            FontFace? face = FontFace.Open(data, 0, out FontError openErr);
            await Assert.That(openErr).IsEqualTo(FontError.None);
            await Assert.That(face).IsNotNull();

            // Warm up buffers and JIT.
            for (int i = 0; i < 3; i++)
            {
                FontError warmErr = face!.LoadBitmapGlyph(strike, glyph, bitmap);
                await Assert.That(warmErr).IsEqualTo(FontError.None);
            }

            long allocated;
            using (NoGc.Region())
            {
                // Starting the region collects, which can empty the array pool a PNG decodes through: warm it again.
                face!.LoadBitmapGlyph(strike, glyph, bitmap);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 50; i++)
                {
                    FontError err = face.LoadBitmapGlyph(strike, glyph, bitmap);
                    if (err != FontError.None)
                    {
                        throw new InvalidOperationException($"{name} failed with {err}");
                    }
                }

                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }

            await Assert.That(allocated).IsEqualTo(0).Because($"{name} allocated {allocated} bytes over 50 warm loads");
        }
    }

    /// <summary>
    /// Damaged CBDT/CBLC, sbix and EBDT/EBLC fonts never crash and agree with FreeType on refusal.
    /// </summary>
    [Test]
    public async Task DamagedColorBitmapTablesMatchFreeTypeAndNeverCrash()
    {
        Oracle.Require();

        byte[][] seeds =
        [
            OwnFont("CbdtTest.ttf"),
            BuildSyntheticSbixFont(overlay: false),
            BuildSyntheticEbdtFont(),
        ];

        var bitmap = new FontGlyphBitmap();
        int compared = 0;
        int refusedByBoth = 0;
        FuzzResult result = Fuzz.Run(
            "color-bitmaps",
            input =>
            {
                (int loads, int refusals) = CompareBitmapLoads(input.ToArray(), bitmap);
                compared += loads;
                refusedByBoth += refusals;
            },
            seeds,
            TimeSpan.FromSeconds(1.5));

        result.AssertPassed();
        Console.WriteLine(
            $"Color bitmap fuzz: {result.Inputs} inputs, {compared} glyph loads compared, "
            + $"{refusedByBoth} refused by both");
        await Assert.That(result.Inputs).IsGreaterThan(50);
    }

    /// <summary>
    /// Fonts with damaged bitmap tables from long fuzz runs, each once read where FreeType refuses it: an EBDT
    /// compound glyph whose own bitmap is empty takes its first component's size, as in FreeType.
    /// </summary>
    [Test]
    public async Task BitmapFontsTheFuzzerFoundMatchFreeType()
    {
        Oracle.Require();
        var bitmap = new FontGlyphBitmap();
        (int compared, _) = CompareBitmapLoads(Convert.FromHexString(
            "00010000000800800003000045424454B88BEA8D0000008C0000002945424C43321F2316000000B80000009C4F532F32"
                + "09950911000001540000006068656164671F49C9000001B400000036686865610E68066C000001EC00000024686D7478"
                + "1900014000000210000000146D617870000550000000022400000006706F7374000300000000022C0000002000020000"
                + "0505010507A850F850A80505000506DC7F1D800000000901080A00000200010000000203020000000002000000000001"
                + "000000380000006400000004000000000CFD100100000000000000000CFD100100000000000000000001000410100101"
                + "00010001000000200002000200000020000300030000004000040004000000540001000100000004000000000000000A"
                + "000100020000000E00000000000000090002000500000017000000020403000404000005000100080000001900000000"
                + "000000100004040001900005000000000000000000000000000000000000000000000000000000000000000000000000"
                + "0000000000000000000000000000000000000040000000000666FE6600000666019A0000000000000000000000000000"
                + "000000000001000000010000000000005F0F3CF5000B0800000000000000000000000000000000000000FE6608000666"
                + "000000080002000000000000000100000666FE6600000800000000000800000100000000000000000000000000000005"
                + "040000000480002005000040058000600600008000005000000500000003000000000000000000000000000000000000"
                + "0000000000007F0000000000"), bitmap);
        await Assert.That(compared).IsGreaterThan(0);
    }

    // Each of the first glyphs of the first strikes loaded by the port and by FreeType: the loads compared, and
    // those both refused. Throws where the two differ.
    private static (int Compared, int RefusedByBoth) CompareBitmapLoads(byte[] copy, FontGlyphBitmap bitmap)
    {
        int compared = 0;
        int refusedByBoth = 0;
        using FreeType.Face? oracle = FreeType.Face.Open(copy, 0, out _);
        FontFace? port = FontFace.Open(copy, 0, out _);
        if (oracle is null || port is null)
        {
            if (oracle is null && port is null)
            {
                refusedByBoth++;
            }

            return (compared, refusedByBoth);
        }

        if (port.FixedSizeCount != oracle.FixedSizeCount)
        {
            throw new InvalidOperationException(
                $"FixedSizeCount mismatch: port {port.FixedSizeCount}, FreeType {oracle.FixedSizeCount}");
        }

        int strikes = Math.Min(port.FixedSizeCount, 4);
        int glyphs = Math.Min(port.GlyphCount, 8);
        bool scalable = (port.FaceFlags & FontFaceFlags.Scalable) != 0;
        int flags = scalable ? FreeType.LoadSbitsColorRender : FreeType.LoadColorRender;
        for (int strike = 0; strike < strikes; strike++)
        {
            int oracleSel = oracle.SelectSize(strike, out _);
            FontError portSel = port.SelectSize(strike, out _);
            if ((oracleSel == 0) != (portSel == FontError.None))
            {
                throw new InvalidOperationException(
                    $"SelectSize({strike}) mismatch: port {portSel}, FreeType {oracleSel}");
            }

            if (oracleSel != 0)
            {
                continue;
            }

            for (uint glyph = 0; glyph < glyphs; glyph++)
            {
                int oracleErr = oracle.LoadBitmap(glyph, flags, out FreeType.LoadedBitmap? oracleBmp);
                FontError portErr = port.LoadBitmapGlyph(strike, glyph, bitmap);
                bool oracleOk = oracleErr == 0 && oracleBmp is not null
                    && oracleBmp.Format == FreeType.FormatBitmap;
                bool portOk = portErr == FontError.None;
                compared++;
                if (!oracleOk && !portOk)
                {
                    refusedByBoth++;
                }
                else if (!oracleOk && portOk)
                {
                    throw new InvalidOperationException(
                        $"LoadBitmap(strike {strike}, glyph {glyph}) accepted where FreeType refused: "
                        + $"FreeType {oracleErr}");
                }
            }
        }

        return (compared, refusedByBoth);
    }

    private static List<Font> LoadBitmapFonts()
    {
        var fonts = new List<Font>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Font font in AllFonts.Value)
        {
            if (seen.Add(font.Name))
            {
                fonts.Add(font);
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            foreach (string path in ExtraBitmapFontPaths)
            {
                if (File.Exists(path) && seen.Add(Path.GetFileName(path)))
                {
                    fonts.Add(new Font(Path.GetFileName(path), File.ReadAllBytes(path)));
                }
            }

            if (Directory.Exists("/usr/share/fonts"))
            {
                foreach (string path in Directory.EnumerateFiles("/usr/share/fonts", "*Emoji*.ttf",
                    SearchOption.AllDirectories))
                {
                    if (seen.Add(Path.GetFileName(path)))
                    {
                        fonts.Add(new Font(Path.GetFileName(path), File.ReadAllBytes(path)));
                    }
                }
            }
        }

        return fonts;
    }

    private static void CompareBitmapFace(
        Differences differences,
        string faceName,
        FontFace port,
        FreeType.Face oracle,
        FontGlyphBitmap bitmap,
        ref int strikesCompared,
        ref int glyphsCompared,
        ref int colorGlyphsCompared)
    {
        differences.Compare($"{faceName} fixed size count", port.FixedSizeCount, oracle.FixedSizeCount);
        FontBitmapSize[] oracleSizes = oracle.FixedSizes();
        int sizeCount = Math.Min(port.FixedSizes.Count, oracleSizes.Length);
        for (int strike = 0; strike < sizeCount; strike++)
        {
            FontBitmapSize portSize = port.FixedSizes[strike];
            FontBitmapSize oracleSize = oracleSizes[strike];
            string tag = $"{faceName} strike {strike}";
            differences.Compare($"{tag} size.Height", portSize.Height, oracleSize.Height);
            differences.Compare($"{tag} size.Width", portSize.Width, oracleSize.Width);
            differences.Compare($"{tag} size.Size", portSize.Size, oracleSize.Size);
            differences.Compare($"{tag} size.XPpem", portSize.XPpem, oracleSize.XPpem);
            differences.Compare($"{tag} size.YPpem", portSize.YPpem, oracleSize.YPpem);

            int oracleSelect = oracle.SelectSize(strike, out FontStrikeMetrics oracleMetrics);
            FontError portSelect = port.SelectSize(strike, out FontStrikeMetrics portMetrics);
            differences.Compare(
                $"{tag} SelectSize (port {portSelect}, FreeType {oracleSelect})",
                portSelect == FontError.None,
                oracleSelect == 0);
            if (oracleSelect != 0 || portSelect != FontError.None)
            {
                continue;
            }

            strikesCompared++;
            differences.Compare($"{tag} metrics.XPpem", portMetrics.XPpem, oracleMetrics.XPpem);
            differences.Compare($"{tag} metrics.YPpem", portMetrics.YPpem, oracleMetrics.YPpem);
            differences.Compare($"{tag} metrics.XScale", portMetrics.XScale, oracleMetrics.XScale);
            differences.Compare($"{tag} metrics.YScale", portMetrics.YScale, oracleMetrics.YScale);
            differences.Compare($"{tag} metrics.Ascender", portMetrics.Ascender, oracleMetrics.Ascender);
            differences.Compare($"{tag} metrics.Descender", portMetrics.Descender, oracleMetrics.Descender);
            differences.Compare($"{tag} metrics.Height", portMetrics.Height, oracleMetrics.Height);
            differences.Compare($"{tag} metrics.MaxAdvance", portMetrics.MaxAdvance, oracleMetrics.MaxAdvance);

            bool scalable = (port.FaceFlags & FontFaceFlags.Scalable) != 0;
            int loadFlags = scalable ? FreeType.LoadSbitsColorRender : FreeType.LoadColorRender;
            int glyphCount = Math.Min(port.GlyphCount, oracle.GlyphCount);
            for (uint glyph = 0; glyph < glyphCount; glyph++)
            {
                int oracleErr = oracle.LoadBitmap(glyph, loadFlags, out FreeType.LoadedBitmap? oracleBmp);
                FontError portErr = port.LoadBitmapGlyph(strike, glyph, bitmap);
                bool oracleOk = oracleErr == 0 && oracleBmp is not null && oracleBmp.Format == FreeType.FormatBitmap;
                bool portOk = portErr == FontError.None;
                string gTag = $"{tag} glyph {glyph}";
                differences.Compare(
                    $"{gTag} loaded (port {portErr}, FreeType {oracleErr})", portOk, oracleOk);
                if (!oracleOk || !portOk || oracleBmp is null)
                {
                    continue;
                }

                glyphsCompared++;
                if (bitmap.PixelMode == FontPixelMode.Bgra)
                {
                    colorGlyphsCompared++;
                }

                differences.Compare($"{gTag} Width", bitmap.Width, oracleBmp.Width);
                differences.Compare($"{gTag} Rows", bitmap.Rows, oracleBmp.Rows);
                differences.Compare($"{gTag} Pitch", bitmap.Pitch, oracleBmp.Pitch);
                differences.Compare($"{gTag} PixelMode", (int)bitmap.PixelMode, oracleBmp.PixelMode);
                if (bitmap.Width > 0 && bitmap.Rows > 0)
                {
                    differences.Compare($"{gTag} NumGrays", bitmap.NumGrays, oracleBmp.NumGrays);
                }

                differences.Compare($"{gTag} BitmapLeft", bitmap.BitmapLeft, oracleBmp.BitmapLeft);
                differences.Compare($"{gTag} BitmapTop", bitmap.BitmapTop, oracleBmp.BitmapTop);
                differences.Compare($"{gTag} MetricsWidth", bitmap.MetricsWidth, oracleBmp.MetricsWidth);
                differences.Compare($"{gTag} MetricsHeight", bitmap.MetricsHeight, oracleBmp.MetricsHeight);
                differences.Compare($"{gTag} HoriBearingX", bitmap.HorizontalBearingX, oracleBmp.HorizontalBearingX);
                differences.Compare($"{gTag} HoriBearingY", bitmap.HorizontalBearingY, oracleBmp.HorizontalBearingY);
                differences.Compare($"{gTag} HoriAdvance", bitmap.HorizontalAdvance, oracleBmp.HorizontalAdvance);
                differences.Compare($"{gTag} VertBearingX", bitmap.VerticalBearingX, oracleBmp.VerticalBearingX);
                differences.Compare($"{gTag} VertBearingY", bitmap.VerticalBearingY, oracleBmp.VerticalBearingY);
                differences.Compare($"{gTag} VertAdvance", bitmap.VerticalAdvance, oracleBmp.VerticalAdvance);
                differences.Compare(
                    $"{gTag} LinearHoriAdvance", bitmap.LinearHorizontalAdvance, oracleBmp.LinearHorizontalAdvance);
                differences.Compare(
                    $"{gTag} LinearVertAdvance", bitmap.LinearVerticalAdvance, oracleBmp.LinearVerticalAdvance);
                differences.Compare($"{gTag} AdvanceX", bitmap.AdvanceX, oracleBmp.AdvanceX);
                differences.Compare($"{gTag} AdvanceY", bitmap.AdvanceY, oracleBmp.AdvanceY);
                differences.Compare($"{gTag} Pixels", bitmap.Pixels, oracleBmp.Pixels);
            }
        }
    }

    // ---- Synthetic SFNT builders for sbix, CBDT/CBLC and EBDT/EBLC ----

    private static byte[] BuildSyntheticSbixFont(bool overlay)
    {
        // 8 glyphs:
        // 0: missing bitmap (whitespace fallback)
        // 1: semi-transparent RGBA PNG (8x6) with glyf contour (tests contour bbox shift + premultiply)
        // 2: dupe -> 1
        // 3: flip -> 1 (horizontal flip)
        // 4: RGB opaque PNG (5x5), no contour
        // 5: indexed palette PNG with tRNS (4x4)
        // 6: unsupported 'jpg ' tag (refused by both)
        // 7: 16-bit RGBA PNG (4x3)
        byte[] pngRgba = MakePngRgba(8, 6, (x, y) =>
            ((byte)(x * 35), (byte)(y * 45), (byte)((x + y) * 18), (byte)((x * 32) + (y * 10))));
        byte[] pngRgb = MakePngRgb(5, 5, (x, y) =>
            ((byte)(50 + (x * 40)), (byte)(20 + (y * 50)), (byte)(200 - (x * 30))));
        byte[] pngIndexed = MakePngIndexed(4, 4);
        byte[] png16 = MakePngRgba16(4, 3);

        var strike32 = BuildSbixStrike(32, 72,
        [
            [],                                                          // 0: empty
            MakeSbixRecord(3, -5, "png ", pngRgba),                      // 1: RGBA + contour
            MakeSbixRecord(-2, 4, "dupe", [0, 1]),                       // 2: dupe -> 1
            MakeSbixRecord(1, 2, "flip", [0, 1]),                        // 3: flip -> 1
            MakeSbixRecord(0, 0, "png ", pngRgb),                        // 4: RGB opaque
            MakeSbixRecord(-1, 3, "png ", pngIndexed),                   // 5: palette + tRNS
            MakeSbixRecord(0, 0, "jpg ", [0xFF, 0xD8, 0xFF, 0xD9]),      // 6: unsupported
            MakeSbixRecord(2, -1, "png ", png16),                        // 7: 16-bit RGBA
        ]);

        var strike64 = BuildSbixStrike(64, 144,
        [
            [],
            MakeSbixRecord(6, -10, "png ", pngRgba),
            MakeSbixRecord(0, 0, "dupe", [0, 3]),                        // 2: dupe -> flip -> 1
            MakeSbixRecord(0, 0, "flip", [0, 1]),
            [],
            [],
            [],
            [],
        ]);

        var sbix = new List<byte>();
        WriteU16(sbix, 1);                      // version
        WriteU16(sbix, overlay ? (ushort)3 : (ushort)1); // flags
        WriteU32(sbix, 2);                      // numStrikes
        int off32 = 8 + 8;
        int off64 = off32 + strike32.Length;
        WriteU32(sbix, (uint)off32);
        WriteU32(sbix, (uint)off64);
        sbix.AddRange(strike32);
        sbix.AddRange(strike64);

        // Minimal glyf + loca: glyph 1 has 1 simple triangle contour with xMin=100, yMin=-200, xMax=800, yMax=900.
        byte[] simpleGlyph = MakeSimpleTriangleGlyph(100, -200, 800, 900);
        var loca = new List<byte>();
        WriteU32(loca, 0);                        // 0: empty
        WriteU32(loca, 0);                        // 1: starts at 0
        for (int i = 2; i <= 8; i++)
        {
            WriteU32(loca, (uint)simpleGlyph.Length);
        }

        return AssembleSfnt(
            glyphCount: 8,
            indexToLocFormat: 1,
            extraTables: new Dictionary<string, byte[]>
            {
                ["glyf"] = simpleGlyph,
                ["loca"] = [.. loca],
                ["sbix"] = [.. sbix],
            });
    }

    private static byte[] BuildSyntheticCbdtFont()
    {
        // 6 glyphs across index formats 1, 2, 3, 4, 5 and image formats 17, 18, 19:
        // 0: missing
        // 1: index format 1, image format 17 (small metrics + semi-transparent RGBA PNG)
        // 2: index format 3, image format 18 (big metrics + RGB PNG)
        // 3: index format 2, image format 19 (metrics in CBLC + RGBA PNG)
        // 4: index format 4, image format 17 (sparse + indexed PNG)
        // 5: index format 5, image format 19 (sparse constant metrics + RGBA PNG)
        byte[] png1 = MakePngRgba(8, 8, (x, y) => ((byte)(x * 30), (byte)(y * 30), 200, (byte)(x * 36)));
        byte[] png2 = MakePngRgb(6, 6, (x, y) => ((byte)(x * 40), 128, (byte)(y * 40)));
        byte[] png3 = MakePngRgba(4, 4, (x, y) => (255, (byte)(x * 80), (byte)(y * 80), 128));
        byte[] png4 = MakePngIndexed(4, 4);
        byte[] png5 = MakePngRgba(4, 4, (x, y) => (0, 255, (byte)(x * 60), 200));

        var cbdt = new List<byte>();
        WriteU16(cbdt, 3);
        WriteU16(cbdt, 0);

        int off1 = cbdt.Count;
        cbdt.AddRange([8, 8, 1, 7, 10]); // small metrics: h, w, bx, by, adv
        WriteU32(cbdt, (uint)png1.Length);
        cbdt.AddRange(png1);
        int end1 = cbdt.Count;

        int off2 = cbdt.Count;
        cbdt.AddRange([6, 6, 0, 6, 8, unchecked((byte)-3), 1, 10]); // big metrics
        WriteU32(cbdt, (uint)png2.Length);
        cbdt.AddRange(png2);
        int end2 = cbdt.Count;

        int off3 = cbdt.Count;
        WriteU32(cbdt, (uint)png3.Length);
        cbdt.AddRange(png3);
        int len3 = cbdt.Count - off3;

        int off4 = cbdt.Count;
        cbdt.AddRange([4, 4, 2, 4, 6]);
        WriteU32(cbdt, (uint)png4.Length);
        cbdt.AddRange(png4);
        int end4 = cbdt.Count;

        int off5 = cbdt.Count;
        WriteU32(cbdt, (uint)png5.Length);
        cbdt.AddRange(png5);
        int len5 = cbdt.Count - off5;

        // Build 5 IndexSubTables for one 32-ppem 32-bpp strike.
        var sub1 = new List<byte>();
        WriteU16(sub1, 1);
        WriteU16(sub1, 17);
        WriteU32(sub1, (uint)off1);
        WriteU32(sub1, 0);
        WriteU32(sub1, (uint)(end1 - off1));

        var sub2 = new List<byte>();
        WriteU16(sub2, 3);
        WriteU16(sub2, 18);
        WriteU32(sub2, (uint)off2);
        WriteU16(sub2, 0);
        WriteU16(sub2, (ushort)(end2 - off2));

        var sub3 = new List<byte>();
        WriteU16(sub3, 2);
        WriteU16(sub3, 19);
        WriteU32(sub3, (uint)off3);
        WriteU32(sub3, (uint)len3);
        sub3.AddRange([4, 4, 1, 4, 6, unchecked((byte)-2), 0, 8]); // big metrics in CBLC

        var sub4 = new List<byte>();
        WriteU16(sub4, 4);
        WriteU16(sub4, 17);
        WriteU32(sub4, (uint)off4);
        WriteU32(sub4, 1);
        WriteU16(sub4, 4);
        WriteU16(sub4, 0);
        WriteU16(sub4, 0);
        WriteU16(sub4, (ushort)(end4 - off4));

        var sub5 = new List<byte>();
        WriteU16(sub5, 5);
        WriteU16(sub5, 19);
        WriteU32(sub5, (uint)off5);
        WriteU32(sub5, (uint)len5);
        sub5.AddRange([4, 4, 0, 3, 5, unchecked((byte)-2), 1, 7]);
        WriteU32(sub5, 1);
        WriteU16(sub5, 5);

        byte[] cblc = BuildSingleStrikeEblc(
            versionMajor: 3,
            ppem: 32,
            bitDepth: 32,
            entries:
            [
                (1, 1, [.. sub1]),
                (2, 2, [.. sub2]),
                (3, 3, [.. sub3]),
                (4, 4, [.. sub4]),
                (5, 5, [.. sub5]),
            ]);

        return AssembleSfnt(
            glyphCount: 6,
            indexToLocFormat: 0,
            extraTables: new Dictionary<string, byte[]>
            {
                ["CBLC"] = cblc,
                ["CBDT"] = [.. cbdt],
            });
    }

    private static byte[] BuildSyntheticEbdtFont()
    {
        // 5 glyphs in a 1-bpp strike (formats 1, 2, 5, 8 compound, 9 compound) + 1 glyph in an 8-bpp strike (format 6):
        // 0: missing
        // 1: format 1 (small metrics, byte-aligned 5x5)
        // 2: format 2 (small metrics, bit-aligned 5x5)
        // 3: format 5 (index format 2 big metrics, bit-aligned 3x4)
        // 4: format 8 (small metrics + pad + compound of glyph 1 at (0,0) and glyph 2 at (3,2) in 9x8)
        var ebdt = new List<byte>();
        WriteU16(ebdt, 2);
        WriteU16(ebdt, 0);

        int off1 = ebdt.Count;
        ebdt.AddRange([5, 5, 1, 5, 7]);
        ebdt.AddRange([0b10101000, 0b01010000, 0b11111000, 0b01010000, 0b10101000]);
        int end1 = ebdt.Count;

        int off2 = ebdt.Count;
        ebdt.AddRange([5, 5, 0, 5, 6]);
        // 25 bits packed tightly = 4 bytes
        ebdt.AddRange([0b11011_100, 0b01_11111_1, 0b0001_1101, 0b10000000]);
        int end2 = ebdt.Count;

        int off3 = ebdt.Count;
        // 3x4 = 12 bits packed = 2 bytes
        ebdt.AddRange([0b101_010_11, 0b1_101_0000]);
        int len3 = ebdt.Count - off3;

        int off4 = ebdt.Count;
        ebdt.AddRange([8, 9, 1, 8, 10]); // small metrics: h=8, w=9
        ebdt.Add(0);                     // pad byte for format 8
        WriteU16(ebdt, 2);               // 2 components
        WriteU16(ebdt, 1);
        ebdt.Add(0);
        ebdt.Add(0);
        WriteU16(ebdt, 2);
        ebdt.Add(3);
        ebdt.Add(2);
        int end4 = ebdt.Count;

        var sub1 = new List<byte>();
        WriteU16(sub1, 1);
        WriteU16(sub1, 1);
        WriteU32(sub1, (uint)off1);
        WriteU32(sub1, 0);
        WriteU32(sub1, (uint)(end1 - off1));

        var sub2 = new List<byte>();
        WriteU16(sub2, 1);
        WriteU16(sub2, 2);
        WriteU32(sub2, (uint)off2);
        WriteU32(sub2, 0);
        WriteU32(sub2, (uint)(end2 - off2));

        var sub3 = new List<byte>();
        WriteU16(sub3, 2);
        WriteU16(sub3, 5);
        WriteU32(sub3, (uint)off3);
        WriteU32(sub3, (uint)len3);
        sub3.AddRange([4, 3, 0, 4, 4, 0, 0, 5]);

        var sub4 = new List<byte>();
        WriteU16(sub4, 1);
        WriteU16(sub4, 8);
        WriteU32(sub4, (uint)off4);
        WriteU32(sub4, 0);
        WriteU32(sub4, (uint)(end4 - off4));

        byte[] eblc = BuildSingleStrikeEblc(
            versionMajor: 2,
            ppem: 16,
            bitDepth: 1,
            entries:
            [
                (1, 1, [.. sub1]),
                (2, 2, [.. sub2]),
                (3, 3, [.. sub3]),
                (4, 4, [.. sub4]),
            ]);

        return AssembleSfnt(
            glyphCount: 5,
            indexToLocFormat: 0,
            extraTables: new Dictionary<string, byte[]>
            {
                ["EBLC"] = eblc,
                ["EBDT"] = [.. ebdt],
            });
    }

    private static byte[] BuildSingleStrikeEblc(
        ushort versionMajor,
        byte ppem,
        byte bitDepth,
        (ushort First, ushort Last, byte[] Subtable)[] entries)
    {
        var array = new List<byte>();
        int headerBytes = entries.Length * 8;
        int bodyOffset = headerBytes;
        foreach ((ushort first, ushort last, byte[] sub) in entries)
        {
            WriteU16(array, first);
            WriteU16(array, last);
            WriteU32(array, (uint)bodyOffset);
            bodyOffset += sub.Length;
        }

        foreach ((_, _, byte[] sub) in entries)
        {
            array.AddRange(sub);
        }

        var eblc = new List<byte>();
        WriteU16(eblc, versionMajor);
        WriteU16(eblc, 0);
        WriteU32(eblc, 1); // 1 strike
        int arrayOffset = 8 + 48;
        WriteU32(eblc, (uint)arrayOffset);
        WriteU32(eblc, (uint)array.Count);
        WriteU32(eblc, (uint)entries.Length);
        WriteU32(eblc, 0); // colorRef
        byte[] line = [(byte)(ppem * 4 / 5), unchecked((byte)(-(ppem / 5))), ppem, 1, 0, 0, 0, 0, 0, 0, 0, 0];
        eblc.AddRange(line); // hori
        eblc.AddRange(line); // vert
        WriteU16(eblc, 1);
        WriteU16(eblc, (ushort)entries.Length);
        eblc.Add(ppem);
        eblc.Add(ppem);
        eblc.Add(bitDepth);
        eblc.Add(1); // flags: horizontal
        eblc.AddRange(array);
        return [.. eblc];
    }

    private static byte[] BuildSbixStrike(ushort ppem, ushort ppi, byte[][] glyphRecords)
    {
        var strike = new List<byte>();
        WriteU16(strike, ppem);
        WriteU16(strike, ppi);
        int offset = 4 + ((glyphRecords.Length + 1) * 4);
        foreach (byte[] rec in glyphRecords)
        {
            WriteU32(strike, (uint)offset);
            offset += rec.Length;
        }

        WriteU32(strike, (uint)offset);
        foreach (byte[] rec in glyphRecords)
        {
            strike.AddRange(rec);
        }

        return [.. strike];
    }

    private static byte[] MakeSbixRecord(short originX, short originY, string graphicType, byte[] payload)
    {
        var rec = new List<byte>(8 + payload.Length);
        WriteI16(rec, originX);
        WriteI16(rec, originY);
        rec.AddRange(Encoding.ASCII.GetBytes(graphicType));
        rec.AddRange(payload);
        return [.. rec];
    }

    private static byte[] MakeSimpleTriangleGlyph(short xMin, short yMin, short xMax, short yMax)
    {
        var glyph = new List<byte>();
        WriteI16(glyph, 1);    // numberOfContours
        WriteI16(glyph, xMin);
        WriteI16(glyph, yMin);
        WriteI16(glyph, xMax);
        WriteI16(glyph, yMax);
        WriteU16(glyph, 2);    // endPtsOfContours[0] = 2 (3 points)
        WriteU16(glyph, 0);    // instructionLength
        glyph.AddRange([1, 1, 1]); // flags: all on-curve, 16-bit deltas
        WriteI16(glyph, xMin);
        WriteI16(glyph, (short)(xMax - xMin));
        WriteI16(glyph, (short)(-(xMax - xMin) / 2));
        WriteI16(glyph, yMin);
        WriteI16(glyph, 0);
        WriteI16(glyph, (short)(yMax - yMin));
        while ((glyph.Count & 3) != 0)
        {
            glyph.Add(0);
        }

        return [.. glyph];
    }

    private static byte[] AssembleSfnt(
        int glyphCount, short indexToLocFormat, Dictionary<string, byte[]> extraTables)
    {
        const ushort Upem = 2048;
        const short Asc = 1638;
        const short Desc = -410;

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
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), indexToLocFormat);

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
            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(i * 4), (ushort)(1024 + (i * 128)));
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan((i * 4) + 2), (short)(i * 32));
        }

        var post = new byte[32];
        BinaryPrimitives.WriteUInt32BigEndian(post.AsSpan(0), 0x00030000);

        var os2 = new byte[96];
        BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(0), 4);
        BinaryPrimitives.WriteInt16BigEndian(os2.AsSpan(2), 1024);
        BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(4), 400);
        BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(6), 5);
        BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(62), 0x0040);
        BinaryPrimitives.WriteInt16BigEndian(os2.AsSpan(68), Asc);
        BinaryPrimitives.WriteInt16BigEndian(os2.AsSpan(70), Desc);
        BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(74), (ushort)Asc);
        BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(76), -Desc);

        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["OS/2"] = os2,
            ["head"] = head,
            ["hhea"] = hhea,
            ["hmtx"] = hmtx,
            ["maxp"] = maxp,
            ["post"] = post,
        };
        foreach (KeyValuePair<string, byte[]> pair in extraTables)
        {
            tables[pair.Key] = pair.Value;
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
            WriteU32(output, TableChecksum(data));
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

    private static uint TableChecksum(byte[] data)
    {
        uint sum = 0;
        for (int i = 0; i < data.Length; i += 4)
        {
            uint word = 0;
            for (int j = 0; j < 4; j++)
            {
                word <<= 8;
                if (i + j < data.Length)
                {
                    word |= data[i + j];
                }
            }

            sum = unchecked(sum + word);
        }

        return sum;
    }

    private static byte[] MakePngRgba(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var raw = new List<byte>(height * ((width * 4) + 1));
        for (int y = 0; y < height; y++)
        {
            raw.Add(0);
            for (int x = 0; x < width; x++)
            {
                (byte red, byte green, byte blue, byte alpha) = pixel(x, y);
                raw.Add(red);
                raw.Add(green);
                raw.Add(blue);
                raw.Add(alpha);
            }
        }

        return EncodePng(width, height, bitDepth: 8, colorType: 6, raw: [.. raw]);
    }

    private static byte[] MakePngRgb(int width, int height, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var raw = new List<byte>(height * ((width * 3) + 1));
        for (int y = 0; y < height; y++)
        {
            raw.Add(0);
            for (int x = 0; x < width; x++)
            {
                (byte red, byte green, byte blue) = pixel(x, y);
                raw.Add(red);
                raw.Add(green);
                raw.Add(blue);
            }
        }

        return EncodePng(width, height, bitDepth: 8, colorType: 2, raw: [.. raw]);
    }

    private static byte[] MakePngIndexed(int width, int height)
    {
        byte[] palette = [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0];
        byte[] trns = [0, 128, 255];
        var raw = new List<byte>(height * (width + 1));
        for (int y = 0; y < height; y++)
        {
            raw.Add(0);
            for (int x = 0; x < width; x++)
            {
                raw.Add((byte)((x + y) & 3));
            }
        }

        return EncodePng(width, height, bitDepth: 8, colorType: 3, raw: [.. raw], palette: palette, trns: trns);
    }

    private static byte[] MakePngRgba16(int width, int height)
    {
        var raw = new List<byte>(height * ((width * 8) + 1));
        for (int y = 0; y < height; y++)
        {
            raw.Add(0);
            for (int x = 0; x < width; x++)
            {
                raw.AddRange([(byte)(x * 60), 0x80, (byte)(y * 80), 0x40, 0xC0, 0x20, 0x90, 0x55]);
            }
        }

        return EncodePng(width, height, bitDepth: 16, colorType: 6, raw: [.. raw]);
    }

    private static byte[] EncodePng(
        int width, int height, byte bitDepth, byte colorType, byte[] raw, byte[]? palette = null, byte[]? trns = null)
    {
        var png = new List<byte> { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A };
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = bitDepth;
        ihdr[9] = colorType;
        AppendPngChunk(png, "IHDR", ihdr);
        if (palette is not null)
        {
            AppendPngChunk(png, "PLTE", palette);
        }

        if (trns is not null)
        {
            AppendPngChunk(png, "tRNS", trns);
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw, 0, raw.Length);
        }

        AppendPngChunk(png, "IDAT", compressed.ToArray());
        AppendPngChunk(png, "IEND", []);
        return [.. png];
    }

    private static void AppendPngChunk(List<byte> png, string type, byte[] data)
    {
        WriteU32(png, (uint)data.Length);
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        png.AddRange(typeBytes);
        png.AddRange(data);
        WriteU32(png, Crc32(typeBytes, data));
    }

    private static uint Crc32(byte[] type, byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte value in type)
        {
            crc = UpdateCrc(crc, value);
        }

        foreach (byte value in data)
        {
            crc = UpdateCrc(crc, value);
        }

        return ~crc;
    }

    private static uint UpdateCrc(uint crc, byte value)
    {
        crc ^= value;
        for (int i = 0; i < 8; i++)
        {
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }

        return crc;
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

    private static void WriteU32(List<byte> output, uint value)
    {
        output.Add((byte)(value >> 24));
        output.Add((byte)(value >> 16));
        output.Add((byte)(value >> 8));
        output.Add((byte)value);
    }
}
