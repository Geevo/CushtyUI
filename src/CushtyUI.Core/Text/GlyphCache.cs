using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace CushtyUI.Text;

/// <summary>
/// Where a rasterized glyph lives in the atlas. Empty glyphs (spaces) have zero size. Colour glyphs
/// (<see cref="Color"/>) live in the colour page (premultiplied BGRA), the rest in the coverage page.
/// <see cref="Scale"/> is the pixels asked for per texel: 1, or more for a glyph too big for its page, drawn from
/// a smaller raster scaled up.
/// </summary>
internal readonly record struct GlyphEntry(ushort X, ushort Y, ushort Width, ushort Height, short Left, short Top,
    bool Color = false, float Scale = 1);

/// <summary>
/// One shelf-packed CPU-side atlas texture with a dirty region for upload. Grows by doubling up to
/// <see cref="MaxSize"/>.
/// </summary>
internal sealed class AtlasPage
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
    /// Rows from the top that hold glyphs or pictures, all a fresh texture needs. What it holds elsewhere is never
    /// read: the shader takes each glyph and picture from its own texels alone, at its edges too.
    /// </summary>
    public int UsedHeight => Math.Min(Size, _shelfY + _shelfHeight);

    /// <summary>
    /// Changes when the changed region is taken and when the page is cleared, not when it grows. A texture that had
    /// all of the page when it was at this number lacks only the changed region, so the texture for a page that grew
    /// can be copied from it on the GPU.
    /// </summary>
    public int Taken { get; private set; }

    /// <summary>Returns the region changed since the last call (texel rect), if any.</summary>
    public bool TryTakeDirty(out int x, out int y, out int width, out int height)
    {
        x = _dirtyX0;
        y = _dirtyY0;
        width = _dirtyX1 - _dirtyX0;
        height = _dirtyY1 - _dirtyY0;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        ResetDirty();
        return true;
    }

    private void ResetDirty()
    {
        _dirtyX0 = _dirtyY0 = int.MaxValue;
        _dirtyX1 = _dirtyY1 = 0;
        Taken++;
    }

    private const int Pad = 1;

    /// <summary>
    /// The largest side a glyph too big for the page is drawn from: a quarter of the page's, so one huge glyph
    /// doesn't make the page clear for every glyph after it.
    /// </summary>
    internal int LargestScaled => MaxSize / 4;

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
        // Existing shelves keep their coordinates, and what changed in them stays to be taken; new space opens to
        // the right and below. Continue packing below the used area so old shelves are not revisited.
        _shelfY += _shelfHeight;
        _shelfX = 0;
        _shelfHeight = 0;
        Pixels = pixels;
        Size = size;
        Version++;
        return true;
    }

    /// <summary>Empties the page and makes it this size, letting the old one's memory go.</summary>
    internal void StartOver(int size)
    {
        Pixels = new byte[size * size * BytesPerPixel];
        Size = size;
        _shelfX = _shelfY = _shelfHeight = 0;
        Version++;
        ResetDirty();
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
internal sealed class GlyphCache(IGlyphRasterizer rasterizer, int initialSize = 512, int maxSize = 4096,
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

    /// <summary>
    /// Glyphs and paths larger than their page's maximum size, drawn from a smaller raster scaled up (or not at all
    /// where even that didn't fit).
    /// </summary>
    public int Oversized { get; private set; }

    public int GlyphCount => _entries.Count;

    private readonly Dictionary<(int Path, int ScaleQ), GlyphEntry> _paths = [];

    // The longest side a path's raster may have, halved while one frame's paths don't fit the page together, and what
    // the last pass asked for: the longest side, and the texels of all of them at full size.
    private int _longestSide = int.MaxValue;
    private float _longestWanted;
    private float _texelsWanted;
    private float _texelsTooMany;
    private const int SmallestLimit = 64; // icons under this aren't what fills a page
    private CushtyUI.Imaging.PathRasterizer? _pathRasterizer;

    /// <summary>Vector paths rasterized and cached (one per path and size).</summary>
    public int PathCount => _paths.Count;

    /// <summary>
    /// Starts a pass over the frame's paths. Full detail comes back once the last pass wanted clearly less than what
    /// didn't fit: at once, a window near the limit would clear the page each frame.
    /// </summary>
    public void BeginPass()
    {
        if (_longestSide != int.MaxValue && _texelsWanted < _texelsTooMany * 3 / 4)
        {
            _longestSide = int.MaxValue;
            Clear(); // the paths in it are the small ones
        }

        _texelsWanted = 0;
        _longestWanted = 0;
    }

    /// <summary>
    /// After a pass from a cleared page that filled it again: halves the largest paths, which are then scaled up. False
    /// when they are too small to be what fills it.
    /// </summary>
    public bool ReduceDetail()
    {
        int longest = (int)MathF.Min(_longestSide, _longestWanted) / 2;
        if (longest < SmallestLimit)
        {
            return false;
        }

        _texelsTooMany = _texelsWanted;
        _longestSide = longest;
        Clear();
        return true;
    }

    private GlyphEntry Wanted(in GlyphEntry entry)
    {
        float width = entry.Width * entry.Scale, height = entry.Height * entry.Scale;
        _texelsWanted += width * height;
        _longestWanted = MathF.Max(_longestWanted, MathF.Max(width, height));
        return entry;
    }

    // Whether a path's raster is one the page can hold, and no longer than the frame's paths may be just now.
    private bool Fits(AtlasPage page, int width, int height) =>
        page.CanEverFit(width, height) && Math.Max(width, height) <= _longestSide;

    // The side a path that doesn't is drawn from, less the rasterizer's pixel of antialiasing round it.
    private float SmallerSide(AtlasPage page) => Math.Min(page.LargestScaled, _longestSide) - 2;

    /// <summary>
    /// Looks up or rasterizes a <see cref="CushtyUI.Imaging.VectorPath"/> at <paramref name="scale"/> physical px per
    /// view-box unit into the coverage page. The entry's Left and -Top are the bitmap's offset from the view box's
    /// origin in pixels. An unknown path or one that draws nothing gives an empty entry. The scale is rounded so the
    /// bitmap comes out within a quarter of a pixel of its size: <paramref name="extent"/> is the larger side of the
    /// path's view box, a big one rounded in finer steps than a 24-unit icon (0 for steps of 1/64).
    /// </summary>
    public GlyphEntry GetPath(int pathId, float scale, float extent = 0)
    {
        float steps = ScaleSteps(extent);
        var key = (pathId, (int)MathF.Round(scale * steps));
        if (_paths.TryGetValue(key, out GlyphEntry entry))
        {
            return Wanted(entry);
        }

        entry = default;
        if (CushtyUI.Imaging.VectorPath.Find(pathId) is { Layers.Length: > 0 } icon && key.Item2 > 0)
        {
            entry = RasterizeLayers(icon, key.Item2 / steps);
        }
        else if (CushtyUI.Imaging.VectorPath.Find(pathId) is { } path && key.Item2 > 0)
        {
            _pathRasterizer ??= new CushtyUI.Imaging.PathRasterizer();
            CushtyUI.Imaging.PathRasterizer rasterizer = _pathRasterizer;
            float asked = key.Item2 / steps, drawn = asked;
            bool drawsSomething = rasterizer.Rasterize(path, drawn, out int left, out int top);
            if (drawsSomething && !Fits(Gray, rasterizer.Width, rasterizer.Height))
            {
                // As a glyph too big for the page is: from a smaller raster, scaled up. A path scales exactly, so
                // once is enough; the margin is the rasterizer's pixel of antialiasing round it.
                Oversized++;
                drawn *= SmallerSide(Gray) / Math.Max(rasterizer.Width, rasterizer.Height);
                drawsSomething = rasterizer.Rasterize(path, drawn, out left, out top)
                    && Gray.CanEverFit(rasterizer.Width, rasterizer.Height);
            }

            if (drawsSomething)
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
                    (short)left, (short)-top, Scale: asked / drawn);
            }
        }

        int capacity = _paths.Capacity;
        _paths[key] = entry;
        if (_paths.Capacity != capacity)
        {
            _lookupGrowths++;
        }

        return Wanted(entry);
    }

    // Steps a unit of scale is rounded to: rounding moves each side by up to extent / (2 · steps) px, so twice the
    // extent keeps that to a quarter of a pixel; never coarser than 1/64, which a 24-unit icon has always had.
    private static float ScaleSteps(float extent) => MathF.Max(64, MathF.Ceiling(extent * 2));

    /// <summary>How many shapes were filled in for paths and icons (tests).</summary>
    internal int ShapesFilled => _pathRasterizer?.Filled ?? 0;

    private byte[] _layered = [];

    // A layered icon into the colour page: each layer's coverage in its colour or gradient, premultiplied BGRA, drawn
    // over the layers before it. A chart drawn as one is painted again each time it changes, so the layers are
    // measured first, not filled in, for the bounds of all.
    private GlyphEntry RasterizeLayers(CushtyUI.Imaging.VectorPath icon, float scale)
    {
        _pathRasterizer ??= new CushtyUI.Imaging.PathRasterizer();
        CushtyUI.Imaging.PathRasterizer rasterizer = _pathRasterizer;
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (CushtyUI.Imaging.IconLayer layer in icon.Layers)
        {
            if (rasterizer.Measure(layer.Path, scale, out int layerLeft, out int layerTop))
            {
                left = Math.Min(left, layerLeft);
                top = Math.Min(top, layerTop);
                right = Math.Max(right, layerLeft + rasterizer.Width);
                bottom = Math.Max(bottom, layerTop + rasterizer.Height);
            }
        }

        int width = right - left, height = bottom - top;
        if (width <= 0 || height <= 0)
        {
            return default;
        }

        AtlasPage page = Color ??= new AtlasPage(4, _colorInitialSize, _colorMaxSize);
        if (!Fits(page, width, height))
        {
            // From a smaller raster, scaled up, as a path alone is.
            Oversized++;
            float smaller = scale * SmallerSide(page) / Math.Max(width, height);
            GlyphEntry drawn = RasterizeLayers(icon, smaller);
            return drawn.Width == 0 ? default : drawn with { Scale = drawn.Scale * scale / smaller };
        }

        if (_layered.Length < width * height * 4)
        {
            _layered = new byte[width * height * 4];
            _lookupGrowths++;
        }

        Span<byte> pixels = _layered.AsSpan(0, width * height * 4);
        pixels.Clear();
        Vector2 origin = new(icon.ViewBox.X, icon.ViewBox.Y);
        bool painted = false;
        foreach (CushtyUI.Imaging.IconLayer layer in icon.Layers)
        {
            // The clip's coverage first, kept apart, as the rasterizer's buffer is the layer's next.
            Clipping clipping = default;
            if (layer.Clip is { } clip)
            {
                if (!rasterizer.Rasterize(clip, scale, out clipping.Left, out clipping.Top))
                {
                    continue;
                }

                clipping.Width = rasterizer.Width;
                clipping.Height = rasterizer.Height;
                if (_clip.Length < clipping.Width * clipping.Height)
                {
                    _clip = new byte[clipping.Width * clipping.Height];
                    _lookupGrowths++;
                }

                rasterizer.Coverage.AsSpan(0, clipping.Width * clipping.Height).CopyTo(_clip);
                clipping.Coverage = _clip;
            }

            if (!rasterizer.Rasterize(layer.Path, scale, out int layerLeft, out int layerTop))
            {
                continue;
            }

            painted = true;
            if (layer is { Gradient: null, Clip: null })
            {
                Span<byte> from = pixels[((((layerTop - top) * width) + (layerLeft - left)) * 4)..];
                PaintSolid(rasterizer, layer.Color, MemoryMarshal.Cast<byte, uint>(from), width);
                continue;
            }

            RectF bounds = layer.Gradient is { InShapeBounds: true } ? layer.Path.Bounds : default;
            for (int row = 0; row < rasterizer.Height; row++)
            {
                for (int column = 0; column < rasterizer.Width; column++)
                {
                    float coverage = rasterizer.Coverage[(row * rasterizer.Width) + column] / 255f;
                    if (layer.Clip != null)
                    {
                        coverage *= clipping.At(layerLeft + column, layerTop + row);
                    }

                    if (coverage <= 0)
                    {
                        continue;
                    }

                    // The pixel's centre in the view box, where a gradient is measured.
                    Vector2 at = (new Vector2(layerLeft + column + 0.5f, layerTop + row + 0.5f) / scale) + origin;
                    ColorF color = LayerColor(layer, at, bounds);
                    float alpha = color.A * coverage;
                    int offset = ((((layerTop - top) + row) * width) + (layerLeft - left) + column) * 4;
                    Span<byte> pixel = pixels.Slice(offset, 4);
                    float under = 1 - alpha;
                    pixel[0] = Over(color.B * alpha, pixel[0], under);
                    pixel[1] = Over(color.G * alpha, pixel[1], under);
                    pixel[2] = Over(color.R * alpha, pixel[2], under);
                    pixel[3] = Over(alpha, pixel[3], under);
                }
            }
        }

        if (!painted)
        {
            return default;
        }

        if (!page.Allocate(width, height, out int x, out int y))
        {
            Clear();
            if (!page.Allocate(width, height, out x, out y))
            {
                throw new InvalidOperationException("Icon did not fit an empty atlas page.");
            }
        }

        page.Blit(pixels, width, height, x, y);
        return new GlyphEntry((ushort)x, (ushort)y, (ushort)width, (ushort)height, (short)left, (short)-top, true);
    }

    private static byte Over(float source, byte below, float under) =>
        (byte)Math.Clamp(MathF.Round((source * 255) + (below * under)), 0, 255);

    // The rasterized shape in one colour over pixels, whose rows are width apart. Pixels covered alike side by side,
    // most of a large shape's, take one colour worked out once, and the four parts of any other are blended together.
    private static void PaintSolid(
        CushtyUI.Imaging.PathRasterizer shape, ColorF color, Span<uint> pixels, int width)
    {
        // At each coverage met so far: how opaque the colour is, what it adds to a pixel (blue, green, red and alpha)
        // and the pixel it makes where nothing is below.
        Span<float> alphas = stackalloc float[256];
        Span<Vector128<float>> adds = stackalloc Vector128<float>[256];
        Span<uint> alone = stackalloc uint[256];
        Vector128<float> parts = Vector128.Create(color.B, color.G, color.R, 1);
        for (int row = 0; row < shape.Height; row++)
        {
            ReadOnlySpan<byte> covered = shape.Coverage.AsSpan(row * shape.Width, shape.Width);
            Span<uint> into = pixels.Slice(row * width, shape.Width);
            int run;
            for (int column = 0; column < covered.Length; column += run)
            {
                byte coverage = covered[column];
                bool single = column + 1 == covered.Length || covered[column + 1] != coverage;
                run = single ? 1 : RunOf(covered[column..]);
                if (coverage == 0)
                {
                    continue;
                }

                float alpha = alphas[coverage];
                if (alpha == 0)
                {
                    alpha = alphas[coverage] = color.A * (coverage / 255f);
                    adds[coverage] = Vector128.Max(parts * alpha * 255, Vector128<float>.Zero);
                    alone[coverage] = Blend(adds[coverage], 0, 0);
                }

                float leave = 1 - alpha;
                if (leave <= 0)
                {
                    into.Slice(column, run).Fill(alone[coverage]);
                    continue;
                }

                foreach (ref uint pixel in into.Slice(column, run))
                {
                    pixel = pixel == 0 ? alone[coverage] : Blend(adds[coverage], pixel, leave);
                }
            }
        }
    }

    // How many bytes from the first are the same as it.
    private static int RunOf(ReadOnlySpan<byte> coverage)
    {
        int run = coverage.IndexOfAnyExcept(coverage[0]);
        return run < 0 ? coverage.Length : run;
    }

    // A colour's part added to what's left of the pixel below it, both premultiplied, as Over does each part of one.
    private static uint Blend(Vector128<float> add, uint below, float leave)
    {
        Vector128<ushort> wide = Vector128.WidenLower(Vector128.CreateScalarUnsafe(below).AsByte());
        Vector128<float> under = Vector128.ConvertToSingle(Vector128.WidenLower(wide).AsInt32());
        Vector128<float> sum = Vector128.MinNative(add + (under * leave), Vector128.Create(255f));
        // A number this large has no room for a fraction: adding it rounds the sum to a whole one, halves to even, in
        // its lowest byte.
        Vector128<byte> whole = (sum + Vector128.Create(RoundsToWhole)).AsByte();
        return Vector128.Shuffle(whole, Vector128.Create((byte)0, 4, 8, 12, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0))
            .AsUInt32()
            .ToScalar();
    }

    private const float RoundsToWhole = 3 << 22;

    private byte[] _clip = [];

    // A layer's clip as rasterized: its coverage, 0 to 1, at a pixel of the icon's raster, none outside its bitmap.
    private ref struct Clipping
    {
        public int Left, Top, Width, Height;
        public ReadOnlySpan<byte> Coverage;

        public readonly float At(int x, int y)
        {
            int column = x - Left, row = y - Top;
            bool outside = column < 0 || row < 0 || column >= Width || row >= Height;
            return outside ? 0 : Coverage[(row * Width) + column] / 255f;
        }
    }

    // A layer's colour at a point of the view box: its own, or its gradient's there, a gradient in bounding-box units
    // measured in the layer's bounds stretched to a unit square, as SVG's is.
    private static ColorF LayerColor(CushtyUI.Imaging.IconLayer layer, Vector2 at, RectF bounds)
    {
        if (layer.Gradient is not { } gradient)
        {
            return layer.Color;
        }

        if (gradient.InShapeBounds)
        {
            Vector2 size = new(MathF.Max(bounds.Width, 1e-6f), MathF.Max(bounds.Height, 1e-6f));
            at = (at - new Vector2(bounds.X, bounds.Y)) / size;
        }

        Vector2 along = gradient.To - gradient.From;
        float length = along.LengthSquared();
        float position = length > 0 ? Math.Clamp(Vector2.Dot(at - gradient.From, along) / length, 0, 1) : 0;
        return new ColorF(
            gradient.Start.R + ((gradient.End.R - gradient.Start.R) * position),
            gradient.Start.G + ((gradient.End.G - gradient.Start.G) * position),
            gradient.Start.B + ((gradient.End.B - gradient.Start.B) * position),
            gradient.Start.A + ((gradient.End.A - gradient.Start.A) * position));
    }

    // The same letters at the same sizes recur across labels and frames. Keep their ready-to-draw geometry
    // together, independent of the pen, ink, clip and motion of each occurrence.
    private const int GlyphSlots = 1024;
    private PreparedGlyph[]? _prepared;

    /// <summary>How often ordinary text needed a fresh box and atlas coordinates (tests).</summary>
    internal int GlyphPreparations { get; private set; }

    internal struct PreparedGlyph
    {
        public uint Glyph;
        public int Font;
        public float PixelSize;
        public int Bin;
        public int Resets;
        public bool Valid;
        public bool Color;
        public float Scale;
        public Vector4 Box;
        public Vector4 Texels;
    }

    /// <summary>
    /// Where a face's letters at a size start in the table, the same for a whole run: faces and sizes are spread over
    /// it, keeping adjacent letters and their bins together.
    /// </summary>
    internal static int PreparedFrom(FontId font, float size) => (int)(size * 31) + (font.Value * 101);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref readonly PreparedGlyph Prepared(int from, FontId font, uint packed, float size, int bin)
    {
        int index = (((from + (int)packed) * SubpixelBins) + bin) & (GlyphSlots - 1);
        PreparedGlyph[] slots = _prepared ??= AllocateSlots();
        ref PreparedGlyph shape = ref slots[index];
        if (shape.Glyph != packed || shape.Font != font.Value || shape.PixelSize != size
            || shape.Bin != bin || shape.Resets != Resets || !shape.Valid)
        {
            Prepare(ref shape, font, packed, size, bin);
        }

        return ref shape;
    }

    private PreparedGlyph[] AllocateSlots()
    {
        _lookupGrowths++;
        return new PreparedGlyph[GlyphSlots];
    }

    private void Prepare(ref PreparedGlyph shape, FontId font, uint packed, float size, int bin)
    {
        GlyphEntry entry = Get(GlyphIds.Font(packed, font), GlyphIds.Glyph(packed), size, bin);
        GlyphPreparations++;
        shape.Glyph = packed;
        shape.Font = font.Value;
        shape.PixelSize = size;
        shape.Bin = bin;
        // Get itself can fill and clear the atlas. Only a clear invalidates old coordinates.
        shape.Resets = Resets;
        shape.Valid = true;
        shape.Color = entry.Color;
        shape.Scale = entry.Scale == 1 ? 0 : entry.Scale;
        shape.Box = new Vector4(entry.Left, -entry.Top, entry.Width, entry.Height) * entry.Scale;
        shape.Texels = new Vector4(entry.X, entry.Y, entry.Width, entry.Height);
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
            float scale = 1;
            bool fits = page.CanEverFit(image.Width, image.Height);
            if (!fits)
            {
                // Larger than the page can ever hold (a huge font size, text zoomed far in): drawn from a raster no
                // bigger than LargestScaled, scaled up to the size asked for, softer than its own size but there.
                // Cached, as every entry is, so it is rasterized once.
                Oversized++;
                fits = TryRasterizeSmaller(font, glyph, key.SizeQ / 64f, page, ref image, out scale);
            }

            entry = fits ? Place(page, image, scale) : default;
        }

        int capacity = _entries.Capacity;
        _entries[key] = entry;
        if (_entries.Capacity != capacity)
        {
            _lookupGrowths++;
        }

        return entry;
    }

    // A glyph again at a size whose raster fits the page's LargestScaled; scale is the size asked for over the size
    // drawn. Outlines don't scale exactly with the size (hinting, a bitmap font's strikes), so it shrinks again if
    // the first try is still too big.
    private bool TryRasterizeSmaller(
        FontId font, uint glyph, float pixelSize, AtlasPage page, ref GlyphImage image, out float scale)
    {
        int largest = page.LargestScaled;
        float size = pixelSize;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            size *= largest / (float)Math.Max(image.Width, image.Height);
            if (!_rasterizer.TryRasterize(font, glyph, size, 0, out image) || image.Width == 0 || image.Height == 0)
            {
                break;
            }

            if (image.Width <= largest && image.Height <= largest && image.Color == (page == Color))
            {
                scale = pixelSize / size;
                return true;
            }
        }

        scale = 1;
        return false;
    }

    private GlyphEntry Place(AtlasPage page, in GlyphImage image, float scale)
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
        return new GlyphEntry((ushort)x, (ushort)y, (ushort)image.Width, (ushort)image.Height,
            (short)image.Left, (short)image.Top, image.Color, scale);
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
