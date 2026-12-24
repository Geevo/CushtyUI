namespace CushtyUI.Text.Fonts;

/// <summary>The pixel layout of a loaded bitmap glyph, numbered as FreeType's FT_Pixel_Mode.</summary>
public enum FontPixelMode : byte
{
    /// <summary>No pixel format.</summary>
    None = 0,

    /// <summary>1 bit per pixel, packed MSB first.</summary>
    Mono = 1,

    /// <summary>8 bits per pixel, 256 grey levels.</summary>
    Gray = 2,

    /// <summary>2 bits per pixel, 4 grey levels, packed MSB first.</summary>
    Gray2 = 3,

    /// <summary>4 bits per pixel, 16 grey levels, packed MSB first.</summary>
    Gray4 = 4,

    /// <summary>32 bits per pixel, premultiplied BGRA, 8 bits per channel.</summary>
    Bgra = 7,
}

/// <summary>One fixed bitmap strike of a face, as FreeType's FT_Bitmap_Size gives it.</summary>
public readonly record struct FontBitmapSize(
    short Height,
    short Width,
    long Size,
    long XPpem,
    long YPpem);

/// <summary>The size metrics of a selected bitmap strike, as FreeType's FT_Select_Size sets FT_Size_Metrics.</summary>
public readonly record struct FontStrikeMetrics(
    ushort XPpem,
    ushort YPpem,
    long XScale,
    long YScale,
    long Ascender,
    long Descender,
    long Height,
    long MaxAdvance);

/// <summary>
/// A bitmap glyph loaded from a face's embedded bitmap strike (CBDT/CBLC, EBDT/EBLC or sbix), keeping its pixel and
/// scratch buffers from one glyph to the next so warm loads allocate nothing.
/// </summary>
public sealed class FontGlyphBitmap
{
    private byte[] _pixels = [];
    private byte[] _scratch = [];

    /// <summary>The bitmap's width in pixels.</summary>
    public int Width { get; internal set; }

    /// <summary>The bitmap's height in pixel rows.</summary>
    public int Rows { get; internal set; }

    /// <summary>Bytes per row of <see cref="Pixels"/>.</summary>
    public int Pitch { get; internal set; }

    /// <summary>The pixel layout of <see cref="Pixels"/>.</summary>
    public FontPixelMode PixelMode { get; internal set; }

    /// <summary>Number of grey levels (2, 4, 16 or 256).</summary>
    public ushort NumGrays { get; internal set; }

    /// <summary>Left offset in whole pixels from the pen position (FT_GlyphSlot.bitmap_left).</summary>
    public int BitmapLeft { get; internal set; }

    /// <summary>Top offset in whole pixels above the baseline (FT_GlyphSlot.bitmap_top).</summary>
    public int BitmapTop { get; internal set; }

    /// <summary>Glyph width in 26.6 pixels (FT_Glyph_Metrics.width).</summary>
    public long MetricsWidth { get; internal set; }

    /// <summary>Glyph height in 26.6 pixels (FT_Glyph_Metrics.height).</summary>
    public long MetricsHeight { get; internal set; }

    /// <summary>Horizontal left side bearing in 26.6 pixels (FT_Glyph_Metrics.horiBearingX).</summary>
    public long HorizontalBearingX { get; internal set; }

    /// <summary>Horizontal top side bearing in 26.6 pixels (FT_Glyph_Metrics.horiBearingY).</summary>
    public long HorizontalBearingY { get; internal set; }

    /// <summary>Horizontal advance in 26.6 pixels (FT_Glyph_Metrics.horiAdvance).</summary>
    public long HorizontalAdvance { get; internal set; }

    /// <summary>Vertical left side bearing in 26.6 pixels (FT_Glyph_Metrics.vertBearingX).</summary>
    public long VerticalBearingX { get; internal set; }

    /// <summary>Vertical top side bearing in 26.6 pixels (FT_Glyph_Metrics.vertBearingY).</summary>
    public long VerticalBearingY { get; internal set; }

    /// <summary>Vertical advance in 26.6 pixels (FT_Glyph_Metrics.vertAdvance).</summary>
    public long VerticalAdvance { get; internal set; }

    /// <summary>Linear horizontal advance, in 16.16 pixels for scalable faces or font units for sbix.</summary>
    public long LinearHorizontalAdvance { get; internal set; }

    /// <summary>Linear vertical advance, in 16.16 pixels for scalable faces or font units for sbix.</summary>
    public long LinearVerticalAdvance { get; internal set; }

    /// <summary>Slot horizontal advance in 26.6 pixels (FT_GlyphSlot.advance.x).</summary>
    public long AdvanceX { get; internal set; }

    /// <summary>Slot vertical advance in 26.6 pixels (FT_GlyphSlot.advance.y).</summary>
    public long AdvanceY { get; internal set; }

    /// <summary>The pixel data, top row to bottom, <see cref="Rows"/> rows of <see cref="Pitch"/> bytes.</summary>
    public ReadOnlySpan<byte> Pixels => _pixels.AsSpan(0, Rows * Pitch);

    /// <summary>Clears all metrics and dimensions while keeping allocated buffers for reuse.</summary>
    public void Clear()
    {
        Width = 0;
        Rows = 0;
        Pitch = 0;
        PixelMode = FontPixelMode.None;
        NumGrays = 0;
        BitmapLeft = 0;
        BitmapTop = 0;
        MetricsWidth = 0;
        MetricsHeight = 0;
        HorizontalBearingX = 0;
        HorizontalBearingY = 0;
        HorizontalAdvance = 0;
        VerticalBearingX = 0;
        VerticalBearingY = 0;
        VerticalAdvance = 0;
        LinearHorizontalAdvance = 0;
        LinearVerticalAdvance = 0;
        AdvanceX = 0;
        AdvanceY = 0;
    }

    internal Span<byte> ReservePixels(int byteCount, bool clear)
    {
        if (byteCount <= 0)
        {
            return [];
        }

        if (_pixels.Length < byteCount)
        {
            _pixels = new byte[byteCount];
            return _pixels.AsSpan(0, byteCount);
        }

        Span<byte> span = _pixels.AsSpan(0, byteCount);
        if (clear)
        {
            span.Clear();
        }

        return span;
    }

    internal Span<byte> PixelSpan() => _pixels.AsSpan(0, Rows * Pitch);

    internal ref byte[] ScratchBuffer => ref _scratch;
}
