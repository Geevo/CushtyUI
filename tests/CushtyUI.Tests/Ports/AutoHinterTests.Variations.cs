// Compares the C# auto-hinter given the C# font port's outlines of a variable font away from its default with
// FreeType 2.14.3 hinting the same instance (FreeType License; David Turner, Robert Wilhelm and Werner Lemberg).

using CushtyUI.Text.Fonts;

namespace CushtyUI.Tests.Ports;

public partial class AutoHinterTests
{
    private static readonly string[] HintedVariableFonts = ["SegUIVar.ttf", "bahnschrift.ttf"];

    /// <summary>
    /// A Windows variable font set to its last named instance and to a point between its default and its
    /// maxima: the port's outlines, hinted by the port, against FreeType's hinting of the same instance. The
    /// port's unscaled outlines and advances are first compared with FreeType's, so a difference after is the
    /// hinter's.
    /// </summary>
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    public async Task AVariableFontAwayFromItsDefaultIsHintedAsFreeTypeHintsIt(int font)
    {
        Oracle.Require();
        string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string path = Path.Combine(fonts, HintedVariableFonts[font]);
        if (!File.Exists(path))
        {
            Skip.Test($"{path} isn't installed");
        }

        byte[] data = File.ReadAllBytes(path);
        FontFace port = FontFace.Open(data, 0, out _)!;
        FontVariations variations = port.GetVariations(out _)!;
        long[] between = new long[variations.Axes.Count];
        for (int axis = 0; axis < between.Length; axis++)
        {
            FontVariationAxis range = variations.Axes[axis];
            between[axis] = range.Default + ((range.Maximum - range.Default) * 2 / 3);
        }

        long[] named = [.. variations.NamedInstances[^1].Coordinates];
        string name = Path.GetFileNameWithoutExtension(path);
        foreach (long[] point in (long[][])[named, between])
        {
            using Oracle.FreeTypeFace oracle = Oracle.FreeTypeFace.Open(data)!;
            await Assert.That(oracle.SetDesignCoordinates(point)).IsEqualTo(0);
            await Assert.That(port.SetDesignCoordinates(point)).IsEqualTo(FontError.None);
            string at = $"{name} at ({string.Join(", ", point.Select(value => value / 65536.0))})";
            var source = new PortHintingFont(port, oracle);
            var unscaled = new Differences($"{at} unscaled");
            CompareUnscaled(source, oracle, unscaled);
            unscaled.AssertNone();

            var differences = new Differences(at);
            Dictionary<WritingSystem, int> loaded = CompareFace(oracle, source, at, Sizes, differences, Ported);
            Console.WriteLine(
                $"{at}: {unscaled.Compared} unscaled, {differences.Compared} hinted loadings, "
                + $"{differences.Count} differ; {Describe(loaded)}");
            differences.AssertNone();
            await Assert.That(differences.Compared).IsGreaterThan(1000);
        }
    }

    /// <summary>Each glyph's unscaled outline, metrics and advance, the port's against FreeType's.</summary>
    private static void CompareUnscaled(IHintingFont port, Oracle.FreeTypeFace oracle, Differences differences)
    {
        var portOutline = new GlyphOutline();
        var oracleOutline = new GlyphOutline();
        differences.Compare("glyph count", port.GlyphCount, oracle.GlyphCount);
        for (uint glyph = 0; glyph < oracle.GlyphCount; glyph++)
        {
            bool loaded = port.LoadUnscaled(glyph, portOutline);
            bool oracleLoaded = oracle.LoadUnscaled(glyph, oracleOutline);
            bool advanced = port.TryGetAdvance(glyph, out long advance);
            bool oracleAdvanced = oracle.TryGetAdvance(glyph, out long oracleAdvance);
            var input = new HintedGlyph("unscaled", 0, glyph, WritingSystem.Dummy);
            if (loaded != oracleLoaded || advanced != oracleAdvanced || advance != oracleAdvance)
            {
                differences.Compare(input, (loaded, advanced, advance), (oracleLoaded, oracleAdvanced, oracleAdvance));
                continue;
            }

            if (loaded)
            {
                CompareOutlines(input, portOutline, oracleOutline, differences);
            }
        }

        for (uint character = 0; character < 0x30000; character++)
        {
            differences.Compare($"character {character:X}", port.GlyphOf(character), oracle.GlyphOf(character));
        }
    }

    /// <summary>
    /// The port's face as the auto-hinter reads a font: its character map, and each glyph's outline and
    /// horizontal metrics in font units from the port. The port doesn't read vertical metrics, which FreeType
    /// makes from OS/2 when a font has no vmtx and which MVAR varies, so those few come from FreeType's load of
    /// the glyph.
    /// </summary>
    private sealed class PortHintingFont(FontFace face, Oracle.FreeTypeFace vertical) : IHintingFont
    {
        private readonly FontGlyphOutline _outline = new();
        private readonly GlyphOutline _vertical = new();

        public int UnitsPerEm => face.UnitsPerEm;

        public int GlyphCount => face.GlyphCount;

        public bool HasUnicodeMap =>
            face.SelectedCharacterMap >= 0
            && face.CharacterMaps[face.SelectedCharacterMap].Kind == FontEncoding.Unicode;

        public uint GlyphOf(uint character) => HasUnicodeMap ? face.GlyphIndex(character) : 0;

        public uint NextCharacter(uint character, out uint glyph)
        {
            glyph = 0;
            return HasUnicodeMap ? face.NextCharacter(character, out glyph) : 0;
        }

        public bool LoadUnscaled(uint glyph, GlyphOutline into)
        {
            if (face.LoadGlyph(glyph, _outline) != FontError.None || !vertical.LoadUnscaled(glyph, _vertical))
            {
                return false;
            }

            into.Resize(_outline.Points, _outline.Contours);
            _outline.X.CopyTo(into.X);
            _outline.Y.CopyTo(into.Y);
            _outline.Tags.CopyTo(into.Tags);
            for (int contour = 0; contour < _outline.Contours; contour++)
            {
                into.ContourEnds[contour] = _outline.ContourEnds[contour];
            }

            into.Metrics = _vertical.Metrics with
            {
                Width = _outline.Width,
                Height = _outline.Height,
                HoriBearingX = _outline.BearingX,
                HoriBearingY = _outline.BearingY,
                HoriAdvance = _outline.HorizontalAdvance,
            };
            into.LinearHoriAdvance = _outline.LinearHorizontalAdvance;
            into.LinearVertAdvance = _vertical.LinearVertAdvance;
            into.AdvanceX = _outline.HorizontalAdvance;
            into.AdvanceY = 0;
            into.LsbDelta = 0;
            into.RsbDelta = 0;
            return true;
        }

        // With HVAR, FreeType's tt_get_advances gives hmtx's advance varied by it: the linear advance.
        public bool TryGetAdvance(uint glyph, out long advance)
        {
            advance = 0;
            if (face.LoadGlyph(glyph, _outline) != FontError.None)
            {
                return false;
            }

            advance = _outline.LinearHorizontalAdvance;
            return true;
        }
    }
}
