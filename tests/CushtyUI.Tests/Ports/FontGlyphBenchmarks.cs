using System.Diagnostics;
using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

/// <summary>
/// Measures filling a glyph cache for a page of text, the face opened and each of its glyphs rendered once at the
/// app's text sizes, in C# against FreeType doing the same, as the rasterizer asks for them.
/// </summary>
public class FontGlyphBenchmarks
{
    private const string Page =
        "The quick brown fox jumps over the lazy dog, then runs back across the field to where it started. " +
        "PACK MY BOX WITH FIVE DOZEN LIQUOR JUGS! 0123456789 (€12.50, 42%) — “quoted” ‘text’ & more: a/b; c? " +
        "Grüße aus Köln, ça va très bien, ¿qué tal? Ελληνικά κείμενα, кириллица и прочее.";

    private static readonly float[] Sizes = [12, 14.67f, 18, 24];

    [Test]
    public async Task MeasureAPageOfGlyphsAgainstFreeType()
    {
        Oracle.Require();
        string[] faces = OperatingSystem.IsWindows()
            ? [@"C:\Windows\Fonts\segoeui.ttf", @"C:\Windows\Fonts\consola.ttf"]
            :
            [
                "/usr/share/fonts/google-noto-vf/NotoSans[wght].ttf",
                "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf",
            ];
        if (FontTableTests.InstalledCffFonts().FirstOrDefault() is { } cff)
        {
            faces = [.. faces, cff];
        }

        Console.WriteLine($"{"Face",-24} {"What",-8} {"Glyphs",7} {"C# us",9} {"FreeType us",12} {"Ratio",7}");
        var rasterizer = new OutlineRasterizer();
        int measured = 0;
        foreach (string path in faces.Where(File.Exists))
        {
            byte[] data = File.ReadAllBytes(path);
            uint[] glyphs = GlyphsOfThePage(data);
            string name = Path.GetFileName(path);
            int renders = glyphs.Length * Sizes.Length;
            Report(name, "opened", renders,
                MedianMicroseconds(() => FontFace.Open(data, 0, out _)),
                MedianMicroseconds(() => Oracle.FreeType.Open(data, 0)!.Dispose()));
            Report(name, "filled", renders,
                MedianMicroseconds(() => FillWithThePort(OpenThePort(data), glyphs, rasterizer)),
                MedianMicroseconds(() => FillWithFreeType(data, glyphs)));
            var renderer = OpenThePort(data);
            using Oracle.FreeType.Face open = Oracle.FreeType.Open(data, 0)!;
            Report(name, "again", renders,
                MedianMicroseconds(() => FillWithThePort(renderer, glyphs, rasterizer)),
                MedianMicroseconds(() => Fill(open, glyphs)));
            measured++;
        }

        if (measured == 0)
        {
            Skip.Test("none of the faces is installed");
        }

        await Assert.That(measured).IsGreaterThan(0);
    }

    /// <summary>
    /// The same page rendered by the font's instructions against light hinting, at whole sizes as the instructions
    /// are run at: a new renderer filled, one filled again (each size's control program run again), and one size
    /// filled again (the glyph programs alone).
    /// </summary>
    [Test]
    public async Task MeasureInstructionsAgainstLightHinting()
    {
        string[] faces = OperatingSystem.IsWindows()
            ?
            [
                @"C:\Windows\Fonts\segoeui.ttf", @"C:\Windows\Fonts\arial.ttf", @"C:\Windows\Fonts\consola.ttf",
                @"C:\Windows\Fonts\calibri.ttf", @"C:\Windows\Fonts\times.ttf",
            ]
            : [Path.Combine(AppContext.BaseDirectory, "Fonts", "NotoSans-Regular.ttf")];
        float[] sizes = [9, 11, 13, 14, 16, 20];
        Console.WriteLine($"{"Face",-14} {"What",-8} {"Glyphs",7} {"Light us",9} {"Instructions us",16} {"Ratio",7}");
        var rasterizer = new OutlineRasterizer();
        int measured = 0;
        foreach (string path in faces.Where(File.Exists))
        {
            byte[] data = File.ReadAllBytes(path);
            uint[] glyphs = GlyphsOfThePage(data);
            string name = Path.GetFileName(path);
            FontFace face = FontFace.Open(data, 0, out _)!;
            int renders = glyphs.Length * sizes.Length;
            Compare(name, "filled", renders, hinting => Fill(new FontGlyphRenderer(face, hinting), sizes));
            var light = new FontGlyphRenderer(face, GlyphHinting.Light);
            var instructions = new FontGlyphRenderer(face, GlyphHinting.Instructions);
            FontGlyphRenderer Warm(GlyphHinting hinting) => hinting == GlyphHinting.Light ? light : instructions;
            Compare(name, "again", renders, hinting => Fill(Warm(hinting), sizes));
            Compare(name, "one size", glyphs.Length, hinting => Fill(Warm(hinting), [13]));
            measured++;

            void Fill(FontGlyphRenderer renderer, float[] each)
            {
                foreach (float size in each)
                {
                    foreach (uint glyph in glyphs)
                    {
                        renderer.TryRender(glyph, size, 0, 0, rasterizer, out _);
                    }
                }
            }
        }

        if (measured == 0)
        {
            Skip.Test("none of the faces is installed");
        }

        await Assert.That(measured).IsGreaterThan(0);

        static void Compare(string name, string what, int renders, Action<GlyphHinting> fill)
        {
            double light = MedianMicroseconds(() => fill(GlyphHinting.Light));
            double instructions = MedianMicroseconds(() => fill(GlyphHinting.Instructions));
            Console.WriteLine(
                $"{name,-14} {what,-8} {renders,7} {light,9:F0} {instructions,16:F0} {instructions / light,6:F2}x");
        }
    }

    private static uint[] GlyphsOfThePage(byte[] data)
    {
        FontFace face = FontFace.Open(data, 0, out _) ?? throw new InvalidDataException("the face didn't open");
        var glyphs = new SortedSet<uint>();
        foreach (System.Text.Rune rune in Page.EnumerateRunes())
        {
            uint glyph = face.GlyphIndex((uint)rune.Value);
            if (glyph != 0)
            {
                glyphs.Add(glyph);
            }
        }

        return [.. glyphs];
    }

    private static void Report(string name, string what, int renders, double port, double native)
    {
        Console.WriteLine($"{name,-24} {what,-8} {renders,7} {port,9:F0} {native,12:F0} {port / native,6:F2}x");
    }

    private static FontGlyphRenderer OpenThePort(byte[] data) => new(FontFace.Open(data, 0, out _)!);

    private static void FillWithThePort(FontGlyphRenderer renderer, uint[] glyphs, OutlineRasterizer rasterizer)
    {
        foreach (float size in Sizes)
        {
            foreach (uint glyph in glyphs)
            {
                renderer.TryRender(glyph, size, 0, 0, rasterizer, out _);
            }
        }
    }

    private static void FillWithFreeType(byte[] data, uint[] glyphs)
    {
        using Oracle.FreeType.Face face = Oracle.FreeType.Open(data, 0)!;
        Fill(face, glyphs);
    }

    private static void Fill(Oracle.FreeType.Face face, uint[] glyphs)
    {
        foreach (float size in Sizes)
        {
            face.SetPixelSize(size);
            foreach (uint glyph in glyphs)
            {
                face.SetTransform(0x10000, 0, 0, 0x10000, 0, 0);
                if (face.Load(glyph, Oracle.FreeType.LoadTargetLight) == 0 && face.HasOutline)
                {
                    face.Render();
                }
            }
        }
    }

    private static double MedianMicroseconds(Action action)
    {
        for (int warm = 0; warm < 3; warm++)
        {
            action();
        }

        const int Samples = 9;
        double[] times = new double[Samples];
        for (int sample = 0; sample < Samples; sample++)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            times[sample] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        }

        Array.Sort(times);
        return times[Samples / 2];
    }
}
