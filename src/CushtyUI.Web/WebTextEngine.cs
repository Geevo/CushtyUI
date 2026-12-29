using System.Text;
using CushtyUI.Text;

namespace CushtyUI.Web;

/// <summary>
/// Browser Canvas2D / OffscreenCanvas implementation of <see cref="ITextShaper"/> and <see cref="IGlyphRasterizer"/>
/// over <see cref="IWebBridge"/>. Caches font metrics and per-character advances in C# so warm frames allocate nothing
/// and avoid redundant JS interop calls.
/// </summary>
public sealed class WebTextEngine : ITextShaper, IGlyphRasterizer
{
    private readonly IWebBridge _bridge;
    private readonly Dictionary<(FontId Font, int SizeTenths), FontMetrics> _metricsCache = new(32);
    private readonly Dictionary<(FontId Font, int SizeTenths, uint Glyph), float> _advanceCache = new(256);
    private byte[] _rasterBuffer = new byte[128 * 128 * 4];

    // The characters past U+FFFF met so far (most emoji). A glyph's number has 16 bits (see GlyphIds), so each takes
    // the next of the 2,048 numbers that no character has, the surrogates'.
    private const uint FirstSurrogate = 0xD800;
    private const int SurrogateCount = 0x800;
    private const uint ReplacementCharacter = 0xFFFD;
    private readonly List<uint> _pastSixteenBits = [];
    private readonly Dictionary<uint, uint> _glyphPastSixteenBits = [];

    public WebTextEngine(IWebBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        _bridge = bridge;
    }

    public int Growths { get; private set; }

    public FontMetrics GetMetrics(FontId font, float size)
    {
        int sizeKey = Math.Max(1, (int)MathF.Round(size * 10f));
        (FontId, int) key = (font, sizeKey);
        if (_metricsCache.TryGetValue(key, out FontMetrics cached))
        {
            return cached;
        }

        FontMetrics measured = _bridge.MeasureFont(font, size);
        _metricsCache[key] = measured;
        return measured;
    }

    public int Shape(ReadOnlySpan<char> text, FontId font, float size, ref ShapedGlyph[] glyphs)
    {
        if (text.IsEmpty)
        {
            return 0;
        }

        int sizeKey = Math.Max(1, (int)MathF.Round(size * 10f));
        int count = 0;
        float penX = 0f;

        for (int index = 0; index < text.Length;)
        {
            int cluster = index;
            uint codepoint;
            if (Rune.DecodeFromUtf16(text[index..], out Rune rune, out int consumed)
                == System.Buffers.OperationStatus.Done)
            {
                codepoint = (uint)rune.Value;
                index += consumed;
            }
            else
            {
                codepoint = ReplacementCharacter; // half of a character
                index++;
            }

            uint glyph = GlyphOf(codepoint);
            float advance = GetAdvance(font, size, sizeKey, glyph);
            if (glyphs.Length <= count)
            {
                Array.Resize(ref glyphs, Math.Max(count + 16, glyphs.Length * 2));
                Growths++;
            }

            glyphs[count++] = new ShapedGlyph
            {
                Glyph = glyph,
                X = penX,
                Y = 0f,
                Advance = advance,
                Cluster = cluster,
            };
            penX += advance;
        }

        return count;
    }

    public bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)
    {
        int maxSide = Math.Clamp((int)MathF.Ceiling(pixelSize * 2.5f) + 8, 32, 512);
        int needed = maxSide * maxSide * 4;
        if (_rasterBuffer.Length < needed)
        {
            _rasterBuffer = new byte[needed];
            Growths++;
        }

        if (!_bridge.RasterizeCodepoint(
                font, CodepointOf(glyph), pixelSize, subpixelX, _rasterBuffer, out WebGlyphMetrics metrics)
            || metrics.Width <= 0
            || metrics.Height <= 0)
        {
            image = default;
            return false;
        }

        int bpp = metrics.Color ? 4 : 1;
        int pitch = metrics.Width * bpp;
        int byteCount = pitch * metrics.Height;
        image = new GlyphImage(
            _rasterBuffer.AsSpan(0, byteCount),
            metrics.Width,
            metrics.Height,
            pitch,
            metrics.Left,
            metrics.Top,
            metrics.Color);
        return true;
    }

    // A character's number as a glyph: its own, or one lent to it past U+FFFF.
    private uint GlyphOf(uint codepoint)
    {
        if (codepoint <= char.MaxValue)
        {
            return codepoint;
        }

        if (_glyphPastSixteenBits.TryGetValue(codepoint, out uint glyph))
        {
            return glyph;
        }

        if (_pastSixteenBits.Count == SurrogateCount)
        {
            return ReplacementCharacter;
        }

        glyph = FirstSurrogate + (uint)_pastSixteenBits.Count;
        _pastSixteenBits.Add(codepoint);
        _glyphPastSixteenBits.Add(codepoint, glyph);
        return glyph;
    }

    private uint CodepointOf(uint glyph) =>
        glyph - FirstSurrogate < (uint)_pastSixteenBits.Count
            ? _pastSixteenBits[(int)(glyph - FirstSurrogate)]
            : glyph;

    private float GetAdvance(FontId font, float size, int sizeKey, uint glyph)
    {
        (FontId, int, uint) key = (font, sizeKey, glyph);
        if (_advanceCache.TryGetValue(key, out float cached))
        {
            return cached;
        }

        float advance = _bridge.MeasureCodepoint(font, size, CodepointOf(glyph));
        _advanceCache[key] = advance;
        return advance;
    }
}
