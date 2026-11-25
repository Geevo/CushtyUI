namespace GpuCs.Text;

/// <summary>
/// Where a rasterized glyph lives in the atlas. Empty glyphs (spaces) have zero size. Colour glyphs
/// (<see cref="Color"/>) live in the colour page (premultiplied BGRA), the rest in the coverage page.
/// </summary>
public readonly record struct GlyphEntry(ushort X, ushort Y, ushort Width, ushort Height, short Left, short Top,
    bool Color = false);

/// <summary>
/// One shelf-packed CPU-side atlas texture with a dirty region for upload. Grows by doubling up to
/// <see cref="MaxSize"/>.
/// </summary>
public sealed class AtlasPage
{
    private int _shelfX, _shelfY, _shelfHeight;
    private int _dirtyX0, _dirtyY0, _dirtyX1, _dirtyY1;

    internal AtlasPage(int bytesPerPixel, int initialSize, int maxSize)
    {
        BytesPerPixel = bytesPerPixel;
        Size = initialSize;
        MaxSize = Math.Max(initialSize, maxSize);
        Pixels = new byte[initialSize * initialSize * bytesPerPixel];
        ResetDirty();
    }

    /// <summary>1 for R8 coverage, 4 for premultiplied BGRA colour.</summary>
    public int BytesPerPixel { get; }

    public int MaxSize { get; }

    /// <summary>Width and height in texels.</summary>
    public int Size { get; private set; }

    /// <summary>Row-major texels, <see cref="Size"/>² × <see cref="BytesPerPixel"/> bytes.</summary>
    public byte[] Pixels { get; private set; }

    /// <summary>
    /// Changes when the page is resized or cleared: the GPU texture must be recreated and its used rows
    /// (<see cref="UsedHeight"/>) uploaded.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// Rows from the top that hold glyphs; everything below is still zero. A fresh texture needs only
    /// these rows (GPU textures start zeroed), not the whole page.
    /// </summary>
    public int UsedHeight => Math.Min(Size, _shelfY + _shelfHeight);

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

    private const int Pad = 1;

    /// <summary>Whether a glyph of this size fits in an empty page at the maximum size.</summary>
    internal bool CanEverFit(int width, int height) => width + Pad <= MaxSize && height + Pad <= MaxSize;

    internal bool Allocate(int width, int height, out int x, out int y)
    {
        while (true)
        {
            if (width + Pad > Size || height + Pad > Size)
            {
                if (!Grow())
                {
                    x = y = 0;
                    return false;
                }

                continue;
            }

            if (_shelfX + width + Pad > Size)
            {
                _shelfY += _shelfHeight;
                _shelfX = 0;
                _shelfHeight = 0;
            }

            if (_shelfY + height + Pad > Size)
            {
                if (!Grow())
                {
                    x = y = 0;
                    return false;
                }

                continue;
            }

            x = _shelfX;
            y = _shelfY;
            _shelfX += width + Pad;
            _shelfHeight = Math.Max(_shelfHeight, height + Pad);
            return true;
        }
    }

    private bool Grow()
    {
        if (Size >= MaxSize)
        {
            return false;
        }

        int size = Size * 2;
        int bytesPerPixel = BytesPerPixel;
        byte[] pixels = new byte[size * size * bytesPerPixel];
        for (int row = 0; row < Size; row++)
        {
            Buffer.BlockCopy(Pixels, row * Size * bytesPerPixel, pixels, row * size * bytesPerPixel,
                Size * bytesPerPixel);
        }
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

    internal void Clear()
    {
        Array.Clear(Pixels);
        _shelfX = _shelfY = _shelfHeight = 0;
        Version++;
        ResetDirty();
    }

    /// <summary>
    /// Copies tightly packed rows (<paramref name="width"/> × <see cref="BytesPerPixel"/> bytes each) to (x, y).
    /// </summary>
    internal void Blit(ReadOnlySpan<byte> pixels, int width, int height, int x, int y)
    {
        int rowBytes = width * BytesPerPixel;
        for (int row = 0; row < height; row++)
        {
            pixels.Slice(row * rowBytes, rowBytes)
                .CopyTo(Pixels.AsSpan(((y + row) * Size + x) * BytesPerPixel, rowBytes));
        }

        _dirtyX0 = Math.Min(_dirtyX0, x);
        _dirtyY0 = Math.Min(_dirtyY0, y);
        _dirtyX1 = Math.Max(_dirtyX1, x + width);
        _dirtyY1 = Math.Max(_dirtyY1, y + height);
    }

    internal void Blit(in GlyphImage image, int x, int y)
    {
        int bytesPerPixel = BytesPerPixel;
        int pitch = Math.Abs(image.Pitch);
        int rowBytes = image.Width * bytesPerPixel;
        for (int row = 0; row < image.Height; row++)
        {
            int srcRow = image.Pitch >= 0 ? row : image.Height - 1 - row;
            image.Pixels.Slice(srcRow * pitch, rowBytes)
                .CopyTo(Pixels.AsSpan(((y + row) * Size + x) * bytesPerPixel, rowBytes));
        }

        _dirtyX0 = Math.Min(_dirtyX0, x);
        _dirtyY0 = Math.Min(_dirtyY0, y);
        _dirtyX1 = Math.Max(_dirtyX1, x + image.Width);
        _dirtyY1 = Math.Max(_dirtyY1, y + image.Height);
    }
}

/// <summary>
/// Render-thread glyph cache: rasterizes on first use into CPU-side atlases (shelf packed) and tracks
/// the dirty regions for upload. Coverage glyphs go to an R8 page; colour glyphs (emoji) to a BGRA page
/// that is created on the first colour glyph. Memory is bounded: pages grow by doubling up to their
/// maximum, then both are cleared and refilled from what is on screen.
/// </summary>
public sealed class GlyphCache(IGlyphRasterizer rasterizer, int initialSize = 512, int maxSize = 4096,
    int colorInitialSize = 256, int colorMaxSize = 2048)
{
    /// <summary>Horizontal subpixel positions per physical pixel.</summary>
    public const int SubpixelBins = 4;

    private readonly record struct Key(int Font, uint Glyph, int SizeQ, int Bin);

    private readonly IGlyphRasterizer _rasterizer = rasterizer;
    private readonly Dictionary<Key, GlyphEntry> _entries = new(1024);
    private readonly int _colorInitialSize = colorInitialSize, _colorMaxSize = colorMaxSize;

    /// <summary>The R8 coverage page.</summary>
    public AtlasPage Gray { get; } = new AtlasPage(1, initialSize, maxSize);

    /// <summary>The premultiplied BGRA page, or null before the first colour glyph.</summary>
    public AtlasPage? Color { get; private set; }

    public int MaxSize => Gray.MaxSize;

    /// <summary>Coverage atlas width and height in texels.</summary>
    public int Size => Gray.Size;

    /// <summary>Row-major R8 coverage, <see cref="Size"/>² bytes.</summary>
    public byte[] Pixels => Gray.Pixels;

    /// <summary>Changes when the coverage atlas is resized or cleared.</summary>
    public int Version => Gray.Version;

    /// <summary>Times a page was full at its maximum size and both were cleared.</summary>
    public int Resets { get; private set; }

    private int _lookupGrowths;

    /// <summary>
    /// Times a lookup table or the path rasterizer's buffers grew: new high-water marks, each allocating once (more
    /// sizes of a glyph or icon seen while a scale animates, a bigger icon).
    /// </summary>
    public int Growths => _lookupGrowths + (_pathRasterizer?.Growths ?? 0) + _rasterizer.Growths;

    /// <summary>Glyphs dropped because they are larger than their page's maximum size.</summary>
    public int Oversized { get; private set; }

    public int GlyphCount => _entries.Count;

    private readonly Dictionary<(int Path, int ScaleQ), GlyphEntry> _paths = [];
    private GpuCs.Imaging.PathRasterizer? _pathRasterizer;

    /// <summary>Vector paths rasterized and cached (one per path and size).</summary>
    public int PathCount => _paths.Count;

    /// <summary>
    /// Looks up or rasterizes a <see cref="GpuCs.Imaging.VectorPath"/> at <paramref name="scale"/> physical px per
    /// view-box unit into the coverage page. The entry's Left and -Top are the bitmap's offset from the view box's
    /// origin in pixels. An unknown path or one that draws nothing gives an empty entry.
    /// </summary>
    public GlyphEntry GetPath(int pathId, float scale)
    {
        var key = (pathId, (int)MathF.Round(scale * 64));
        if (_paths.TryGetValue(key, out GlyphEntry entry))
        {
            return entry;
        }

        entry = default;
        if (GpuCs.Imaging.VectorPath.Find(pathId) is { } path && key.Item2 > 0)
        {
            _pathRasterizer ??= new GpuCs.Imaging.PathRasterizer();
            GpuCs.Imaging.PathRasterizer rasterizer = _pathRasterizer;
            if (rasterizer.Rasterize(path, key.Item2 / 64f, out int left, out int top))
            {
                if (!Gray.CanEverFit(rasterizer.Width, rasterizer.Height))
                {
                    Oversized++;
                }
                else
                {
                    if (!Gray.Allocate(rasterizer.Width, rasterizer.Height, out int x, out int y))
                    {
                        Clear();
                        if (!Gray.Allocate(rasterizer.Width, rasterizer.Height, out x, out y))
                        {
                            throw new InvalidOperationException("Path did not fit an empty atlas page.");
                        }
                    }

                    Gray.Blit(rasterizer.Coverage.AsSpan(0, rasterizer.Width * rasterizer.Height), rasterizer.Width,
                        rasterizer.Height, x, y);
                    entry = new GlyphEntry((ushort)x, (ushort)y, (ushort)rasterizer.Width, (ushort)rasterizer.Height,
                        (short)left, (short)-top);
                }
            }
        }

        int capacity = _paths.Capacity;
        _paths[key] = entry;
        if (_paths.Capacity != capacity)
        {
            _lookupGrowths++;
        }

        return entry;
    }

    /// <summary>Looks up or rasterizes a glyph. <paramref name="pixelSize"/> is the physical font size.</summary>
    public GlyphEntry Get(FontId font, uint glyph, float pixelSize, int bin)
    {
        var key = new Key(font.Value, glyph, (int)MathF.Round(pixelSize * 64), bin);
        if (_entries.TryGetValue(key, out GlyphEntry entry))
        {
            return entry;
        }

        if (!_rasterizer.TryRasterize(font, glyph, key.SizeQ / 64f, bin / (float)SubpixelBins, out GlyphImage image)
            || image.Width == 0
            || image.Height == 0)
        {
            entry = default;
        }
        else
        {
            AtlasPage page = image.Color ? (Color ??= new AtlasPage(4, _colorInitialSize, _colorMaxSize)) : Gray;
            if (!page.CanEverFit(image.Width, image.Height))
            {
                // Larger than the page's maximum (a huge font size): draw nothing rather than clearing the
                // atlas for a glyph that would not fit even in an empty page. Cached so it is not
                // rasterized again every frame.
                Oversized++;
                entry = default;
            }
            else
            {
                if (!page.Allocate(image.Width, image.Height, out int x, out int y))
                {
                    // Bounded memory: start over. Callers detect this via Resets and rebuild the frame.
                    Clear();
                    if (!page.Allocate(image.Width, image.Height, out x, out y))
                    {
                        throw new InvalidOperationException("Glyph did not fit an empty atlas page.");
                    }
                }

                page.Blit(image, x, y);
                entry = new GlyphEntry((ushort)x, (ushort)y, (ushort)image.Width, (ushort)image.Height,
                    (short)image.Left, (short)image.Top, image.Color);
            }
        }

        int capacity = _entries.Capacity;
        _entries[key] = entry;
        if (_entries.Capacity != capacity)
        {
            _lookupGrowths++;
        }

        return entry;
    }

    /// <summary>Returns the coverage page's region changed since the last call (texel rect), if any.</summary>
    public bool TryTakeDirty(out int x, out int y, out int width, out int height) =>
        Gray.TryTakeDirty(out x, out y, out width, out height);

    private void Clear()
    {
        _entries.Clear();
        _paths.Clear();
        Gray.Clear();
        Color?.Clear();
        Resets++;
    }
}
