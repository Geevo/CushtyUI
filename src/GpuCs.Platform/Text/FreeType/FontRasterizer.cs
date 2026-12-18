using System.Buffers;
using GpuCs.Text.Fonts;

namespace GpuCs.Text.FreeType;

/// <summary>
/// Glyphs drawn in C# (GpuCs.Text.Fonts): outlines light-hinted to 8-bit coverage with subpixel pen offsets,
/// COLR glyphs painted and colour bitmap strikes scaled, to premultiplied BGRA. One instance per thread.
/// </summary>
public sealed unsafe class FontRasterizer : IGlyphRasterizer, IDisposable
{
    private readonly FontLibrary _library;
    private readonly OutlineRasterizer _outlines = new();
    private readonly FontColorPainter? _painter;
    private readonly FontGlyphBitmap _strike = new();
    private FontGlyphRenderer?[] _renderers = [];
    private bool[] _unreadable = [];
    private nint[] _blobs = [];
    private byte[] _scaled = new byte[64 * 64 * 4];   // a colour bitmap scaled from its strike
    private float[] _rowSums = new float[64 * 4];      // horizontal pass of the box filter, one source row
    private int _growths;

    // An oblique face leans its outlines by 0.2 of their height, about 11 degrees, as browsers synthesize an italic.
    private const long ObliqueSlant = 0x3333;

    public int Growths => _growths;

    internal FontRasterizer(FontLibrary library)
    {
        _library = library;
        _painter = FontLibrary.ColorGlyphsSupported ? new FontColorPainter() : null;
    }

    private FontGlyphRenderer? Renderer(FontId id)
    {
        int index = (uint)id.Value < (uint)_library.Count ? id.Value : 0;
        if (index >= _renderers.Length)
        {
            Array.Resize(ref _renderers, _library.Count);
            Array.Resize(ref _unreadable, _library.Count);
            Array.Resize(ref _blobs, _library.Count);
            _growths++;
        }

        if (_renderers[index] is null && !_unreadable[index])
        {
            FontLibrary.FontData data = _library[index];
            var file = new MappedFont((byte*)data.Data, data.Length);
            FontFace? face = FontFace.Open(file.Memory, data.FaceIndex, out _);
            if (face is null)
            {
                _unreadable[index] = true;
                return null;
            }

            FontLibrary.Vary(face, data.Weight);
            _renderers[index] = new FontGlyphRenderer(face);
            _blobs[index] = HB.hb_blob_reference(data.Blob); // the face reads the mapping: kept until this is disposed
        }

        return _renderers[index];
    }

    public bool TryRasterize(FontId font, uint glyph, float pixelSize, float subpixelX, out GlyphImage image)
    {
        image = default;
        FontGlyphRenderer? renderer = Renderer(font);
        if (renderer is null)
        {
            return false;
        }

        // Colour (COLR) glyphs are painted, colour bitmaps scaled; everything else is an outline.
        FontFace face = renderer.Face;
        if (_painter != null && _painter.TryPaint(face, glyph, pixelSize, subpixelX, out FontColorGlyph painted))
        {
            image = new GlyphImage(
                painted.Pixels, painted.Width, painted.Height, painted.Stride, painted.Left, painted.Top, color: true);
            return true;
        }

        FontFaceFlags colorStrikes = FontFaceFlags.Color | FontFaceFlags.FixedSizes;
        if ((face.FaceFlags & colorStrikes) == colorStrikes && face.FixedSizeCount > 0
            && FontLibrary.ColorBitmapsSupported && TryColorBitmap(face, glyph, pixelSize, out image))
        {
            return true;
        }

        bool oblique = (uint)font.Value < (uint)_library.Count && _library[font.Value].Oblique;
        long slant = oblique ? ObliqueSlant : 0;
        if (!renderer.TryRender(glyph, pixelSize, slant, subpixelX, _outlines, out GlyphBitmap bitmap))
        {
            return false;
        }

        if (bitmap.Width == 0 || bitmap.Rows == 0)
        {
            return true; // empty (space)
        }

        image = new GlyphImage(bitmap.Pixels, bitmap.Width, bitmap.Rows, bitmap.Width, bitmap.Left, bitmap.Top);
        return true;
    }

    // Colour bitmap glyphs (CBDT, sbix) come in fixed strikes (Noto Color Emoji: 109 ppem; Apple Color
    // Emoji: 20 to 160). The smallest strike at least as large as the size is loaded as premultiplied BGRA
    // and box-filtered down to it (bilinear-like stretch if every strike is smaller). Bitmaps are placed on
    // whole pixels, so the subpixel offset is ignored.
    private bool TryColorBitmap(FontFace face, uint glyph, float pixelSize, out GlyphImage image)
    {
        image = default;
        IReadOnlyList<FontBitmapSize> sizes = face.FixedSizes;
        int best = -1;
        float bestPpem = 0;
        for (int i = 0; i < sizes.Count; i++)
        {
            float pixelsPerEm = sizes[i].YPpem / 64f;
            if (pixelsPerEm <= 0)
            {
                continue;
            }

            bool better = best < 0
                || (bestPpem < pixelSize ? pixelsPerEm > bestPpem : pixelsPerEm >= pixelSize && pixelsPerEm < bestPpem);
            if (better)
            {
                best = i;
                bestPpem = pixelsPerEm;
            }
        }

        FontGlyphBitmap bitmap = _strike;
        if (best < 0 || face.LoadBitmapGlyph(best, glyph, bitmap) != FontError.None)
        {
            return false;
        }

        if (bitmap.PixelMode != FontPixelMode.Bgra || bitmap.Width == 0 || bitmap.Rows == 0)
        {
            return false;
        }

        float scale = pixelSize / bestPpem;
        int sourceWidth = bitmap.Width;
        int sourceHeight = bitmap.Rows;
        int targetWidth = Math.Max(1, (int)MathF.Round(sourceWidth * scale));
        int targetHeight = Math.Max(1, (int)MathF.Round(sourceHeight * scale));
        if (_scaled.Length < targetWidth * targetHeight * 4)
        {
            _scaled = new byte[Math.Max(targetWidth * targetHeight * 4, _scaled.Length * 2)];
            _growths++;
        }

        if (_rowSums.Length < targetWidth * 4)
        {
            _rowSums = new float[Math.Max(targetWidth * 4, _rowSums.Length * 2)];
            _growths++;
        }

        Resample(bitmap.Pixels, sourceWidth, sourceHeight, bitmap.Pitch, _scaled, targetWidth, targetHeight);
        int left = (int)MathF.Round(bitmap.BitmapLeft * scale);
        int top = (int)MathF.Round(bitmap.BitmapTop * scale);
        int targetPitch = targetWidth * 4;
        Span<byte> pixels = _scaled.AsSpan(0, targetPitch * targetHeight);
        image = new GlyphImage(pixels, targetWidth, targetHeight, targetPitch, left, top, color: true);
        return true;
    }

    // Area-averaging resample of premultiplied BGRA (exact box filter when shrinking; when enlarging each
    // destination pixel takes its one covering source pixel's share, i.e. nearest with blended edges).
    private void Resample(
        ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int sourcePitch,
        byte[] target, int targetWidth, int targetHeight)
    {
        float stepX = (float)sourceWidth / targetWidth;
        float stepY = (float)sourceHeight / targetHeight;
        Span<float> sum = stackalloc float[4];
        float[] rows = _rowSums;
        for (int y = 0; y < targetHeight; y++)
        {
            float y0 = y * stepY;
            float y1 = y0 + stepY;
            Array.Clear(rows, 0, targetWidth * 4);
            for (int sourceY = (int)y0; sourceY < sourceHeight && sourceY < y1; sourceY++)
            {
                float weightY = Math.Min(y1, sourceY + 1) - Math.Max(y0, sourceY);
                if (weightY <= 0)
                {
                    continue;
                }

                ReadOnlySpan<byte> row = source.Slice(sourceY * sourcePitch, sourceWidth * 4);
                for (int x = 0; x < targetWidth; x++)
                {
                    float x0 = x * stepX;
                    float x1 = x0 + stepX;
                    sum.Clear();
                    for (int sourceX = (int)x0; sourceX < sourceWidth && sourceX < x1; sourceX++)
                    {
                        float weightX = Math.Min(x1, sourceX + 1) - Math.Max(x0, sourceX);
                        if (weightX <= 0)
                        {
                            continue;
                        }

                        ReadOnlySpan<byte> pixel = row.Slice(sourceX * 4, 4);
                        sum[0] += pixel[0] * weightX;
                        sum[1] += pixel[1] * weightX;
                        sum[2] += pixel[2] * weightX;
                        sum[3] += pixel[3] * weightX;
                    }

                    int offset = x * 4;
                    rows[offset] += sum[0] * weightY;
                    rows[offset + 1] += sum[1] * weightY;
                    rows[offset + 2] += sum[2] * weightY;
                    rows[offset + 3] += sum[3] * weightY;
                }
            }

            float inverseArea = 1f / (stepX * stepY);
            int destination = y * targetWidth * 4;
            for (int i = 0; i < targetWidth * 4; i++)
            {
                target[destination + i] = (byte)Math.Min(255f, (rows[i] * inverseArea) + 0.5f);
            }
        }
    }

    public void Dispose()
    {
        foreach (nint blob in _blobs)
        {
            if (blob != 0)
            {
                HB.hb_blob_destroy(blob);
            }
        }

        _blobs = [];
        _renderers = [];
    }

    // A font file HarfBuzz mapped, read in place: the rasterizer keeps a reference to its blob while it reads it.
    private sealed class MappedFont(byte* data, int length) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => new(data, length);

        public override MemoryHandle Pin(int elementIndex = 0) => new(data + elementIndex);

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}
