// Compares the C# auto-hinter given the C# font port's CFF outlines, of cubic curves, with FreeType 2.14.3
// auto-hinting the same faces (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

public partial class AutoHinterTests
{
    private static readonly int[] CffSizes = [9, 12, 16, 24, 48];

    // Faces of more glyphs than this, CJK ones, are left to the CFF hinter's tests: auto-hinting them takes minutes.
    private const int MostCffGlyphs = 10_000;

    /// <summary>
    /// The first face of each installed CFF and CFF2 font, its outlines of cubic curves read by the port and
    /// auto-hinted by it, against FreeType auto-hinting them (FT_LOAD_FORCE_AUTOHINT, which a CFF face needs to
    /// reach the auto-hinter in light mode).
    /// </summary>
    [Test]
    public async Task EveryInstalledCffFontIsAutoHintedAsFreeTypeAutoHintsIt()
    {
        Oracle.Require();
        List<string> fonts = FontTableTests.InstalledCffFonts();
        if (fonts.Count == 0)
        {
            Skip.Test("no OTTO font installed");
        }

        var differences = new Differences("CFF fonts auto-hinted, the port against FreeType", shown: 40);
        var loaded = new Dictionary<WritingSystem, int>();
        int faces = 0;
        foreach (string path in fonts)
        {
            byte[] data = File.ReadAllBytes(path);
            using Oracle.FreeTypeFace? oracle = Oracle.FreeTypeFace.Open(data);
            FontFace? port = FontFace.Open(data, 0, out _);
            if (oracle is null || port is null || oracle.GlyphCount > MostCffGlyphs)
            {
                continue;
            }

            faces++;
            var source = new PortHintingFont(port, oracle);
            string name = Path.GetFileNameWithoutExtension(path);
            Dictionary<WritingSystem, int> counts = CompareFace(oracle, source, name, CffSizes, differences, Ported);
            foreach ((WritingSystem system, int count) in counts)
            {
                loaded[system] = loaded.GetValueOrDefault(system) + count;
            }
        }

        Console.WriteLine(
            $"CFF auto-hinting: {faces} faces, {differences.Compared} hinted loadings, {differences.Count} differ; "
            + Describe(loaded));
        differences.AssertNone();
        await Assert.That(differences.Compared).IsGreaterThan(100);
    }
}
