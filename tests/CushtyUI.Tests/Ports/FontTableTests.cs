using System.Buffers.Binary;
using System.Diagnostics;
using CushtyUI.Text.Fonts;
using FreeType = CushtyUI.Tests.Ports.Oracle.FreeTypeTables;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The C# font tables (CushtyUI.Text.Fonts) against FreeType, the library they are to take the place of: faces'
/// metrics, names and flags, their character maps and their glyphs' outlines in font units, over the tests' own
/// fonts and a sample of the system's, whole and damaged; and HarfBuzz's line metrics of the same faces.
/// </summary>
public partial class FontTableTests
{
    // FreeType's FT_FACE_FLAG_TRICKY: a face FreeType knows by name and loads its own way, which isn't ported.
    private const long TrickyFlag = 1 << 13;

    // The bits of FreeType's face flags the port has; the rest are of hinting and streams.
    private const long PortedFlags = (long)(FontFaceFlags.Scalable | FontFaceFlags.FixedSizes
        | FontFaceFlags.FixedWidth | FontFaceFlags.Sfnt | FontFaceFlags.Horizontal | FontFaceFlags.Vertical
        | FontFaceFlags.Kerning | FontFaceFlags.MultipleMasters | FontFaceFlags.GlyphNames | FontFaceFlags.Color
        | FontFaceFlags.Svg | FontFaceFlags.Sbix | FontFaceFlags.SbixOverlay | FontFaceFlags.Variation);

    private const uint LastCodePoint = 0x10FFFF;

    private const ushort FullNameId = 4;

    // Fonts of the system's to compare with besides the tests' own, each skipped where it isn't installed: Latin
    // faces from several foundries, symbols, scripts, a big fallback, a colour font, variable fonts, bitmaps, and
    // a collection of CFF2 faces and an OTTO file for what the port reads of those.
    private static readonly string[] SystemFonts =
    [
        "liberation-sans-fonts/LiberationSans-Regular.ttf",
        "liberation-mono-fonts/LiberationMono-Regular.ttf",
        "google-carlito-fonts/Carlito-Regular.ttf",
        "google-crosextra-caladea-fonts/Caladea-Regular.ttf",
        "open-sans/OpenSans-Regular.ttf",
        "source-foundry-hack-fonts/Hack-Regular.ttf",
        "gdouros-symbola/Symbola.ttf",
        "opensymbol/opens___.ttf",
        "madan-fonts/madan.ttf",
        "jomolhari-fonts/Jomolhari-alpha3c-0605331.ttf",
        "sil-padauk-fonts/Padauk-Regular.ttf",
        "paktype-naskh-basic-fonts/PakTypeNaskhBasic.ttf",
        "google-droid-sans-fonts/DroidSansFallbackFull.ttf",
        "google-droid-sans-fonts/DroidSansJapanese.ttf",
        "google-droid-sans-fonts/DroidSans.ttf",
        "google-droid-sans-fonts/DroidSansArmenian.ttf",
        "google-noto-color-emoji-fonts/Noto-COLRv1.ttf",
        "google-noto-vf/NotoSans[wght].ttf",
        "google-noto-vf/NotoSansArabic[wght].ttf",
        "vazirmatn-vf-fonts/Vazirmatn[wght].ttf",
        "adwaita-sans-fonts/AdwaitaSans-Regular.ttf",
        "aajohan-comfortaa-fonts/Comfortaa-Regular.otf",
        "google-noto-sans-cjk-vf-fonts/NotoSansCJK-VF.ttc",
    ];

    // Windows' own, in C:\Windows\Fonts, of the same kinds: Latin faces of several designs, symbols and icons,
    // scripts from Indic to Tibetan, Myanmar and Thai, CJK collections, a colour font, a variable one, and the one
    // OTTO font a Windows install may have.
    private static readonly string[] WindowsFonts =
    [
        "arial.ttf", "times.ttf", "cour.ttf", "segoeui.ttf", "calibri.ttf", "cambria.ttc", "consola.ttf",
        "georgia.ttf", "tahoma.ttf", "verdana.ttf", "seguisym.ttf", "SegoeIcons.ttf", "Nirmala.ttc", "ebrima.ttf",
        "gadugi.ttf", "himalaya.ttf", "mmrtext.ttf", "LeelawUI.ttf", "javatext.ttf", "malgun.ttf", "YuGothR.ttc",
        "msyh.ttc", "simsun.ttc", "seguiemj.ttf", "bahnschrift.ttf", "ROGFonts-Regular_0.otf",
    ];

    private sealed record Font(string Name, byte[] Data);

    private static readonly Lazy<Font[]> AllFonts = new(LoadFonts);

    private static Font[] LoadFonts()
    {
        var fonts = new List<Font>();
        string own = Path.Combine(AppContext.BaseDirectory, "Fonts");
        string[] files = Directory.GetFiles(own, "*.ttf");
        Array.Sort(files, StringComparer.Ordinal);
        foreach (string file in files)
        {
            fonts.Add(new Font(Path.GetFileName(file), File.ReadAllBytes(file)));
        }

        string folder = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.Fonts)
            : "/usr/share/fonts";
        foreach (string file in OperatingSystem.IsWindows() ? WindowsFonts : SystemFonts)
        {
            string path = Path.Combine(folder, file);
            if (File.Exists(path))
            {
                fonts.Add(new Font(Path.GetFileName(file), File.ReadAllBytes(path)));
            }
        }

        return [.. fonts];
    }

    private static byte[] OwnFont(string name)
    {
        return File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", name));
    }

    /// <summary>What a comparison covered, so a test can say it compared something worth comparing.</summary>
    private sealed class Tally
    {
        public int Faces;
        public int TrueTypeFaces;
        public int CffFaces;
        public int Glyphs;
        public long CodePoints;
        public int Variants;
        public int SkippedTricky;
        public int SkippedMaps;
        public int Refused;
        public readonly HashSet<string> Files = [];

        public override string ToString()
        {
            return $"{Files.Count} files, {Faces} faces ({TrueTypeFaces} TrueType, {CffFaces} CFF), {Glyphs} glyphs, "
                + $"{CodePoints} code points, {Variants} variants; skipped {SkippedTricky} tricky faces and "
                + $"{SkippedMaps} faces' maps for maps the port doesn't read; {Refused} refused by both";
        }
    }

    // The outline FreeType loaded, copied out to compare with the port's.
    private sealed class OracleOutline
    {
        public long[] X = new long[256];
        public long[] Y = new long[256];
        public byte[] Tags = new byte[256];
        public ushort[] ContourEnds = new ushort[64];

        public void Reserve(int points, int contours)
        {
            if (points > X.Length)
            {
                X = new long[points];
                Y = new long[points];
                Tags = new byte[points];
            }

            if (contours > ContourEnds.Length)
            {
                ContourEnds = new ushort[contours];
            }
        }
    }

    [Flags]
    private enum Checks
    {
        Face = 1,
        Glyphs = 2,
        Walk = 4,
        FullRange = 8,
        Variants = 16,
        SomeCodes = 32,
    }

    /// <summary>
    /// Every face of a file opened by both, and what <paramref name="checks"/> asks compared between them. A face
    /// one side opens and the other refuses is a difference.
    /// </summary>
    private static void CompareFile(Differences differences, Tally tally, string name, byte[] data, Checks checks)
    {
        // Where FreeType opens no face it says nothing of how many there are, and the port must open none either:
        // the loop below compares the first.
        int count = FontFile.CountFaces(data);
        using (FreeType.Face? first = FreeType.Face.Open(data, 0, out _))
        {
            if (first != null)
            {
                differences.Compare($"{name} faces", count, first.FaceCount);
                count = Math.Max(count, first.FaceCount);
            }
            else
            {
                count = 1;
            }
        }

        var outline = new FontGlyphOutline();
        var oracleOutline = new OracleOutline();
        for (int index = 0; index < Math.Min(count, 64); index++)
        {
            string face = count > 1 ? $"{name}#{index}" : name;
            using FreeType.Face? oracle = FreeType.Face.Open(data, index, out int oracleError);
            FontFace? port = FontFace.Open(data, index, out FontError error);
            differences.Compare($"{face} opened (port {error}, FreeType {oracleError})", port != null, oracle != null);
            if (port == null || oracle == null)
            {
                tally.Refused += port == null && oracle == null ? 1 : 0;
                continue;
            }

            tally.Files.Add(name);
            tally.Faces++;
            if ((oracle.FaceFlags & TrickyFlag) != 0)
            {
                tally.SkippedTricky++;
                continue;
            }

            CompareFace(differences, tally, face, port, oracle, checks, outline, oracleOutline);
        }
    }

    private static void CompareFace(
        Differences differences,
        Tally tally,
        string face,
        FontFace port,
        FreeType.Face oracle,
        Checks checks,
        FontGlyphOutline outline,
        OracleOutline oracleOutline)
    {
        string format = oracle.Format ?? "(none)";
        bool trueType = format == "TrueType";
        bool cff = format is "CFF";
        differences.Compare($"{face} outline format", port.OutlineFormat.ToString(), trueType ? "TrueType" : "Cff");
        if (!trueType && !cff)
        {
            return;
        }

        tally.TrueTypeFaces += trueType ? 1 : 0;
        tally.CffFaces += cff ? 1 : 0;
        differences.Compare($"{face} glyph count", port.GlyphCount, oracle.GlyphCount);
        if ((checks & Checks.Face) != 0 && trueType)
        {
            CompareMetrics(differences, face, port, oracle);
        }

        bool mapsCompared = CompareMaps(differences, face, port, oracle);
        if (!mapsCompared)
        {
            tally.SkippedMaps++;
        }
        else
        {
            CompareCodes(differences, tally, face, port, oracle, checks);
        }

        if ((checks & Checks.Glyphs) == 0)
        {
            return;
        }

        int glyphs = Math.Max(port.GlyphCount, oracle.GlyphCount);
        for (uint glyph = 0; glyph <= glyphs; glyph++)
        {
            CompareGlyph(differences, face, port, oracle, glyph, outline, oracleOutline);
            tally.Glyphs++;
        }
    }

    private static void CompareMetrics(Differences differences, string face, FontFace port, FreeType.Face oracle)
    {
        differences.Compare($"{face} units per em", port.UnitsPerEm, oracle.UnitsPerEm);
        differences.Compare(
            $"{face} bounding box", ((long)port.XMin, (long)port.YMin, (long)port.XMax, (long)port.YMax), oracle.Box);
        differences.Compare(
            $"{face} ascender, descender, height",
            (port.Ascender, port.Descender, port.Height),
            (oracle.Ascender, oracle.Descender, oracle.Height));
        differences.Compare(
            $"{face} most advance across, down",
            (port.MaxAdvanceWidth, port.MaxAdvanceHeight),
            (oracle.MaxAdvanceWidth, oracle.MaxAdvanceHeight));
        differences.Compare(
            $"{face} underline",
            (port.UnderlinePosition, port.UnderlineThickness),
            (oracle.UnderlinePosition, oracle.UnderlineThickness));
        differences.Compare($"{face} italic angle", port.ItalicAngle, oracle.ItalicAngle ?? 0L);
        differences.Compare($"{face} fixed sizes", port.FixedSizeCount, oracle.FixedSizeCount);
        differences.Compare(
            $"{face} face flags",
            port.FaceFlags.ToString(),
            ((FontFaceFlags)(oracle.FaceFlags & PortedFlags)).ToString());
        differences.Compare(
            $"{face} style flags", port.StyleFlags.ToString(), ((FontStyleFlags)(oracle.StyleFlags & 3)).ToString());
        differences.Compare(
            $"{face} family name", Folded(port.FamilyName), oracle.FamilyName ?? "(none)");
        differences.Compare($"{face} style name", Folded(port.StyleName), oracle.StyleName ?? "(none)");
        differences.Compare(
            $"{face} PostScript name", port.PostScriptName ?? "(none)", oracle.PostScriptName ?? "(none)");

        // FreeType has no full name of its own: the port's is one of the name table's full names, or none
        // where none is of a platform and encoding FreeType's tt_face_get_name would take a name from.
        List<string> fullNames = [];
        bool anyEligible = false;
        foreach ((ushort platform, ushort encoding, ushort language, byte[] text) in oracle.Names(FullNameId))
        {
            fullNames.Add(FreeType.Fold(platform, text));
            bool eligible = platform switch
            {
                0 or 2 => true,
                1 => language == 0 || encoding == 0,
                3 => encoding is 0 or 1 or 10,
                _ => false,
            };
            anyEligible |= eligible && text.Length > 0;
        }

        string fullName = Folded(port.FullName);
        bool known = port.FullName == null ? !anyEligible : fullNames.Contains(fullName);
        differences.Compare($"{face} full name {fullName} among the name table's", known, true);
    }

    private static string Folded(string? name)
    {
        return name == null ? "(none)" : FreeType.Fold(name);
    }

    /// <summary>
    /// The character maps in the same order, the same one selected; false, comparing nothing, where FreeType
    /// has a map the port doesn't read (formats 2 and 8, and the one FreeType makes from glyph names).
    /// </summary>
    private static bool CompareMaps(Differences differences, string face, FontFace port, FreeType.Face oracle)
    {
        FreeType.CharacterMap[] maps = oracle.CharacterMaps();
        foreach (FreeType.CharacterMap map in maps)
        {
            if (map.Format is 2 or 8 or < 0)
            {
                return false;
            }
        }

        var expected = new string[maps.Length];
        for (int i = 0; i < maps.Length; i++)
        {
            FreeType.CharacterMap map = maps[i];
            expected[i] = $"({map.Platform},{map.Encoding}) format {map.Format} {map.Kind:X8}";
        }

        var actual = new string[port.CharacterMaps.Count];
        for (int i = 0; i < actual.Length; i++)
        {
            FontCharacterMap map = port.CharacterMaps[i];
            actual[i] = $"({map.Platform},{map.Encoding}) format {map.Format} {(uint)map.Kind:X8}";
        }

        differences.Compare<string, string>($"{face} character maps", actual, expected);
        differences.Compare($"{face} selected map", port.SelectedCharacterMap, oracle.SelectedCharacterMap);
        return true;
    }

    private static void CompareCodes(
        Differences differences, Tally tally, string face, FontFace port, FreeType.Face oracle, Checks checks)
    {
        List<uint> mapped = [];
        if ((checks & Checks.Walk) != 0)
        {
            uint code = port.FirstCharacter(out uint glyph);
            uint oracleCode = oracle.FirstCharacter(out uint oracleGlyph);
            for (int step = 0; step < 4_000_000; step++)
            {
                differences.Compare($"{face} walk step {step}", (code, glyph), (oracleCode, oracleGlyph));
                if (code != oracleCode || glyph != oracleGlyph || glyph == 0)
                {
                    break;
                }

                mapped.Add(code);
                code = port.NextCharacter(code, out glyph);
                oracleCode = oracle.NextCharacter(oracleCode, out oracleGlyph);
            }
        }

        if ((checks & Checks.FullRange) != 0)
        {
            int before = differences.Count;
            for (uint code = 0; code <= LastCodePoint && differences.Count - before < 5; code++)
            {
                CompareCode(differences, face, port, oracle, code);
            }

            // Past Unicode, through the rest of 32 bits.
            for (ulong code = LastCodePoint + 1; code <= uint.MaxValue; code += 0xFFF)
            {
                CompareCode(differences, face, port, oracle, (uint)code);
            }

            CompareCode(differences, face, port, oracle, uint.MaxValue);
            tally.CodePoints += LastCodePoint + 1;
        }

        if ((checks & Checks.SomeCodes) != 0)
        {
            for (uint code = 0; code < 0x400; code++)
            {
                CompareCode(differences, face, port, oracle, code);
            }

            foreach (uint code in mapped)
            {
                CompareCode(differences, face, port, oracle, code);
                CompareCode(differences, face, port, oracle, code + 1);
            }

            tally.CodePoints += 0x400 + (2L * mapped.Count);
        }

        if ((checks & Checks.Variants) != 0)
        {
            CompareVariants(differences, tally, face, port, oracle, mapped);
        }
    }

    private static void CompareCode(
        Differences differences, string face, FontFace port, FreeType.Face oracle, uint code)
    {
        uint glyph = port.GlyphIndex(code);
        uint expected = oracle.GlyphIndex(code);
        if (glyph == expected)
        {
            differences.Same();
            return;
        }

        differences.Compare($"{face} glyph of {new CodePoint(code)}", glyph, expected);
    }

    /// <summary>
    /// The glyph of each code FreeType lists with each selector it has, the codes either side, the selectors
    /// either side, and the first codes the face maps with every selector it has.
    /// </summary>
    private static void CompareVariants(
        Differences differences, Tally tally, string face, FontFace port, FreeType.Face oracle, List<uint> mapped)
    {
        uint[] selectors = oracle.Selectors();
        var codes = new HashSet<uint>();
        foreach (uint selector in selectors)
        {
            foreach (uint code in oracle.CodesOf(selector))
            {
                codes.Add(code);
                codes.Add(code - 1);
                codes.Add(code + 1);
            }
        }

        for (int i = 0; i < Math.Min(mapped.Count, 2_000); i++)
        {
            codes.Add(mapped[i]);
        }

        var tried = new HashSet<uint>(selectors) { 0xFE00, 0xFE0F, 0xE0100, 0xE01EF, 0x41 };
        foreach (uint selector in selectors)
        {
            tried.Add(selector - 1);
            tried.Add(selector + 1);
        }

        foreach (uint selector in tried)
        {
            foreach (uint code in codes)
            {
                uint glyph = port.GlyphIndex(code, selector);
                uint expected = oracle.GlyphIndex(code, selector);
                tally.Variants++;
                if (glyph == expected)
                {
                    differences.Same();
                    continue;
                }

                string input = $"{face} glyph of {new CodePoint(code)} {new CodePoint(selector)}";
                differences.Compare(input, glyph, expected);
            }
        }
    }

    private static void CompareGlyph(
        Differences differences,
        string face,
        FontFace port,
        FreeType.Face oracle,
        uint glyph,
        FontGlyphOutline outline,
        OracleOutline oracleOutline)
    {
        FontError error = port.LoadGlyph(glyph, outline);
        int oracleError = oracle.Load(glyph);
        string at = $"{face} glyph {glyph}";
        if ((error == FontError.None) != (oracleError == 0))
        {
            differences.Compare(
                $"{at} loaded (port {error}, FreeType 0x{oracleError:X2})",
                error == FontError.None,
                oracleError == 0);
            return;
        }

        if (error != FontError.None)
        {
            differences.Same();
            return;
        }

        oracleOutline.Reserve(oracle.Points, oracle.Contours);
        oracle.CopyOutline(oracleOutline.X, oracleOutline.Y, oracleOutline.Tags, oracleOutline.ContourEnds);
        int points = oracle.Points;
        int contours = oracle.Contours;
        var metrics = (outline.HorizontalAdvance, outline.LinearHorizontalAdvance, outline.BearingX,
            outline.BearingY, outline.Width, outline.Height);
        bool same = outline.Points == points
            && outline.Contours == contours
            && outline.X.SequenceEqual(oracleOutline.X.AsSpan(0, points))
            && outline.Y.SequenceEqual(oracleOutline.Y.AsSpan(0, points))
            && outline.Tags.SequenceEqual(oracleOutline.Tags.AsSpan(0, points))
            && outline.ContourEnds.SequenceEqual(oracleOutline.ContourEnds.AsSpan(0, contours))
            && metrics == oracle.Metrics;
        if (same)
        {
            differences.Same();
            return;
        }

        differences.Compare($"{at} points, contours", (outline.Points, outline.Contours), (points, contours));
        differences.Compare($"{at} metrics", metrics, oracle.Metrics);
        differences.Compare<string, long>($"{at} x", outline.X, oracleOutline.X.AsSpan(0, points));
        differences.Compare<string, long>($"{at} y", outline.Y, oracleOutline.Y.AsSpan(0, points));
        differences.Compare<string, byte>($"{at} tags", outline.Tags, oracleOutline.Tags.AsSpan(0, points));
        differences.Compare<string, ushort>(
            $"{at} contour ends", outline.ContourEnds, oracleOutline.ContourEnds.AsSpan(0, contours));
    }

    /// <summary>
    /// Every face of every font: the face count, its metrics, names and flags, and its character maps, the same
    /// ones in the same order and the same one selected.
    /// </summary>
    [Test]
    public async Task FacesReadAsFreeTypeReadsThem()
    {
        Oracle.Require();
        var differences = new Differences("faces, the port against FreeType", shown: 40);
        var tally = new Tally();
        foreach (Font font in AllFonts.Value)
        {
            CompareFile(differences, tally, font.Name, font.Data, Checks.Face);
        }

        Console.WriteLine($"Faces: {tally}");
        differences.AssertNone();
        await Assert.That(tally.TrueTypeFaces).IsGreaterThan(20);
    }

    /// <summary>
    /// Every glyph of every TrueType and CFF face loads as FreeType loads it in font units, unhinted: the same
    /// contours, points and tags, the same advance and bearings, or an error from both.
    /// </summary>
    [Test]
    public async Task OutlinesAreFreeTypes()
    {
        Oracle.Require();
        var differences = new Differences("outlines, the port against FreeType", shown: 40);
        var tally = new Tally();
        foreach (Font font in AllFonts.Value)
        {
            CompareFile(differences, tally, font.Name, font.Data, Checks.Glyphs);
        }

        Console.WriteLine($"Outlines: {tally}");
        differences.AssertNone();
        await Assert.That(tally.Glyphs).IsGreaterThan(50_000);
    }

    /// <summary>
    /// Each face's character map: walked as FT_Get_First_Char and FT_Get_Next_Char walk it, every code point
    /// and a stride through the rest of 32 bits looked up, and the variation selectors of format 14.
    /// </summary>
    [Test]
    public async Task CharacterMapsAreFreeTypes()
    {
        Oracle.Require();
        var differences = new Differences("character maps, the port against FreeType", shown: 40);
        var tally = new Tally();
        foreach (Font font in AllFonts.Value)
        {
            CompareFile(differences, tally, font.Name, font.Data, Checks.Walk | Checks.FullRange | Checks.Variants);
        }

        Console.WriteLine($"Character maps: {tally}");
        differences.AssertNone();
        await Assert.That(tally.CodePoints).IsGreaterThan(20L * (LastCodePoint + 1));
        await Assert.That(tally.Variants).IsGreaterThan(1_000);
    }

    /// <summary>
    /// HarfBuzz's line ascender, descender and gap, underline and strikeout of each face, as the port gives them
    /// by HarfBuzz's rules, which aren't FreeType's.
    /// </summary>
    [Test]
    public async Task LineMetricsAreHarfBuzzs()
    {
        Oracle.Require();
        var differences = new Differences("line metrics, the port against HarfBuzz", shown: 40);
        int faces = 0;
        foreach (Font font in AllFonts.Value)
        {
            int count = FontFile.CountFaces(font.Data);
            for (int index = 0; index < count; index++)
            {
                FontFace? port = FontFace.Open(font.Data, index, out _);
                if (port == null)
                {
                    continue;
                }

                faces++;
                Oracle.HarfBuzzMetrics.Answer expected = Oracle.HarfBuzzMetrics.Read(font.Data, index);
                differences.Compare($"{font.Name}#{index}", PortAnswer(port, 0), expected);
            }
        }

        differences.AssertNone();
        await Assert.That(faces).IsGreaterThan(20);
    }

    /// <summary>
    /// The line metrics of each variable face at points across its design space, MVAR varying them, against
    /// HarfBuzz's with the same variations set: at 64 times the face's units, which shows a delta to 1/64 of a unit,
    /// and at 16 and 13 px in 26.6, as text is drawn.
    /// </summary>
    [Test]
    public async Task VariedLineMetricsAreHarfBuzzs()
    {
        Oracle.Require();
        var differences = new Differences("varied line metrics, the port against HarfBuzz", shown: 40);
        int pointsCompared = 0;
        int moved = 0;
        foreach (Font font in VariableFonts.Value)
        {
            FontFace? port = FontFace.Open(font.Data, 0, out _);
            FontVariations? variations = port?.GetVariations(out _);
            if (port == null || variations == null)
            {
                continue;
            }

            uint[] tags = [.. variations.Axes.Select(axis => axis.Tag)];
            Oracle.HarfBuzzMetrics.Answer atDefault = PortAnswer(port, port.UnitsPerEm * 64);
            foreach (long[] point in DesignPoints(variations.Axes, variations))
            {
                if (port.SetDesignCoordinates(point) != FontError.None)
                {
                    continue;
                }

                float[] values = [.. point.Select(value => value / 65536f)];
                foreach (int scale in (int[])[port.UnitsPerEm * 64, 16 * 64, 13 * 64])
                {
                    Oracle.HarfBuzzMetrics.Answer expected =
                        Oracle.HarfBuzzMetrics.Read(font.Data, 0, scale, tags, values);
                    Oracle.HarfBuzzMetrics.Answer answer = PortAnswer(port, scale);
                    differences.Compare($"{font.Name} at ({Point(point)}), scale {scale}", answer, expected);
                    if (scale == port.UnitsPerEm * 64 && answer != atDefault)
                    {
                        moved++;
                    }
                }

                pointsCompared++;
            }
        }

        Console.WriteLine($"Varied line metrics: {pointsCompared} points, {moved} moved by MVAR");
        differences.AssertNone();
        await Assert.That(pointsCompared).IsGreaterThan(0);
    }

    // The port's metrics scaled as HarfBuzz scales a position: roundf(value * (scale / units per em)), in floats;
    // a scale of 0 for HarfBuzz's own, its units.
    private static Oracle.HarfBuzzMetrics.Answer PortAnswer(FontFace port, int scale)
    {
        const int Untouched = Oracle.HarfBuzzMetrics.Untouched;
        float multiplier = scale == 0 ? 1f : scale / (float)port.UnitsPerEm;
        bool extents = port.TryGetLineMetrics(out float ascender, out float descender, out float lineGap);
        bool underline = port.TryGetUnderline(out float underlineOffset, out float underlineSize);
        bool strikeout = port.TryGetStrikeout(out float strikeoutOffset, out float strikeoutSize);
        return new Oracle.HarfBuzzMetrics.Answer(
            extents,
            Scale(ascender, multiplier),
            Scale(descender, multiplier),
            Scale(lineGap, multiplier),
            underline,
            underline ? Scale(underlineSize, multiplier) : Untouched,
            underline,
            underline ? Scale(underlineOffset, multiplier) : Untouched,
            strikeout,
            strikeout ? Scale(strikeoutSize, multiplier) : Untouched,
            strikeout,
            strikeout ? Scale(strikeoutOffset, multiplier) : Untouched);
    }

    private static int Scale(float value, float multiplier)
    {
        return (int)MathF.Round(value * multiplier, MidpointRounding.AwayFromZero);
    }

    // Small fonts, damaged below: the tests' Hebrew, a variable font read at its default, and colour bitmap fonts
    // and, where they are installed, Droid Sans Armenian and an OTTO font of each system's.
    private static List<(string Name, byte[] Data)> DamageSeeds()
    {
        List<(string, byte[])> seeds =
        [
            ("NotoSansHebrew.ttf", OwnFont("NotoSansHebrew.ttf")),
            ("CbdtTest.ttf", OwnFont("CbdtTest.ttf")),
        ];
        string[] installed =
        [
            "/usr/share/fonts/google-droid-sans-fonts/DroidSansArmenian.ttf",
            "/usr/share/fonts/aajohan-comfortaa-fonts/Comfortaa-Regular.otf",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "ROGFonts-Regular_0.otf"),
        ];
        foreach (string path in installed)
        {
            if (File.Exists(path))
            {
                seeds.Add((Path.GetFileName(path), File.ReadAllBytes(path)));
            }
        }

        return seeds;
    }

    /// <summary>
    /// A copy of <paramref name="file"/> with one to eight bytes changed, each in a table the directory names, most
    /// often near the table's start where its counts and offsets are, or in the directory itself.
    /// </summary>
    private static byte[] Damage(byte[] file, Random random)
    {
        byte[] damaged = (byte[])file.Clone();
        int tables = file.Length >= 12 ? (file[4] << 8) | file[5] : 0;
        int changes = random.Next(1, 9);
        for (int change = 0; change < changes; change++)
        {
            int table = random.Next(-1, tables);
            long start = 0;
            long length = 12 + (16L * tables);
            if (table >= 0 && 12 + (16 * table) + 16 <= file.Length)
            {
                int entry = 12 + (16 * table);
                start = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(entry + 8));
                length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(entry + 12));
            }

            if (start >= file.Length || length == 0)
            {
                continue;
            }

            length = Math.Min(length, file.Length - start);
            long within = random.Next(2) == 0 ? Math.Min(length, 64) : length;
            long at = start + (long)(random.NextDouble() * within);
            damaged[at] = random.Next(4) switch
            {
                0 => 0,
                1 => 0xFF,
                2 => (byte)(damaged[at] ^ (1 << random.Next(8))),
                _ => (byte)random.Next(256),
            };
        }

        return damaged;
    }

    /// <summary>
    /// The small fonts damaged a few bytes at a time, the same damage each run: where FreeType opens a copy the
    /// port opens it too, and reads the same metrics, flags, maps and outlines from it.
    /// </summary>
    [Test]
    public async Task DamagedFontsReadAsFreeTypeReadsThem()
    {
        Oracle.Require();
        var differences = new Differences("damaged fonts, the port against FreeType", shown: 40);
        var tally = new Tally();
        var random = new Random(29);
        foreach ((string name, byte[] data) in DamageSeeds())
        {
            for (int copy = 0; copy < 1000; copy++)
            {
                byte[] damaged = Damage(data, random);
                CompareFile(
                    differences,
                    tally,
                    $"{name} damaged {copy}",
                    damaged,
                    Checks.Face | Checks.Glyphs | Checks.Walk | Checks.SomeCodes | Checks.Variants);
            }
        }

        Console.WriteLine($"Damaged: {tally}");
        differences.AssertNone();
        await Assert.That(tally.Faces).IsGreaterThan(1_000);
    }

    /// <summary>
    /// Any file opens or is refused, and every glyph of a face that opens loads or is refused, without an
    /// exception, a hang or memory without limit.
    /// </summary>
    [Test]
    public async Task AnyFileOpensOrIsRefusedWithoutAnErrorOrALongWait()
    {
        List<byte[]> seeds = [];
        foreach ((string _, byte[] data) in DamageSeeds())
        {
            seeds.Add(data);
        }

        var outline = new FontGlyphOutline();
        FuzzResult result = Fuzz.Run(
            "fonts",
            input =>
            {
                byte[] file = input.ToArray();
                int faces = Math.Min(FontFile.CountFaces(file), 4);
                for (int index = 0; index < Math.Max(faces, 1); index++)
                {
                    FontFace? face = FontFace.Open(file, index, out _);
                    if (face == null)
                    {
                        continue;
                    }

                    ReadAll(face, outline);
                }
            },
            seeds,
            TimeSpan.FromSeconds(5));

        Console.WriteLine($"Fonts fuzzed: {result.Inputs} inputs");
        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(500);
    }

    // Everything a face can be asked: its names, metrics, every glyph and its whole character map.
    /// <summary>
    /// The same of each CFF face, a CFF2 one set away from its default among them: once the outline and the
    /// interpreter's arrays have grown, loading every glyph again, in font units and hinted, allocates nothing.
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task LoadingCffGlyphsAllocatesNothingOnceWarm()
    {
        List<(string Name, byte[] Data)> seeds = CffDamageSeeds();
        if (seeds.Count == 0)
        {
            Skip.Test("no OTTO font installed");
        }

        foreach ((string _, byte[] data) in seeds)
        {
            FontFace face = FontFace.Open(data, 0, out _)!;
            FontVariations? variations = face.GetVariations(out _);
            if (variations is not null)
            {
                long[] point = [.. variations.Axes.Select(axis => axis.Maximum)];
                await Assert.That(face.SetDesignCoordinates(point)).IsEqualTo(FontError.None);
            }

            var outline = new FontGlyphOutline();
            long warm = ReadAll(face, outline);
            HintAll(face, outline);

            long sum;
            long allocated;
            using (NoGc.Region())
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                sum = ReadAll(face, outline);
                HintAll(face, outline);
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }

            await Assert.That(sum).IsEqualTo(warm);
            await Allocations.AssertNone(allocated);
        }
    }

    private static long ReadAll(FontFace face, FontGlyphOutline outline)
    {
        long sum = face.FamilyName?.Length ?? 0;
        sum += face.UnitsPerEm + face.Ascender + face.CharacterMaps.Count;
        face.TryGetLineMetrics(out float ascender, out _, out _);
        sum += (long)ascender;
        for (uint glyph = 0; glyph <= face.GlyphCount; glyph++)
        {
            if (face.LoadGlyph(glyph, outline) == FontError.None)
            {
                sum += outline.Points;
            }
        }

        uint code = face.FirstCharacter(out uint found);
        for (int step = 0; found != 0 && step < 1_000_000; step++)
        {
            sum += found + face.GlyphIndex(code, 0xFE0F);
            code = face.NextCharacter(code, out found);
        }

        for (uint lookup = 0; lookup < 0x3000; lookup += 7)
        {
            sum += face.GlyphIndex(lookup);
        }

        return sum;
    }

    // Where a table starts in a single font's directory.
    private static int TableAt(byte[] file, string tag)
    {
        int tables = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4));
        for (int i = 0; i < tables; i++)
        {
            int entry = 12 + (16 * i);
            if (System.Text.Encoding.ASCII.GetString(file, entry, 4) == tag)
            {
                return (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(entry + 8));
            }
        }

        throw new InvalidOperationException($"no {tag} table");
    }

    /// <summary>
    /// The fuzzer's finding: an ascender or descender of -32,768, the least a short holds, which HarfBuzz gives as
    /// 32,768 and -32,768 where taking its size as a short overflowed, from OS/2's typographic metrics and from
    /// hhea's.
    /// </summary>
    [Test]
    public async Task TheLeastAscenderIsHarfBuzzs()
    {
        Oracle.Require();
        byte[] typographic = OwnFont("NotoSansHebrew.ttf");
        int os2 = TableAt(typographic, "OS/2");
        typographic[os2 + 63] |= 0x80; // USE_TYPO_METRICS
        BinaryPrimitives.WriteInt16BigEndian(typographic.AsSpan(os2 + 68), short.MinValue);
        BinaryPrimitives.WriteInt16BigEndian(typographic.AsSpan(os2 + 70), short.MinValue);
        byte[] horizontal = OwnFont("NotoSansHebrew.ttf");
        int hhea = TableAt(horizontal, "hhea");
        horizontal[TableAt(horizontal, "OS/2") + 63] &= 0x7F; // so hhea's are the ones used
        BinaryPrimitives.WriteInt16BigEndian(horizontal.AsSpan(hhea + 4), short.MinValue);
        BinaryPrimitives.WriteInt16BigEndian(horizontal.AsSpan(hhea + 6), short.MinValue);
        foreach (byte[] file in new[] { typographic, horizontal })
        {
            FontFace face = FontFace.Open(file, 0, out _)!;
            Oracle.HarfBuzzMetrics.Answer expected = Oracle.HarfBuzzMetrics.Read(file, 0);
            await Assert.That(PortAnswer(face, 0)).IsEqualTo(expected);
            await Assert.That(expected.Ascender).IsEqualTo(32_768);
        }
    }

    /// <summary>
    /// The damaged fonts' finding, in the tests' own colour bitmap font: a face of bitmaps alone has no underline,
    /// though its post table gives one, as FreeType sets it only with the metrics of a scalable face.
    /// </summary>
    [Test]
    public async Task AFaceOfBitmapsAloneHasNoUnderline()
    {
        Oracle.Require();
        byte[] file = OwnFont("CbdtTest.ttf");
        FontFace face = FontFace.Open(file, 0, out _)!;
        using FreeType.Face oracle = FreeType.Face.Open(file, 0, out _)!;
        int post = TableAt(file, "post");
        await Assert.That(BinaryPrimitives.ReadInt16BigEndian(file.AsSpan(post + 10))).IsNotEqualTo((short)0);
        await Assert.That((face.FaceFlags & FontFaceFlags.Scalable) == 0).IsTrue();
        await Assert.That((face.UnderlinePosition, face.UnderlineThickness))
            .IsEqualTo((oracle.UnderlinePosition, oracle.UnderlineThickness));
        await Assert.That(face.UnderlineThickness).IsEqualTo(0);
    }

    /// <summary>
    /// An OTTO face opens with its metrics and character map, and its glyphs load as cubic curves: tag 2 for a
    /// control point, as FreeType's FT_CURVE_TAG_CUBIC.
    /// </summary>
    [Test]
    public async Task ACffFacesGlyphsLoadAsCubicCurves()
    {
        List<(string Name, byte[] Data)> seeds = CffDamageSeeds();
        if (seeds.Count == 0)
        {
            Skip.Test("no OTTO font installed");
        }

        var outline = new FontGlyphOutline();
        int cubicGlyphs = 0;
        foreach ((string name, byte[] data) in seeds)
        {
            FontFace? face = FontFace.Open(data, 0, out FontError error);
            await Assert.That(error).IsEqualTo(FontError.None);
            await Assert.That(face!.OutlineFormat).IsEqualTo(FontOutlineFormat.Cff);
            uint glyph = face.GlyphIndex('A');
            await Assert.That(glyph).IsNotEqualTo(0u);
            await Assert.That(face.LoadGlyph(glyph, outline)).IsEqualTo(FontError.None);
            await Assert.That(outline.Contours).IsGreaterThan(0);
            await Assert.That(outline.HorizontalAdvance).IsGreaterThan(0);
            int curved = 0;
            for (uint each = 0; each < face.GlyphCount; each++)
            {
                if (face.LoadGlyph(each, outline) == FontError.None && outline.Tags.Contains((byte)2))
                {
                    curved++;
                }
            }

            Console.WriteLine($"{name}: {curved} of {face.GlyphCount} glyphs have cubic control points");
            cubicGlyphs += curved;
        }

        if (cubicGlyphs == 0)
        {
            Skip.Test("the OTTO fonts installed draw with straight lines alone");
        }
    }

    /// <summary>
    /// Once the outline has held the largest glyph, loading every glyph of a face again and looking up every
    /// code of the BMP allocates nothing.
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task LoadingGlyphsAllocatesNothingOnceWarm()
    {
        FontFace face = FontFace.Open(OwnFont("NotoSans-Regular.ttf"), 0, out _)!;
        var outline = new FontGlyphOutline();
        long warm = ReadAll(face, outline);

        long sum;
        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            sum = ReadAll(face, outline);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        await Assert.That(sum).IsEqualTo(warm);
        await Allocations.AssertNone(allocated);
    }

    /// <summary>
    /// What loading every glyph of Noto Sans takes, the port against FreeType, as the median of nine rounds.
    /// It says, rather than asserting a speed.
    /// </summary>
    [Test]
    [NotInParallel]
    public async Task LoadingEveryGlyphIsTimedAgainstFreeType()
    {
        Oracle.Require();
        byte[] data = OwnFont("NotoSans-Regular.ttf");
        FontFace face = FontFace.Open(data, 0, out _)!;
        using FreeType.Face oracle = FreeType.Face.Open(data, 0, out _)!;
        var outline = new FontGlyphOutline();
        var portTimes = new double[9];
        var oracleTimes = new double[9];
        long points = 0;
        long oraclePoints = 0;
        for (int round = -2; round < portTimes.Length; round++)
        {
            var clock = Stopwatch.StartNew();
            points = 0;
            for (uint glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                face.LoadGlyph(glyph, outline);
                points += outline.Points;
            }

            double port = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            oraclePoints = 0;
            for (uint glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                oracle.Load(glyph);
                oraclePoints += oracle.Points;
            }

            double freeType = clock.Elapsed.TotalMilliseconds;
            if (round >= 0)
            {
                portTimes[round] = port;
                oracleTimes[round] = freeType;
            }
        }

        Array.Sort(portTimes);
        Array.Sort(oracleTimes);
        string runtime = Allocations.Measured ? "NativeAOT" : "JIT";
        Console.WriteLine(
            $"Every glyph of NotoSans-Regular ({face.GlyphCount}) under {runtime}: the port {portTimes[4]:F2} ms, "
            + $"FreeType {oracleTimes[4]:F2} ms, the median of nine");
        await Assert.That(points).IsEqualTo(oraclePoints);
    }
}
