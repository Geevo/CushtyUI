namespace CushtyUI.Text.FreeType;

/// <summary>
/// The shaper of a window whose theme chooses its own fonts: the app's one shaper, with the theme's faces in place of
/// the UI's while it works for that window. Two windows with different fonts so share its buffers and the faces it has
/// open.
/// </summary>
internal sealed class ThemeShaper(FontShaper shaper, int[] faces) : ITextShaper
{
    ITextShaper ITextShaper.WithFonts(UiFontFiles? fonts) => shaper.WithFonts(fonts);

    FontId? ITextShaper.FindFont(string name) => ((ITextShaper)shaper).FindFont(name);

    public bool LastParagraphRtl => shaper.LastParagraphRtl;

    public bool RefreshFonts() => shaper.RefreshFonts();

    public void LineBreaks(ReadOnlySpan<char> text, Span<byte> breaks) => shaper.LineBreaks(text, breaks);

    public FontMetrics GetMetrics(FontId font, float size)
    {
        shaper.Faces = faces;
        try
        {
            return shaper.GetMetrics(font, size);
        }
        finally
        {
            shaper.Faces = null;
        }
    }

    public DecorationMetrics GetDecorationMetrics(FontId font, float size)
    {
        shaper.Faces = faces;
        try
        {
            return shaper.GetDecorationMetrics(font, size);
        }
        finally
        {
            shaper.Faces = null;
        }
    }

    public int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs)
    {
        shaper.Faces = faces;
        try
        {
            return shaper.Shape(text, font, size, ref glyphs);
        }
        finally
        {
            shaper.Faces = null;
        }
    }

    public int Shape(ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, ref ShapedGlyph[] glyphs) =>
        Shape(text, runs, TextDirection.Auto, ref glyphs);

    public int Shape(
        ReadOnlySpan<char> text, ReadOnlySpan<TextRun> runs, TextDirection direction, ref ShapedGlyph[] glyphs)
    {
        shaper.Faces = faces;
        try
        {
            return shaper.Shape(text, runs, direction, ref glyphs);
        }
        finally
        {
            shaper.Faces = null;
        }
    }
}
