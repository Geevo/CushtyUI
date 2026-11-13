namespace GpuCs.Text;

/// <summary>Where a rasterized glyph lives in the atlas. Empty glyphs (spaces) have zero size.</summary>
public readonly record struct GlyphEntry(ushort X, ushort Y, ushort Width, ushort Height, short Left, short Top);

/// <summary>
/// Render-thread glyph cache: rasterizes on first use into a CPU-side R8 atlas (shelf packed) and
/// tracks the dirty region for upload. Memory is bounded: the atlas grows by doubling up to
/// <see cref="MaxSize"/>, then is cleared and refilled from what is on screen.
/// </summary>
public sealed class GlyphCache
{
    /// <summary>Horizontal subpixel positions per physical pixel.</summary>
    public const int SubpixelBins = 4;

    private readonly record struct Key(int Font, uint Glyph, int SizeQ, int Bin);

    private readonly IGlyphRasterizer _rasterizer;
    private readonly Dictionary<Key, GlyphEntry> _entries = new(1024);
    private int _shelfX, _shelfY, _shelfHeight;
    private int _dirtyX0, _dirtyY0, _dirtyX1, _dirtyY1;

    public GlyphCache(IGlyphRasterizer rasterizer, int initialSize = 512, int maxSize = 4096)
    {
        _rasterizer = rasterizer;
        Size = initialSize;
        MaxSize = Math.Max(initialSize, maxSize);
        Pixels = new byte[initialSize * initialSize];
        ResetDirty();
    }

    public int MaxSize { get; }

    /// <summary>Atlas width and height in texels.</summary>
    public int Size { get; private set; }

    /// <summary>Row-major R8 coverage, <see cref="Size"/>² bytes.</summary>
    public byte[] Pixels { get; private set; }

    /// <summary>Changes when the atlas is resized or cleared: the GPU texture must be recreated and fully uploaded.</summary>
    public int Version { get; private set; }

    /// <summary>Times the atlas was full at <see cref="MaxSize"/> and cleared.</summary>
    public int Resets { get; private set; }

    public int GlyphCount => _entries.Count;

    /// <summary>Looks up or rasterizes a glyph. <paramref name="pixelSize"/> is the physical font size.</summary>
    public GlyphEntry Get(FontId font, uint glyph, float pixelSize, int bin)
    {
        var key = new Key(font.Value, glyph, (int)MathF.Round(pixelSize * 64), bin);
        if (_entries.TryGetValue(key, out GlyphEntry entry)) return entry;

        if (!_rasterizer.TryRasterize(font, glyph, key.SizeQ / 64f, bin / (float)SubpixelBins, out GlyphImage image) || image.Width == 0 || image.Height == 0)
        {
            entry = default;
        }
        else
        {
            if (!Allocate(image.Width, image.Height, out int x, out int y))
            {
                // Bounded memory: start over. Callers detect this via Resets and rebuild the frame.
                Clear();
                Allocate(image.Width, image.Height, out x, out y);
            }
            Blit(image, x, y);
            entry = new GlyphEntry((ushort)x, (ushort)y, (ushort)image.Width, (ushort)image.Height, (short)image.Left, (short)image.Top);
        }
        _entries[key] = entry;
        return entry;
    }

    /// <summary>Returns the region changed since the last call (texel rect), if any.</summary>
    public bool TryTakeDirty(out int x, out int y, out int width, out int height)
    {
        x = _dirtyX0;
        y = _dirtyY0;
        width = _dirtyX1 - _dirtyX0;
        height = _dirtyY1 - _dirtyY0;
        ResetDirty();
        return width > 0 && height > 0;
    }

    private void ResetDirty()
    {
        _dirtyX0 = _dirtyY0 = int.MaxValue;
        _dirtyX1 = _dirtyY1 = 0;
    }

    private bool Allocate(int w, int h, out int x, out int y)
    {
        const int Pad = 1;
        while (true)
        {
            if (w + Pad > Size || h + Pad > Size)
            {
                if (!Grow()) { x = y = 0; return false; }
                continue;
            }
            if (_shelfX + w + Pad > Size)
            {
                _shelfY += _shelfHeight;
                _shelfX = 0;
                _shelfHeight = 0;
            }
            if (_shelfY + h + Pad > Size)
            {
                if (!Grow()) { x = y = 0; return false; }
                continue;
            }
            x = _shelfX;
            y = _shelfY;
            _shelfX += w + Pad;
            _shelfHeight = Math.Max(_shelfHeight, h + Pad);
            return true;
        }
    }

    private bool Grow()
    {
        if (Size >= MaxSize) return false;
        int size = Size * 2;
        byte[] pixels = new byte[size * size];
        for (int row = 0; row < Size; row++)
            Buffer.BlockCopy(Pixels, row * Size, pixels, row * size, Size);
        // Existing shelves keep their coordinates; new space opens to the right and below.
        // Continue packing below the used area so old shelves are not revisited.
        _shelfY += _shelfHeight;
        _shelfX = 0;
        _shelfHeight = 0;
        Pixels = pixels;
        Size = size;
        Version++;
        ResetDirty();
        return true;
    }

    private void Clear()
    {
        _entries.Clear();
        Array.Clear(Pixels);
        _shelfX = _shelfY = _shelfHeight = 0;
        Resets++;
        Version++;
        ResetDirty();
    }

    private void Blit(in GlyphImage image, int x, int y)
    {
        int pitch = Math.Abs(image.Pitch);
        for (int row = 0; row < image.Height; row++)
        {
            int srcRow = image.Pitch >= 0 ? row : image.Height - 1 - row;
            image.Pixels.Slice(srcRow * pitch, image.Width).CopyTo(Pixels.AsSpan((y + row) * Size + x, image.Width));
        }
        _dirtyX0 = Math.Min(_dirtyX0, x);
        _dirtyY0 = Math.Min(_dirtyY0, y);
        _dirtyX1 = Math.Max(_dirtyX1, x + image.Width);
        _dirtyY1 = Math.Max(_dirtyY1, y + image.Height);
    }
}
