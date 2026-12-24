using System.Buffers.Binary;
using CushtyUI.Text.Fonts;
using HarfBuzz = CushtyUI.Tests.Ports.Oracle.HarfBuzzShaper;

namespace CushtyUI.Tests.Ports;

/// <summary>Arabic on fonts with no joining forms in GSUB, which HarfBuzz shapes by its fallback.</summary>
public partial class ShapingTests
{
    // HarfBuzz's own test fonts its fallback shapes: two encoded in Windows-1256 and one of presentation forms.
    private static readonly string[] FallbackTestFonts =
        ["SimpArabicTest.ttf", "TradArabicTest.ttf", "df768b9c257e0c9c35786c47cae15c46571d56be.ttf"];

    // Arabic the fallback's forms and ligatures meet: every letter in each form, lam with each alef and with the
    // letters of the three-letter ligatures, shadda with each vowel, marks between letters, joiners and tatweel,
    // Persian and Urdu letters with no presentation forms of their own, and the forms typed themselves.
    private static readonly string[] ArabicFallbackTexts =
    [
        "ء آ أ ؤ إ ئ ا ب ة ت ث ج ح خ د ذ ر ز س ش ص ض ط ظ ع غ ف ق ك ل م ن ه و ى ي",
        "ببب تئت ثجث جحج خسخ شصش ضطض ظعظ غفغ قكق لمل نهن يىي هـه ئـئ",
        "لا لأ لإ لآ ـلا ـلأ ـلإ ـلآ للا كلا ىلا",
        "لله الله لِله لّه لمح لمج للّه ملمحم بمحمد",
        "بم بمب تم تح تخ تج بر بن بي تر تن تي ثم جم حم خم سم شم في لج لح لخ لم لي له مج مح مخ مم نم نج نح ني ير ين",
        "بَّ بُّ بِّ بٌّ بًّ ّ َّ شدَّة",
        "مَرْحَبًا بِكُمْ فِي الْعَالَمِ لَا لِأَ",
        "ب‍ ‍ب ب‌ب ب‍ب ل‍ا ل‌ا ـبـ ـ",
        "فارسی گچپژ یک ی ک اردو ٹ ڈ ے ۓ ې ۋ ۆ",
        "ﺑ ﺒ ﺐ ﺏ ﻻ ﻼ ﷲ ﲈ",
        "عربي (English) «نص» 2024 ١٢٣",
    ];

    /// <summary>
    /// Arabic on fonts with no joining forms in GSUB, at each size: Windows' fonts with presentation forms in their
    /// cmap, GSUB taken away and GDEF too, and HarfBuzz's own test fonts. The fallback's forms and ligatures, on
    /// presentation forms and on Windows-1256 fonts, as HarfBuzz gives them.
    /// </summary>
    [Test]
    public async Task ArabicFallbackShapesAsHarfBuzzDoes()
    {
        Oracle.Require();
        var differences = new Differences("Arabic fallback text, the port against HarfBuzz", shown: 40);
        var buffer = new ShapingBuffer();
        int fallbacks = 0;
        foreach ((string name, byte[] data) in FallbackFonts())
        {
            FontFace? face = FontFace.Open(data, 0, out _);
            if (face == null || face.GlyphIndex(0x0627) == 0)
            {
                continue;
            }

            var port = new ShapingFont(face);
            using var oracle = new HarfBuzz(data, 0);
            foreach (Size size in Sizes)
            {
                int scale = size.Scale == 0 ? port.UnitsPerEm : size.Scale;
                port.SetScale(scale, scale);
                port.XPpem = size.Ppem;
                port.YPpem = size.Ppem;
                oracle.SetScale(scale);
                oracle.SetPpem(size.Ppem);
                for (int text = 0; text < ArabicFallbackTexts.Length; text++)
                {
                    string input = $"{name} at {scale}/{size.Ppem}, text {text}";
                    CompareText(differences, input, port, buffer, oracle, ArabicFallbackTexts[text]);
                }
            }

            var key = new ShapePlanKey(ShapingDirection.RightToLeft, 0x41726162, buffer.Language,
                port.SubstitutionVariations, port.PositioningVariations);
            if (port.Plan(key, []).ShaperData is ArabicShaper.ArabicPlan { Fallback: not null })
            {
                fallbacks++;
            }
        }

        Console.WriteLine($"Arabic fallback: {fallbacks} fonts shaped by it, {differences.Compared} runs");
        differences.AssertNone();
        await Assert.That(fallbacks).IsGreaterThan(OperatingSystem.IsWindows() ? 10 : 0);
    }

    /// <summary>
    /// Shaping Arabic again on the fonts the fallback shapes, with the plans and their lookups made the first time,
    /// allocates nothing.
    /// </summary>
    [Test]
    [NotInParallel] // allocation counters: a GC triggered by a parallel test skews the per-thread count
    public async Task ArabicFallbackAllocatesNothingOnceWarm()
    {
        var ports = new List<ShapingFont>();
        foreach ((string _, byte[] data) in FallbackFonts())
        {
            if (FontFace.Open(data, 0, out _) is { } face)
            {
                var port = new ShapingFont(face);
                port.SetScale(13 * 64, 13 * 64);
                ports.Add(port);
            }
        }

        var buffer = new ShapingBuffer();
        FontFeature[] features = [new(0x726C6967, 0, 2, 5)];
        int warm = ShapeAll(ports, buffer, features, ArabicFallbackTexts);
        int glyphs;
        long allocated;
        using (NoGc.Region())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            glyphs = ShapeAll(ports, buffer, features, ArabicFallbackTexts);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Console.WriteLine($"{ports.Count} fallback fonts, {glyphs} glyphs shaped again: {allocated} B");
        await Assert.That(glyphs).IsEqualTo(warm);
        await Allocations.AssertNone(allocated);
    }

    // The fonts of the fallback: each Arabic font with presentation forms without GSUB and without GSUB and GDEF,
    // then HarfBuzz's test fonts as they are.
    private static IEnumerable<(string Name, byte[] Data)> FallbackFonts()
    {
        foreach (Font font in AllFonts.Value)
        {
            FontFace? face = FontFace.Open(font.Data, 0, out _);
            if (face == null || face.GlyphIndex(0x0627) == 0 || face.GlyphIndex(0xFEDF) == 0 ||
                !HasTable(font.Data, GsubTag))
            {
                continue;
            }

            byte[] withoutGsub = MisnameTable(font.Data, GsubTag);
            yield return ($"{font.Name} without GSUB", withoutGsub);
            if (HasTable(font.Data, GdefTag))
            {
                yield return ($"{font.Name} without GSUB and GDEF", MisnameTable(withoutGsub, GdefTag));
            }
        }

        string? folder = InHouseFolder();
        if (folder == null)
        {
            yield break;
        }

        foreach (string name in FallbackTestFonts)
        {
            string path = Path.Combine(folder, "fonts", name);
            if (File.Exists(path))
            {
                yield return (name, File.ReadAllBytes(path));
            }
        }
    }

    private static bool HasTable(byte[] file, uint tag) => TableRecord(file, tag) >= 0;

    // The directory record of table `tag` of the first face, -1 where it has none.
    private static int TableRecord(byte[] file, uint tag)
    {
        int at = BinaryPrimitives.ReadUInt32BigEndian(file) == 0x74746366
            ? (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(12))
            : 0;
        int tables = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at + 4));
        for (int i = 0; i < tables; i++)
        {
            int record = at + 12 + (16 * i);
            if (BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(record)) == tag)
            {
                return record;
            }
        }

        return -1;
    }

    /// <summary>A copy of a font whose directory misnames table <paramref name="tag"/>, so neither finds it.</summary>
    private static byte[] MisnameTable(byte[] file, uint tag)
    {
        byte[] changed = (byte[])file.Clone();
        changed[TableRecord(file, tag) + 3] ^= 0x20;
        return changed;
    }

    /// <summary>
    /// Arabic shaped by the fallback on a font whose cmap is damaged anywhere ends without an exception or a hang,
    /// whatever the cmap maps the letters and their presentation forms to.
    /// </summary>
    [Test]
    public async Task DamagedCharacterMapsShapeArabicFallbackWithoutAnError()
    {
        string? folder = InHouseFolder();
        string path = folder == null ? "" : Path.Combine(folder, "fonts", FallbackTestFonts[2]);
        if (!File.Exists(path))
        {
            Console.WriteLine("HarfBuzz's test fonts are not beside native/out; the damaged cmaps are skipped.");
            return;
        }

        byte[] font = File.ReadAllBytes(path);
        const uint CmapTag = 0x636D6170;
        Dictionary<uint, byte[]> tables = ReadTables(font);
        var buffer = new ShapingBuffer();
        FuzzResult result = Fuzz.Run(
            "arabic-fallback-cmap",
            input =>
            {
                Dictionary<uint, byte[]> damaged = new(tables) { [CmapTag] = input.ToArray() };
                FontFace? face = FontFace.Open(WriteTables(damaged), 0, out _);
                if (face == null)
                {
                    return;
                }

                var port = new ShapingFont(face);
                foreach (string text in ArabicFallbackTexts)
                {
                    buffer.Clear();
                    buffer.AddUtf16(text);
                    buffer.GuessSegmentProperties();
                    TextShaper.Shape(port, buffer);
                }
            },
            [tables[CmapTag]],
            TimeSpan.FromSeconds(5));
        Console.WriteLine($"{result.Inputs} damaged cmaps shaped with");
        result.AssertPassed();
        await Assert.That(result.Inputs).IsGreaterThan(100);
    }
}
