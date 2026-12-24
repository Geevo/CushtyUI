using System.Globalization;
using System.Text;
using CushtyUI.Text.Fonts;
using HarfBuzz = CushtyUI.Tests.Ports.Oracle.HarfBuzzShaper;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// The C# shaper (CushtyUI.Text.Fonts' TextShaper) against HarfBuzz's hb_shape, the library it is to take the place
/// of: the same glyphs, clusters, flags, advances and offsets for real text in each script, on the tests' own fonts
/// and the system's, at several sizes and, for variable fonts, at several points of their axes.
/// </summary>
public partial class ShapingTests
{
    // Windows' own fonts the shaper is compared on, each skipped where it isn't installed: Latin faces of many
    // designs and foundries, symbols, CJK collections, colour emoji, variable faces and the fonts of other scripts.
    private static readonly string[] WindowsFonts =
    [
        "arial.ttf", "arialbd.ttf", "times.ttf", "timesi.ttf", "cour.ttf", "segoeui.ttf", "segoeuib.ttf",
        "calibri.ttf", "cambria.ttc", "consola.ttf", "georgia.ttf", "tahoma.ttf", "verdana.ttf", "seguisym.ttf",
        "Gabriola.ttf", "constan.ttf", "corbel.ttf", "Candara.ttf", "pala.ttf", "trebuc.ttf", "sylfaen.ttf",
        "micross.ttf", "comic.ttf", "impact.ttf", "l_10646.ttf", "framd.ttf", "CascadiaCode.ttf", "msyh.ttc",
        "YuGothR.ttc", "simsun.ttc", "malgun.ttf", "seguiemj.ttf", "bahnschrift.ttf", "SegUIVar.ttf",
        "SitkaVF.ttf", "gadugi.ttf", "ebrima.ttf", "Nirmala.ttc", "LeelawUI.ttf", "mmrtext.ttf", "javatext.ttf",
        "himalaya.ttf", "ROGFonts-Regular_0.otf", "PAPYRUS.TTF", "GARA.TTF", "BKANT.TTF",
        "DUBAI-REGULAR.TTF", "tahomabd.ttf", "LeelUIsl.ttf", "mmrtextb.ttf", "monbaiti.ttf", "phagspa.ttf",
        "ntailu.ttf",
    ];

    // The same for Linux: fonts Fedora's and Debian's packages install under these names, each skipped where it
    // isn't, found anywhere under the system's font folders.
    private static readonly string[] LinuxFonts =
    [
        "LiberationSans-Regular.ttf", "LiberationSans-Bold.ttf", "LiberationSerif-Regular.ttf",
        "LiberationSerif-Italic.ttf", "LiberationMono-Regular.ttf", "DejaVuSans.ttf", "DejaVuSerif.ttf",
        "DejaVuSansMono.ttf", "Cantarell-VF.otf", "NotoSansCJK-VF.ttc", "NotoSansCJK-Regular.ttc",
        "DroidSansFallbackFull.ttf", "NotoSansArabic[wght].ttf", "NotoSansArabic-Regular.ttf",
        "NotoNaskhArabic[wght].ttf", "NotoNaskhArabic-Regular.ttf", "DroidKufi-Regular.ttf",
        "DroidSansHebrew-Regular.ttf", "NotoSansHebrew[wght].ttf", "NotoSansHebrew-Regular.ttf",
        "NotoSansDevanagari[wght].ttf", "NotoSansDevanagari-Regular.ttf", "NotoSansBengali[wght].ttf",
        "NotoSansBengali-Regular.ttf", "NotoSansTamil[wght].ttf", "NotoSansTamil-Regular.ttf",
        "NotoSansTelugu[wght].ttf", "NotoSansTelugu-Regular.ttf", "NotoSansMalayalam[wght].ttf",
        "NotoSansMalayalam-Regular.ttf", "RIT-Rachana-Regular.otf", "NotoSansKhmer[wght].ttf",
        "NotoSansKhmer-Regular.ttf", "NotoSerifKhmer[wght].ttf", "Padauk-Regular.ttf", "NotoSansMyanmar[wght].ttf",
        "NotoSansMyanmar-Regular.ttf", "NotoSansThai[wght].ttf", "NotoSansThai-Regular.ttf", "DroidSansThai.ttf",
        "NotoSansLao[wght].ttf", "NotoSansLao-Regular.ttf", "NotoSansSinhala[wght].ttf", "NotoSansSinhala-Regular.ttf",
        "NotoSerifSinhala[wght].ttf", "Jomolhari-alpha3c-0605331.ttf", "NotoSerifTibetan[wght].ttf",
        "NotoSansJavanese[wght].ttf", "NotoSansJavanese-Regular.ttf", "NotoSansMongolian-Regular.ttf",
        "NotoSansPhagsPa-Regular.ttf", "NotoSansTaiLe-Regular.ttf", "NotoSansTaiTham[wght].ttf",
        "NotoSansBalinese[wght].ttf", "NotoSansBalinese-Regular.ttf",
    ];

    private static readonly string[] LinuxFontFolders = ["/usr/share/fonts", "/usr/local/share/fonts"];

    // Text the default shaper takes: Latin with ligatures, kerning and stacked marks, Greek, Cyrillic, CJK, the
    // spaces and ignorables the shaper treats on its own, emoji sequences and a mark with nothing before it.
    private static readonly string[] DefaultTexts =
    [
        "Hello, World! office affine fjord ffi ffl fft Th",
        "AVATAR WAVE To Ty Yo LT PA F. V, Wo \"quoted\" 'single'",
        "The quick brown fox jumps over the lazy dog. 0123456789 1/2 3⁄4 ½ 12⁄345",
        "Café naïve résumé coöperate é ä́ ộ ǖ",
        "Tiếng Việt có dấu: Hà Nội, Nguyễn, ở đâu",
        "Καλημέρα κόσμε, ἀρχὴ ᾅ",
        "Съешь же ещё этих булок, й й",
        "漢字かな交じり文、日本語。中文（括号）",
        "a b c d e f g　h i j k l m n",
        "soft­hyphen zero​width‌‍join ⁦isolate⁩ a️ non‑breaking",
        "\U0001F44D\U0001F3FD \U0001F468‍\U0001F469‍\U0001F467 \U0001F1EC\U0001F1E7\U0001F1EB\U0001F1F7 ❤️ #️⃣",
        "x̧̖́ Å Å Ạ̀ q̣̇́ į́̂",
        "∑∫√∞≠≤≥ ×÷ ‰ ←→ ①②",
        "́abc ̀",
        "边0 葛\U000E0101 ‖︀ a͏́ A͏̀",
    ];

    // Text of the joining and the Hebrew shapers: letters in each form, marks and their reordering, tatweel,
    // joiners, digits, Persian and Urdu letters, Hebrew points with meteg and the forms composed for old fonts,
    // Syriac with its Alaph forms.
    private static readonly string[] JoiningAndHebrewTexts =
    [
        "السلام عليكم ورحمة الله وبركاته",
        "لا إله إلا الله، لأن لآلئ",
        "مَرْحَبًا بِكُمْ فِي الْعَالَمِ ١٢٣ 456",
        "كـتـاب ـبـ ب‍ ‌ب ب‌ب ب‍ب",
        "فارسی گچپژ ی ک اردو ٹ ڈ ے",
        "بّٕ بٰٔ سُّٓ لٓٔ ٱلۡ",
        "שָׁלוֹם עוֹלָם בְּרֵאשִׁית בָּרָא",
        "אַ֫ בְּֽ אֲָֽ בַּ֑ יִ וֹ שּׁ שׂ פּ ײַ",
        "ܫܠܡܐ ܥܠܡܐ ܐܠܦ ܕܪ",
        "عربي (English) «نص» 2024",
    ];

    // Text of the Indic shaper: conjuncts, reph, half forms and ZWJ/ZWNJ, pre-base matras and split vowels, nukta,
    // a broken cluster and a forbidden vowel sequence (each a dotted circle), Kannada's Ra, halant, ZWJ, Malayalam
    // chillus and Tamil, in each of the nine scripts.
    private static readonly string[] IndicTexts =
    [
        "नमस्ते दुनिया, क्षत्रिय श्री र्क कि र्कि द्ध ह्म क़ ज़्ज़ क्‍ष क्‌ष ि अा ॐ",
        "हिन्दी पर्वत धर्म्य क्ष्म्य त्र्य रु रू हृ ड़ि कं कः कँ १२३",
        "বাংলা ভাষা কর্ম কৌ কো র্য ক্ষ য় ড় ৎ কি্",
        "ਪੰਜਾਬੀ ਗੁਰਮੁਖੀ ਕ੍ਰ ਸ੍ਵ ਖ਼ ਕਿੰ ਅਾ",
        "ગુજરાતી ભાષા ર્ક ક્ષ કિ",
        "ଓଡ଼ିଆ କ୍ଷ ର୍କ କୈ କୌ",
        "தமிழ் மொழி கொ கோ கௌ க்ஷ ஸ்ரீ",
        "తెలుగు భాష ర్క క్ష కొ కై ర్‍క",
        "ಕನ್ನಡ ಭಾಷೆ ರ್ಕ ಕ್ಷ ಕೊ ಕೈ ರ್‍ಕ ರ‍್ಕ",
        "മലയാളം ഭാഷ ൻ ൽ ർ ക്ഷ കൊ കൈ ന്റ ൎക",
    ];

    // Text of the Khmer and Myanmar shapers: Coeng Ro and other subscripts, split and pre-base vowels, the
    // register shifters, kinzi, medial Ra, stacked consonants and a broken cluster in each.
    private static readonly string[] KhmerAndMyanmarTexts =
    [
        "ភាសាខ្មែរ កម្ពុជា ស្ត្រី ក្រុម ង្ក្រ កើ កោះ កៀ ប៊ី ស៊ុំ ្ក",
        "ព្រះរាជាណាចក្រ សួស្តី អ្នក ខ្ញុំ ញ្ញ ក្សត្រ",
        "မြန်မာဘာသာ မင်္ဂလာပါ ကြေး ကျွန်ုပ် သင်္ချိုင်း ပြော ခြေ ့",
        "ဗမာစာ နိုင်ငံ ဗုဒ္ဓ ကြွ မှ ကော် ၁၂၃ ေ",
    ];

    // Text of the Universal Shaping Engine: Sinhala, Tibetan stacks, Javanese with its pasangan and pre-base
    // vowels, Mongolian joining forms, Phags-pa, New Tai Lue, Buginese and Balinese, each with a broken cluster.
    private static readonly string[] UseTexts =
    [
        "සිංහල භාෂාව ශ්‍රී ලංකා ක්‍ෂ කෙ කො කෞ ්",
        "བོད་ཡིག་ བསྒྲུབས་ སྐྱེས་ ཧཱུྃ་ ཀྵ ྐ",
        "ꦧꦱꦗꦮ ꦲꦤꦕꦫꦏ ꦏ꧀ꦭꦺ ꦱꦼꦏꦂ ꦤꦺꦴ ꦼ",
        "ᠮᠣᠩᠭᠣᠯ ᠪᠢᠴᠢᠭ᠌ ᠨᠢᠭᠡ ᠬᠣᠶᠠᠷ",
        "ꡏꡡꡃ ꡎꡦꡞ ꡗꡡꡋ",
        "ᦑᦟᦹᧉ ᦺᦑ ᦵᦂᦲ",
        "ᨅᨔ ᨕᨘᨁᨗ ᨙᨀ",
        "ᬩᬲᬩᬮᬶ ᬓ᭄ᬭ ᬲ᭄ᬯᬲ᭄ᬢ᭄ᬬᬲ᭄ᬢᬸ",
    ];

    // Text of the Thai and Hangul shapers: Sara Am after tone marks, stacked marks that shift on fonts without
    // GSUB, Lao, precomposed syllables, conjoining jamo with and without a syllable in the font, old Hangul and
    // tone marks.
    private static readonly string[] ThaiAndHangulTexts =
    [
        "ภาษาไทย น้ำ ก่ำ ป่ ปั่น ญู ฐุ ฎุ ปิ่ นั้น ำ",
        "ພາສາລາວ ນ້ຳ ກ່ຳ ສະບາຍດີ",
        "한국어 훈민정음 각 갃 각 ᄒᆞᆫ 가〮 〯 기ᇰ 각 한ᆨ ꥠힰ",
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

        if (OperatingSystem.IsWindows())
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            foreach (string file in WindowsFonts)
            {
                string path = Path.Combine(folder, file);
                if (File.Exists(path))
                {
                    fonts.Add(new Font(file, File.ReadAllBytes(path)));
                }
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            var installed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string folder in LinuxFontFolders.Where(Directory.Exists))
            {
                foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    installed.TryAdd(Path.GetFileName(path), path);
                }
            }

            foreach (string file in LinuxFonts)
            {
                if (installed.TryGetValue(file, out string? path))
                {
                    fonts.Add(new Font(file, File.ReadAllBytes(path)));
                }
            }
        }

        return [.. fonts];
    }

    // A size to shape at: the scale, 0 for the face's units per em, and the pixels per em device tables are read at.
    private readonly record struct Size(int Scale, int Ppem);

    private static readonly Size[] Sizes = [new(0, 0), new(12 * 64, 12), new(37 * 64, 0)];

    /// <summary>The port's glyphs in the oracle's form.</summary>
    private static HarfBuzz.Glyph[] PortGlyphs(ShapingBuffer buffer)
    {
        var glyphs = new HarfBuzz.Glyph[buffer.Count];
        for (int i = 0; i < glyphs.Length; i++)
        {
            glyphs[i] = new HarfBuzz.Glyph(buffer.Glyph(i), (uint)buffer.Cluster(i), buffer.Flags(i),
                buffer.XAdvance(i), buffer.YAdvance(i), buffer.XOffset(i), buffer.YOffset(i));
        }

        return glyphs;
    }

    /// <summary>Shapes one text both ways and compares; the segment's properties are the port's guess.</summary>
    private static void CompareText(Differences differences, string input, ShapingFont port, ShapingBuffer buffer,
        HarfBuzz oracle, string text)
    {
        buffer.Clear();
        buffer.AddUtf16(text);
        buffer.BeginningOfText = true;
        buffer.EndOfText = true;
        buffer.GuessSegmentProperties();
        int direction = (int)buffer.Direction;
        uint script = buffer.Script;
        TextShaper.Shape(port, buffer);
        HarfBuzz.Glyph[] expected = oracle.Shape(text, direction, script, null, []);
        differences.Compare(input, PortGlyphs(buffer), expected);
    }

    /// <summary>
    /// Text of the scripts the default shaper takes, on every face of each font at each size: the same glyphs,
    /// clusters, flags and positions as HarfBuzz gives.
    /// </summary>
    [Test]
    public async Task DefaultScriptsShapeAsHarfBuzzDoes()
    {
        Oracle.Require();
        var differences = new Differences("default-shaper text, the port against HarfBuzz", shown: 40);
        var buffer = new ShapingBuffer();
        int faces = 0;
        foreach (Font font in AllFonts.Value)
        {
            int count = FontFile.CountFaces(font.Data);
            for (int index = 0; index < count; index++)
            {
                FontFace? face = FontFace.Open(font.Data, index, out _);
                if (face == null)
                {
                    continue;
                }

                faces++;
                var port = new ShapingFont(face);
                using var oracle = new HarfBuzz(font.Data, index);
                foreach (Size size in Sizes)
                {
                    int scale = size.Scale == 0 ? port.UnitsPerEm : size.Scale;
                    port.SetScale(scale, scale);
                    port.XPpem = size.Ppem;
                    port.YPpem = size.Ppem;
                    oracle.SetScale(scale);
                    oracle.SetPpem(size.Ppem);
                    for (int text = 0; text < DefaultTexts.Length; text++)
                    {
                        string input = $"{font.Name}#{index} at {scale}/{size.Ppem}, text {text}";
                        CompareText(differences, input, port, buffer, oracle, DefaultTexts[text]);
                    }
                }
            }
        }

        Console.WriteLine($"Default shaper: {faces} faces, {differences.Compared} runs");
        differences.AssertNone();
        await RequireFaces(faces, 10, "Latin, Greek, Cyrillic and CJK");
    }

    /// <summary>
    /// Arabic, Syriac and Hebrew text on every face with the script's letters, at each size: the joining forms,
    /// mark reordering and Hebrew compositions as HarfBuzz gives them.
    /// </summary>
    [Test]
    public async Task JoiningAndHebrewScriptsShapeAsHarfBuzzDoes()
    {
        int faces = CompareScriptTexts("Arabic and Hebrew", JoiningAndHebrewTexts, [0x0627, 0x05D0]);
        await RequireFaces(faces, 4, "Arabic and Hebrew");
    }

    /// <summary>
    /// Text of the nine Indic scripts on every face with their letters, at each size: syllables, reph, half and
    /// below forms, pre-base matras and dotted circles as HarfBuzz gives them.
    /// </summary>
    [Test]
    public async Task IndicScriptsShapeAsHarfBuzzDoes()
    {
        int faces = CompareScriptTexts("Indic", IndicTexts, [0x0915, 0x0995, 0x0B95, 0x0C15, 0x0D15]);
        await RequireFaces(faces, 1, "Indic");
    }

    /// <summary>
    /// Khmer and Myanmar text on every face with their letters, at each size: Coeng Ro, pre-base vowels, kinzi,
    /// medial Ra and dotted circles as HarfBuzz gives them.
    /// </summary>
    [Test]
    public async Task KhmerAndMyanmarShapeAsHarfBuzzDoes()
    {
        int faces = CompareScriptTexts("Khmer and Myanmar", KhmerAndMyanmarTexts, [0x1780, 0x1000]);
        await RequireFaces(faces, 1, "Khmer and Myanmar");
    }

    /// <summary>
    /// Thai, Lao and Hangul text on every face with their letters, at each size: Sara Am, the marks' private-use
    /// forms, jamo composed and decomposed and tone marks as HarfBuzz gives them.
    /// </summary>
    [Test]
    public async Task ThaiAndHangulShapeAsHarfBuzzDoes()
    {
        int faces = CompareScriptTexts("Thai and Hangul", ThaiAndHangulTexts, [0x0E01, 0x0E81, 0xAC00, 0x1100]);
        await RequireFaces(faces, 3, "Thai and Hangul");
    }

    /// <summary>
    /// Text of the scripts the Universal Shaping Engine shapes on every face with their letters, at each size:
    /// clusters, repha and pre-base vowels, joining forms and dotted circles as HarfBuzz gives them.
    /// </summary>
    [Test]
    public async Task UniversalShapingEngineScriptsShapeAsHarfBuzzDoes()
    {
        uint[] probes = [0x0D9A, 0x0F40, 0xA98F, 0x1820, 0xA840, 0x1980, 0x1A00, 0x1B13];
        int faces = CompareScriptTexts("Universal Shaping Engine", UseTexts, probes);
        await RequireFaces(faces, 3, "Universal Shaping Engine");
    }

    // More than this many faces were compared, or the comparison shows too little to count. Windows has them all; a
    // Linux machine may have fewer of a script's fonts installed, and is skipped saying so.
    private static async Task RequireFaces(int faces, int fewest, string scripts)
    {
        if (faces <= fewest && !OperatingSystem.IsWindows())
        {
            Skip.Test($"{faces} faces for {scripts} are installed here, too few to count: more than {fewest} needed");
        }

        await Assert.That(faces).IsGreaterThan(fewest);
    }

    // Each text on each face that has a glyph for one of the probe characters, at each size; returns the faces.
    private static int CompareScriptTexts(string what, string[] texts, uint[] probes)
    {
        Oracle.Require();
        var differences = new Differences($"{what} text, the port against HarfBuzz", shown: 40);
        var buffer = new ShapingBuffer();
        int faces = 0;
        foreach (Font font in AllFonts.Value)
        {
            int count = FontFile.CountFaces(font.Data);
            for (int index = 0; index < count; index++)
            {
                FontFace? face = FontFace.Open(font.Data, index, out _);
                if (face == null || !probes.Any(probe => face.GlyphIndex(probe) != 0))
                {
                    continue;
                }

                faces++;
                var port = new ShapingFont(face);
                using var oracle = new HarfBuzz(font.Data, index);
                foreach (Size size in Sizes)
                {
                    int scale = size.Scale == 0 ? port.UnitsPerEm : size.Scale;
                    port.SetScale(scale, scale);
                    port.XPpem = size.Ppem;
                    port.YPpem = size.Ppem;
                    oracle.SetScale(scale);
                    oracle.SetPpem(size.Ppem);
                    for (int text = 0; text < texts.Length; text++)
                    {
                        string input = $"{font.Name}#{index} at {scale}/{size.Ppem}, text {text}";
                        CompareText(differences, input, port, buffer, oracle, texts[text]);
                    }
                }
            }
        }

        Console.WriteLine($"{what}: {faces} faces, {differences.Compared} runs");
        differences.AssertNone();
        return faces;
    }

    /// <summary>
    /// The same text on variable fonts at points along each axis and at their named instances: feature variations,
    /// HVAR advances and varied GPOS values as HarfBuzz gives them.
    /// </summary>
    [Test]
    public async Task VariedFontsShapeAsHarfBuzzDoes()
    {
        Oracle.Require();
        var differences = new Differences("varied text, the port against HarfBuzz", shown: 40);
        var buffer = new ShapingBuffer();
        int points = 0;
        foreach (Font font in AllFonts.Value)
        {
            FontFace? face = FontFace.Open(font.Data, 0, out _);
            FontVariations? variations = face?.GetVariations(out _);
            if (face == null || variations == null)
            {
                continue;
            }

            var port = new ShapingFont(face);
            using var oracle = new HarfBuzz(font.Data, 0);
            uint[] tags = [.. variations.Axes.Select(axis => axis.Tag)];
            foreach (long[] point in AxisPoints(variations))
            {
                if (face.SetDesignCoordinates(point) != FontError.None)
                {
                    continue;
                }

                points++;
                float[] values = [.. point.Select(value => value / 65536f)];
                oracle.SetVariations(tags, values);
                int scale = 16 * 64;
                port.SetScale(scale, scale);
                oracle.SetScale(scale);
                string where = string.Join(",", values);
                for (int text = 0; text < DefaultTexts.Length; text++)
                {
                    string input = $"{font.Name} at ({where}), text {text}";
                    CompareText(differences, input, port, buffer, oracle, DefaultTexts[text]);
                }
            }
        }

        Console.WriteLine($"Varied: {points} points, {differences.Compared} runs");
        differences.AssertNone();
        await Assert.That(points).IsGreaterThan(5);
    }

    /// <summary>
    /// HarfBuzz's own shaping tests (test/shape/data/in-house) whose script the port shapes as HarfBuzz would, on
    /// their fonts, with their direction, script, features and variations: the port against HarfBuzz, not against
    /// the recorded results, which were made with other options. Vertical text, languages and the options of
    /// hb-shape the port has no counterpart for are left out.
    /// </summary>
    [Test]
    public async Task HarfBuzzTestCasesShapeAsHarfBuzzDoes()
    {
        Oracle.Require();
        string? folder = InHouseFolder();
        if (folder is null)
        {
            Console.WriteLine("HarfBuzz's source is not beside native/out; its test cases are skipped.");
            return;
        }

        var differences = new Differences("HarfBuzz's test cases, the port against HarfBuzz", shown: 40);

        // HarfBust's GSUB has offsets that overlap others and lead past the table: HarfBuzz's sanitizer zeroes them
        // in place, which changes the overlapping ones too; the port reads what is past the table as 0 and leaves
        // the rest.
        string[] files = [.. Directory.GetFiles(Path.Combine(folder, "tests"), "*.tests")
            .Where(file => Path.GetFileName(file) != "harfbust.tests")];
        int skipped = CompareFiles(differences, Path.Combine(folder, "tests"), files);
        Console.WriteLine($"HarfBuzz's tests: {differences.Compared} compared, {skipped} left out");
        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(100);
    }

    /// <summary>
    /// The text-rendering tests of AAT's tables (test/shape/data/text-rendering-tests: MORX, KERX and TRAK) on
    /// their fonts, the port against HarfBuzz.
    /// </summary>
    [Test]
    public async Task AatTextRenderingTestsShapeAsHarfBuzzDoes()
    {
        Oracle.Require();
        string? inHouse = InHouseFolder();
        if (inHouse is null)
        {
            Console.WriteLine("HarfBuzz's source is not beside native/out; its test cases are skipped.");
            return;
        }

        string folder = Path.Combine(Path.GetDirectoryName(inHouse)!, "text-rendering-tests", "tests");
        var differences = new Differences("AAT's text-rendering tests, the port against HarfBuzz", shown: 40);
        string[] prefixes = ["MORX", "KERX", "TRAK"];
        string[] files = [.. Directory.GetFiles(folder, "*.tests").Where(file =>
            prefixes.Any(prefix => Path.GetFileName(file).StartsWith(prefix, StringComparison.Ordinal)))];
        int skipped = CompareFiles(differences, folder, files);
        Console.WriteLine($"AAT's text-rendering tests: {differences.Compared} compared, {skipped} left out");
        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(100);
    }

    // Each test case of the files shaped both ways; gives how many were left out.
    private static int CompareFiles(Differences differences, string folder, string[] files)
    {
        var buffer = new ShapingBuffer();
        int skipped = 0;
        Array.Sort(files, StringComparer.Ordinal);
        foreach (string file in files)
        {
            string[] lines = File.ReadAllLines(file);
            for (int line = 0; line < lines.Length; line++)
            {
                string input = $"{Path.GetFileName(file)}:{line + 1}";
                TestCase? test = TestCase.Parse(lines[line], folder);
                if (test is null || !File.Exists(test.FontPath))
                {
                    skipped += test is null ? 0 : 1;
                    continue;
                }

                if (!CompareCase(differences, input, buffer, test))
                {
                    skipped++;
                }
            }
        }

        return skipped;
    }

    // Shapes one test case both ways; false where the port's shaper for its script is not written yet.
    private static bool CompareCase(Differences differences, string input, ShapingBuffer buffer, TestCase test)
    {
        byte[] data = File.ReadAllBytes(test.FontPath);
        FontFace? face = FontFace.Open(data, test.FaceIndex, out _);
        if (face == null)
        {
            return false;
        }

        using var oracle = new HarfBuzz(data, test.FaceIndex);
        oracle.SetPointSize(test.PointSize);
        if (test.Variations.Length > 0)
        {
            FontVariations? variations = face.GetVariations(out _);
            if (variations == null)
            {
                return false;
            }

            long[] point = [.. variations.Axes.Select(axis => axis.Default)];
            for (int axis = 0; axis < point.Length; axis++)
            {
                foreach ((uint tag, float value) in test.Variations)
                {
                    if (variations.Axes[axis].Tag == tag)
                    {
                        long design = (long)Math.Round(value * 65536.0);
                        point[axis] = Math.Clamp(design, variations.Axes[axis].Minimum, variations.Axes[axis].Maximum);
                    }
                }
            }

            face.SetDesignCoordinates(point);
            oracle.SetVariations([.. test.Variations.Select(pair => pair.Tag)],
                [.. test.Variations.Select(pair => pair.Value)]);
        }

        var port = new ShapingFont(face) { PointSize = test.PointSize };
        FontFeature[] features = [.. test.Features.Select(feature =>
            new FontFeature(feature.Tag, feature.Value, feature.Start, feature.End))];
        foreach (int scale in (int[])[port.UnitsPerEm, 37 * 64])
        {
            port.SetScale(scale, scale);
            oracle.SetScale(scale);
            buffer.Clear();
            buffer.AddUtf16(test.Text);
            buffer.BeginningOfText = true;
            buffer.EndOfText = true;
            buffer.Direction = test.Direction;
            buffer.Script = test.Script;
            buffer.GuessSegmentProperties();
            TextShaper.Shape(port, buffer, features);
            var key = new ShapePlanKey(buffer.Direction, buffer.Script, buffer.Language, port.SubstitutionVariations,
                port.PositioningVariations);
            ShapePlan plan = port.Plan(key, features);
            if (plan.WantedShaper != plan.Shaper.Kind || !ShapingBuffer.IsHorizontal(buffer.Direction))
            {
                return false;
            }

            HarfBuzz.Glyph[] expected = oracle.Shape(test.Text, (int)buffer.Direction, buffer.Script, null,
                test.Features);
            differences.Compare($"{input} at {scale}", PortGlyphs(buffer), expected);
        }

        return true;
    }

    // HarfBuzz's in-house tests, in the source beside the native libraries native/out links to.
    private static string? InHouseFolder()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CushtyUI.slnx")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            return null;
        }

        var native = new DirectoryInfo(Path.Combine(directory.FullName, "native"));
        var output = new DirectoryInfo(Path.Combine(native.FullName, "out"));
        string nativeFolder = output.LinkTarget is { } target
            ? Path.GetDirectoryName(Path.GetFullPath(target, native.FullName))!
            : native.FullName;
        string folder = Path.Combine(nativeFolder, "src", "harfbuzz", "test", "shape", "data", "in-house");
        return Directory.Exists(folder) ? folder : null;
    }

    // One line of a .tests file: font;options;code points;expected.
    private sealed record TestCase(string FontPath, int FaceIndex, string Text, ShapingDirection Direction,
        uint Script, (uint Tag, uint Value, uint Start, uint End)[] Features, (uint Tag, float Value)[] Variations,
        float PointSize)
    {
        public static TestCase? Parse(string line, string folder)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                return null;
            }

            string[] fields = line.Split(';');
            if (fields.Length < 3)
            {
                return null;
            }

            int faceIndex = 0;
            var direction = ShapingDirection.Invalid;
            uint script = 0;
            var features = new List<(uint, uint, uint, uint)>();
            var variations = new List<(uint, float)>();
            float pointSize = 0;
            bool removeIgnorables = false;
            foreach (string option in fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string name = option.Split('=')[0];
                string value = option.Length > name.Length ? option[(name.Length + 1)..] : "";
                switch (name)
                {
                    case "--font-funcs" when value == "ot":
                    case "--no-glyph-names":
                    case "--no-positions":
                    case "--no-clusters":
                    case "--show-flags":
                    case "--ned":
                    case "--font-size":
                        break;
                    case "--remove-default-ignorables":
                        removeIgnorables = true;
                        break;
                    case "--font-ptem" when value.Length > 0:
                        pointSize = float.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case "--face-index":
                        faceIndex = int.Parse(value, CultureInfo.InvariantCulture);
                        break;
                    case "--direction" when value is "l" or "ltr":
                        direction = ShapingDirection.LeftToRight;
                        break;
                    case "--direction" when value is "r" or "rtl":
                        direction = ShapingDirection.RightToLeft;
                        break;
                    case "--script":
                        script = Tag(char.ToUpperInvariant(value[0]) + value[1..].ToLowerInvariant());
                        break;
                    case "--features":
                        foreach (string feature in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                        {
                            features.Add(ParseFeature(feature));
                        }

                        break;
                    case "--variations":
                        foreach (string variation in value.Split(','))
                        {
                            string[] parts = variation.Split('=');
                            variations.Add((Tag(parts[0]), float.Parse(parts[1], CultureInfo.InvariantCulture)));
                        }

                        break;
                    default:
                        return null;
                }
            }

            var text = new StringBuilder();
            foreach (string code in fields[2].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string hex = code.StartsWith("U+", StringComparison.Ordinal) ? code[2..] : code;
                int codePoint = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

                // The port has no flag to remove default ignorables, so only text with none is compared.
                if (removeIgnorables && IsDefaultIgnorable(codePoint))
                {
                    return null;
                }

                text.Append(char.ConvertFromUtf32(codePoint));
            }

            string font = Path.GetFullPath(Path.Combine(folder, fields[0]));
            return new TestCase(font, faceIndex, text.ToString(), direction, script, [.. features], [.. variations],
                pointSize);
        }

        // Unicode's Default_Ignorable_Code_Point.
        private static bool IsDefaultIgnorable(int codePoint)
        {
            return codePoint is 0xAD or 0x34F or 0x61C or (>= 0x115F and <= 0x1160) or (>= 0x17B4 and <= 0x17B5) or
                (>= 0x180B and <= 0x180F) or (>= 0x200B and <= 0x200F) or (>= 0x202A and <= 0x202E) or
                (>= 0x2060 and <= 0x206F) or 0x3164 or (>= 0xFE00 and <= 0xFE0F) or 0xFEFF or 0xFFA0 or
                (>= 0xFFF0 and <= 0xFFF8) or (>= 0x1BCA0 and <= 0x1BCA3) or (>= 0x1D173 and <= 0x1D17A) or
                (>= 0xE0000 and <= 0xE0FFF);
        }

        // hb_feature_from_string's common forms: [+-]tag[[start[:end]]][=value].
        private static (uint, uint, uint, uint) ParseFeature(string text)
        {
            uint value = 1;
            if (text[0] is '+' or '-')
            {
                value = text[0] == '+' ? 1u : 0u;
                text = text[1..];
            }

            int equals = text.IndexOf('=');
            if (equals >= 0)
            {
                value = uint.Parse(text[(equals + 1)..], CultureInfo.InvariantCulture);
                text = text[..equals];
            }

            uint start = 0;
            uint end = uint.MaxValue;
            int bracket = text.IndexOf('[');
            if (bracket >= 0)
            {
                string[] range = text[(bracket + 1)..text.IndexOf(']')].Split(':');
                start = range[0].Length == 0 ? 0 : uint.Parse(range[0], CultureInfo.InvariantCulture);
                if (range.Length == 1)
                {
                    end = start + 1;
                }
                else if (range[1].Length > 0)
                {
                    end = uint.Parse(range[1], CultureInfo.InvariantCulture);
                }

                text = text[..bracket];
            }

            return (Tag(text), value, start, end);
        }

        private static uint Tag(string text)
        {
            uint tag = 0;
            for (int i = 0; i < 4; i++)
            {
                tag = (tag << 8) | (i < text.Length ? text[i] : ' ');
            }

            return tag;
        }
    }

    // Each axis at its least, default and most with the others at default, then the named instances.
    private static List<long[]> AxisPoints(FontVariations variations)
    {
        IReadOnlyList<FontVariationAxis> axes = variations.Axes;
        long[] defaults = [.. axes.Select(axis => axis.Default)];
        var points = new List<long[]>();
        for (int axis = 0; axis < axes.Count; axis++)
        {
            foreach (long value in (long[])[axes[axis].Minimum, axes[axis].Maximum,
                (axes[axis].Minimum + axes[axis].Default) / 2])
            {
                long[] point = (long[])defaults.Clone();
                point[axis] = value;
                points.Add(point);
            }
        }

        foreach (FontNamedInstance instance in variations.NamedInstances)
        {
            points.Add([.. instance.Coordinates]);
        }

        points.Add(defaults);
        return points;
    }
}
