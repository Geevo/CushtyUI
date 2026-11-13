using System.Runtime.InteropServices;

namespace GpuCs.Text;

/// <summary>Index of a font registered with the host's font library. 0 = regular, 1 = bold by convention.</summary>
public readonly record struct FontId(int Value)
{
    public static FontId Regular => new(0);
    public static FontId Bold => new(1);
}

/// <summary>Vertical metrics in logical pixels at a given size. <see cref="Descent"/> is positive (below the baseline).</summary>
public readonly record struct FontMetrics(float Ascent, float Descent, float LineGap)
{
    public float LineHeight => Ascent + Descent + LineGap;
}

/// <summary>One shaped glyph of a single line. <see cref="X"/> is the pen position plus offset, in logical px.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct ShapedGlyph
{
    public uint Glyph;
    public float X;
    public float Y;
    public float Advance;
    /// <summary>UTF-16 index of the first character this glyph came from.</summary>
    public int Cluster;
}

/// <summary>
/// Turns text into positioned glyphs (application thread). Implementations keep their own scratch
/// buffers so shaping allocates nothing once warmed up.
/// </summary>
public interface ITextShaper
{
    FontMetrics GetMetrics(FontId font, float size);

    /// <summary>
    /// Shapes <paramref name="text"/> as one line. Grows <paramref name="glyphs"/> if needed and returns
    /// the glyph count. Pen positions start at 0.
    /// </summary>
    int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs);
}

/// <summary>An 8-bit coverage bitmap produced by a rasterizer, valid until its next call.</summary>
public readonly ref struct GlyphImage
{
    public readonly ReadOnlySpan<byte> Pixels;
    public readonly int Width;
    public readonly int Height;
    public readonly int Pitch;
    /// <summary>Offset from the pen position to the bitmap's left edge (physical px).</summary>
    public readonly int Left;
    /// <summary>Offset from the baseline up to the bitmap's top edge (physical px).</summary>
    public readonly int Top;

    public GlyphImage(ReadOnlySpan<byte> pixels, int width, int height, int pitch, int left, int top)
    {
        Pixels = pixels;
        Width = width;
        Height = height;
        Pitch = pitch;
        Left = left;
        Top = top;
    }
}

/// <summary>Rasterizes glyphs at physical pixel sizes (render thread).</summary>
public interface IGlyphRasterizer
{
    /// <param name="subpixelX">Horizontal pen offset in [0, 1) physical px.</param>
    bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image);
}

public enum TextAlign : byte { Start, Center, End }

/// <summary>Layout-affecting text properties (colour lives in <see cref="UI.PaintStyle"/>).</summary>
public record struct TextStyle
{
    public FontId Font;
    public float Size;
    /// <summary>Line height as a multiple of the font size; 0 = the font's natural line height.</summary>
    public float LineHeight;
    public TextAlign Align;
    /// <summary>Wrap at spaces to the element's fixed width or max width.</summary>
    public bool Wrap;
    /// <summary>Truncate lines that don't fit the arranged width with "…".</summary>
    public bool Ellipsis;
}
