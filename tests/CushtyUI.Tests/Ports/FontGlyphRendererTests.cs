using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// What the app draws text with, the port's glyph renderer, against what it drew with before, FreeType: a size set
/// by FT_Set_Char_Size, a pen offset and a slant by FT_Set_Transform, and FT_Load_Glyph light-hinting the glyph and
/// FT_Render_Glyph rendering it. The faces the app uses where they are installed, upright, moved by part of a pixel
/// and leaned as an oblique face, at sizes between pixels too.
/// </summary>
public class FontGlyphRendererTests
{
    private static readonly float[] Sizes = [8, 11, 12.5f, 13, 14.67f, 16, 18, 24, 31.5f, 48];

    // The oblique slant the app gives a face with no italic, 16.16.
    private const long ObliqueSlant = 0x3333;

    // A face's glyphs are sampled: these characters' and every so many after, about this many in all.
    private const int GlyphsPerFace = 300;
    private const string Characters = " AaBbgjQWy@&%0123456789.,;:'\"!?()[]{}/\\-–—fiüéñßøÆ€£¥©";

    private static readonly string[] Faces = OperatingSystem.IsWindows()
        ?
        [
            @"C:\Windows\Fonts\segoeui.ttf",
            @"C:\Windows\Fonts\seguisb.ttf",
            @"C:\Windows\Fonts\segoeuii.ttf",
            @"C:\Windows\Fonts\consola.ttf",
            @"C:\Windows\Fonts\arial.ttf",
            @"C:\Windows\Fonts\tahoma.ttf",
            @"C:\Windows\Fonts\seguisym.ttf",
            @"C:\Windows\Fonts\msyh.ttc",
            @"C:\Windows\Fonts\YuGothM.ttc",
            @"C:\Windows\Fonts\malgun.ttf",
            @"C:\Windows\Fonts\Nirmala.ttc",
        ]
        :
        [
            "/usr/share/fonts/google-noto/NotoSans-Regular.ttf",
            "/usr/share/fonts/google-noto/NotoSans-SemiBold.ttf",
            "/usr/share/fonts/google-noto/NotoSans-Italic.ttf",
            "/usr/share/fonts/google-noto/NotoSansMono-Regular.ttf",
            "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/google-noto-sans-cjk-vf-fonts/NotoSansCJK-VF.ttc",
            "/usr/share/fonts/google-noto-cjk/NotoSansCJK-Regular.ttc",
        ];

    /// <summary>
    /// The app's faces, and the first CFF face installed, rendered by the port as FreeType rendered them: the same
    /// errors, the same bitmap boxes and the same coverage, at ten sizes, upright and moved and leaned.
    /// </summary>
    [Test]
    public async Task TheAppsFacesRenderAsFreeTypeRenderedThem()
    {
        Oracle.Require();
        List<string> paths = [.. Faces.Where(File.Exists)];
        if (FontTableTests.InstalledCffFonts().FirstOrDefault() is { } cff)
        {
            paths.Add(cff);
        }

        if (paths.Count == 0)
        {
            Skip.Test("none of the app's faces is installed");
        }

        var differences = new Differences("glyphs rendered, the port against FreeType", shown: 30);
        var rasterizer = new OutlineRasterizer();
        foreach (string path in paths)
        {
            byte[] data = File.ReadAllBytes(path);
            using Oracle.FreeType.Face? oracle = Oracle.FreeType.Open(data, 0);
            FontFace? face = FontFace.Open(data, 0, out FontError error);
            if (oracle is null || face is null)
            {
                differences.Compare($"{Path.GetFileName(path)} opened ({error})", false, true);
                continue;
            }

            var renderer = new FontGlyphRenderer(face);
            foreach (uint glyph in Sample(face))
            {
                foreach (float size in Sizes)
                {
                    string at = $"{Path.GetFileName(path)} glyph {glyph} at {size} px";
                    Compare(differences, at + " upright", oracle, renderer, rasterizer, glyph, size, 0, 0);
                    Compare(differences, at + " moved 0.5", oracle, renderer, rasterizer, glyph, size, 0, 0.5f);
                    string oblique = at + " oblique";
                    Compare(differences, oblique, oracle, renderer, rasterizer, glyph, size, ObliqueSlant, 0.25f);
                }
            }
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(0);
    }

    /// <summary>
    /// Every glyph of the app's TrueType faces says its contours overlap where FreeType's load says so
    /// (FT_OUTLINE_OVERLAP), which renders it in four times the detail.
    /// </summary>
    [Test]
    public async Task TheOverlapFlagIsFreeTypes()
    {
        Oracle.Require();
        List<string> paths = [.. Faces.Where(File.Exists)];
        if (paths.Count == 0)
        {
            Skip.Test("none of the app's faces is installed");
        }

        const int NoScale = 1;
        var differences = new Differences("overlap flags, the port against FreeType", shown: 20);
        var outline = new FontGlyphOutline();
        int overlapping = 0;
        foreach (string path in paths)
        {
            byte[] data = File.ReadAllBytes(path);
            using Oracle.FreeType.Face? oracle = Oracle.FreeType.Open(data, 0);
            FontFace? face = FontFace.Open(data, 0, out _);
            if (oracle is null || face is null || face.OutlineFormat != FontOutlineFormat.TrueType)
            {
                continue;
            }

            for (uint glyph = 0; glyph < face.GlyphCount; glyph++)
            {
                if (oracle.Load(glyph, NoScale) != 0 || face.LoadGlyph(glyph, outline) != FontError.None)
                {
                    continue;
                }

                bool expected = (oracle.CopyOutline().Flags & Oracle.FreeType.OutlineOverlap) != 0;
                overlapping += expected ? 1 : 0;
                differences.Compare($"{Path.GetFileName(path)} glyph {glyph}", outline.Overlap, expected);
            }
        }

        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(0);
        Console.WriteLine($"{overlapping} of {differences.Compared} glyphs overlap");
    }

    private static void Compare(
        Differences differences,
        string at,
        Oracle.FreeType.Face oracle,
        FontGlyphRenderer renderer,
        OutlineRasterizer rasterizer,
        uint glyph,
        float size,
        long slant,
        float offsetX)
    {
        oracle.SetPixelSize(size);
        oracle.SetTransform(0x10000, slant, 0, 0x10000, (long)MathF.Round(offsetX * 64), 0);
        int error = oracle.Load(glyph, Oracle.FreeType.LoadTargetLight);
        bool rendered = renderer.TryRender(glyph, size, slant, offsetX, rasterizer, out GlyphBitmap bitmap);
        if (error != 0 || !oracle.HasOutline)
        {
            differences.Compare($"{at} loaded (FreeType 0x{error:X2})", rendered, error == 0);
            return;
        }

        Oracle.FreeType.Rendering expected = oracle.Render();
        if (!rendered || expected.Error != 0)
        {
            differences.Compare($"{at} rendered", rendered, expected.Error == 0);
            return;
        }

        var box = (bitmap.Left, bitmap.Top, bitmap.Width, bitmap.Rows);
        if (box != (expected.Left, expected.Top, expected.Width, expected.Rows))
        {
            differences.Compare($"{at} box", box, (expected.Left, expected.Top, expected.Width, expected.Rows));
            return;
        }

        differences.Compare(at, bitmap.Pixels, expected.Pixels);
    }

    private static IEnumerable<uint> Sample(FontFace face)
    {
        var glyphs = new SortedSet<uint>();
        foreach (char character in Characters)
        {
            glyphs.Add(face.GlyphIndex(character));
        }

        int step = Math.Max(1, face.GlyphCount / GlyphsPerFace);
        for (int glyph = 0; glyph < face.GlyphCount; glyph += step)
        {
            glyphs.Add((uint)glyph);
        }

        return glyphs;
    }
}
