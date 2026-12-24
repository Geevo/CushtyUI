using CushtyUI.Text.Fonts.Tables;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// One glyph's outline in font units, as <see cref="FontFace.LoadGlyph"/> leaves it: contours of points, each on
/// or off the curve, with the glyph's advance and bearings. The caller owns it and hands the same one to each load,
/// so once its arrays have grown to the largest glyph read, loading allocates nothing.
/// </summary>
public sealed class FontGlyphOutline
{
    // A composite glyph nests at most this deep, as in FreeType.
    internal const int MaximumDepth = 100;

    private long[] _x = new long[64];
    private long[] _y = new long[64];
    private byte[] _tags = new byte[64];
    private ushort[] _contourEnds = new ushort[16];

    internal int PointCount;
    internal int ContourCount;

    // The composite glyphs being loaded, outermost first, so one that contains itself is refused.
    internal readonly int[] Ancestors = new int[MaximumDepth + 1];

    // Components loaded for the glyph so far, against the port's own limit.
    internal int ComponentsLoaded;

    private GlyphVariationScratch? _variationScratch;

    /// <summary>The points' x coordinates, in font units, the glyph's origin at 0.</summary>
    public ReadOnlySpan<long> X => _x.AsSpan(0, PointCount);

    /// <summary>The points' y coordinates, in font units.</summary>
    public ReadOnlySpan<long> Y => _y.AsSpan(0, PointCount);

    /// <summary>
    /// Each point's tag, as FreeType's: 1 for a point on the curve, 0 for a TrueType glyph's quadratic control
    /// point, 2 for a CFF glyph's cubic one, which come in pairs.
    /// </summary>
    public ReadOnlySpan<byte> Tags => _tags.AsSpan(0, PointCount);

    /// <summary>The index of each contour's last point.</summary>
    public ReadOnlySpan<ushort> ContourEnds => _contourEnds.AsSpan(0, ContourCount);

    /// <summary>The number of points.</summary>
    public int Points => PointCount;

    /// <summary>The number of contours.</summary>
    public int Contours => ContourCount;

    /// <summary>The advance width the outline's phantom points give, in font units.</summary>
    public long HorizontalAdvance { get; internal set; }

    /// <summary>The advance width hmtx gives the glyph asked for, before a component's metrics are used.</summary>
    public long LinearHorizontalAdvance { get; internal set; }

    /// <summary>The left edge of the outline's bounding box: its left side bearing.</summary>
    public long BearingX { get; internal set; }

    /// <summary>The top of the outline's bounding box.</summary>
    public long BearingY { get; internal set; }

    /// <summary>The width of the outline's bounding box.</summary>
    public long Width { get; internal set; }

    /// <summary>The height of the outline's bounding box.</summary>
    public long Height { get; internal set; }

    /// <summary>
    /// Whether the glyph says its contours overlap, as FreeType's FT_OUTLINE_OVERLAP: a simple glyph's first point
    /// flag or a composite's first component flag, so a renderer draws it without filling the overlap twice.
    /// </summary>
    public bool Overlap { get; internal set; }

    /// <summary>Empties the outline, keeping its arrays.</summary>
    internal void Clear()
    {
        PointCount = 0;
        ContourCount = 0;
        ComponentsLoaded = 0;
        HorizontalAdvance = 0;
        LinearHorizontalAdvance = 0;
        BearingX = 0;
        BearingY = 0;
        Width = 0;
        Height = 0;
        Overlap = false;
    }

    internal Span<long> WritableX => _x;

    internal Span<long> WritableY => _y;

    internal Span<byte> WritableTags => _tags;

    internal Span<ushort> WritableContourEnds => _contourEnds;

    /// <summary>What varying a glyph works in, made the first time a glyph is loaded varied.</summary>
    internal GlyphVariationScratch VariationScratch => _variationScratch ??= new GlyphVariationScratch();

    /// <summary>Room for <paramref name="points"/> points and <paramref name="contours"/> contours in all.</summary>
    internal void Reserve(int points, int contours)
    {
        if (points > _x.Length)
        {
            int length = Math.Max(points, _x.Length * 2);
            Array.Resize(ref _x, length);
            Array.Resize(ref _y, length);
            Array.Resize(ref _tags, length);
        }

        if (contours > _contourEnds.Length)
        {
            Array.Resize(ref _contourEnds, Math.Max(contours, _contourEnds.Length * 2));
        }
    }
}
