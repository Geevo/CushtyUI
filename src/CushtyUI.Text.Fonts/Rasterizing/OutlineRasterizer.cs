// The folder groups the rasteriser; the namespace is the project's, as the other font code will share it.
#pragma warning disable IDE0130

using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace CushtyUI.Text.Fonts;

/// <summary>
/// The anti-aliased scan converter for glyph outlines, in place of FreeType's "smooth" renderer. This follows
/// FreeType's src/smooth/ftgrays.c step for step (the cells that hold each pixel's area and cover, the line, conic
/// and cubic flattening, the sweep that turns cells into 8-bit coverage, and the bands the glyph is cut into when
/// the pool of cells fills), with ftsmooth.c's rendering of a glyph into a bitmap, the size and position of that
/// bitmap from ft_glyphslot_preset_bitmap (ftobjs.c) and the walk over an outline's contours of
/// FT_Outline_Decompose (ftoutln.c). FreeType is Copyright 2000-2026 David Turner, Robert Wilhelm and Werner
/// Lemberg, and is used here under the FreeType License (https://freetype.org/license.html, LICENSE.TXT in its
/// source): "Portions of this software are copyright The FreeType Project (www.freetype.org). All rights
/// reserved."
/// <para>
/// The variant ported is the one CushtyUI's FreeType compiles on x86-64 and arm64, where FT_INT64 is defined: the
/// straight line is split by the 64-bit cell-crossing walk with reciprocal multiplication (not the scanline
/// version used where there is no 64-bit integer), and a conic is flattened by forward differences scaled by
/// 2^32 (not by repeated halving). Only FT_RENDER_MODE_NORMAL (8-bit grey) is ported: LCD modes are not compiled in
/// CushtyUI's FreeType.
/// </para>
/// <para>
/// The cells are kept differently. FreeType takes them from a pool of 682 and links each row's in order of x, so it
/// searches a row's list at every pixel an edge enters and starts again in narrower bands when the pool is full.
/// Here every pixel of a band has its cell, a place or a row from the next, with a mark for each four an edge has been
/// in, which are swept as vectors. What a cell ends up holding is the same sum either way, so the bytes drawn are.
/// </para>
/// <para>
/// One rasteriser is made and kept: its buffers grow to the largest glyph given it, so rendering allocates
/// nothing once they have. It is not thread safe.
/// </para>
/// </summary>
public sealed partial class OutlineRasterizer
{
    private const int PixelBits = 8;
    private const int OnePixel = 1 << PixelBits;
    private const int PixelMask = OnePixel - 1;

    // One coordinate in 26.6 is four sub-pixel steps of the 8 bits of a pixel the cells work in.
    private const int UpscaleFactor = OnePixel >> 6;

    // A band is as many rows as have their cells among these, so a glyph up to about 125 pixels square is one band. The
    // cells, 8 bytes each, grow to the largest glyph's, and past these only where one row is wider.
    private const int BandCells = 16384;

    // A band is at least this many rows where the cells for them fit in MaxBandCells (4 MB). Each band walks the whole
    // outline again, a curve in up to 65,536 steps, so a glyph thousands of pixels wide in bands of one row each walked
    // it thousands of times. Cells past BandCells are let go once the glyph is done.
    private const int MinBandRows = 32;
    private const int MaxBandCells = 1 << 19;

    // The cells are swept in blocks of this many, two vectors of them, whose coverage is a uint.
    private const int BlockCells = 4;
    private const byte Marked = 1;

    // A row's cells are whole words of marks, read eight blocks at a time.
    private const int WordBlocks = sizeof(ulong);
    private const int WordCells = WordBlocks * BlockCells;

    // FT_Outline_Render turns down an outline with a coordinate this far out.
    private const long FarCoordinate = 0x1000000;

    // ft_glyphslot_preset_bitmap's limits on a bitmap.
    private const long MaxBitmapSide = 0x10000;
    private const long MaxBitmapEdge = 0x1000000;
    private const int PpemLimitFactor = 10;

    // ft_smooth_raster_overlap renders at this many times the size each way, a power of two.
    private const int OverlapScale = 4;
    private const int MaxOverlapWidth = 0x7FFF;

    // From an area, twice a pixel's 256 by 256 for a whole one, to a coverage of 256.
    private const int CoverageShift = (PixelBits * 2) + 1 - 8;
    private const int EvenOddBit = 8;

    // What the edges crossing a pixel leave in it. Both wrap as the 32-bit ints of the original do.
    private struct Cell
    {
        public int Cover;
        public int Area;
    }

    // A block's cells: the first two's covers and areas in turn, then the other two's.
    private readonly record struct CellBlock(Vector128<int> First, Vector128<int> Second);

    private struct Vec(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    // The band's cells, a row after another of whole words, and a row for a point on the band's top edge; then a cell
    // for each row for what lies left of the box, and one, which nothing reads, for what lies above, below and right of
    // it. All but that one are zero between bands.
    private Cell[] _cells = [];

    // A mark for each block an edge has been in.
    private byte[] _marks = [];
    private readonly Vec[] _bezier = new Vec[(16 * 3) + 1];
    private byte[] _pixels = new byte[4096];

    // A row of an overlap rendering, before it is averaged down.
    private byte[] _samples = [];

    // The box the conversion covers, and the band of its rows being converted.
    private int _width;
    private int _rows;
    private int _minEy;
    private int _maxEy;
    private int _bandRows;
    private int _rowCells;
    private int _leftCells;
    private int _outsideCell;

    // Where the pen is: its cell, and its position in the cells' 24.8.
    private int _cell;
    private int _x;
    private int _y;

    // Whether some of the outline may lie outside the box. Where none does, a row's last block writes nothing past it.
    private bool _cropped;

    // From the outline's coordinates to the box's: times the scale, then moved.
    private int _scale;
    private int _shiftX;
    private int _shiftY;

    /// <summary>
    /// Renders an outline as FT_Render_Glyph does in FT_RENDER_MODE_NORMAL: the bitmap just big enough for it,
    /// its position and its coverage.
    /// </summary>
    /// <param name="outline">The scaled outline.</param>
    /// <param name="ppem">
    /// The pixels per em the outline was scaled to, as the size of its face says: FreeType refuses a bitmap more than
    /// ten times as wide or tall. Negative for no such limit.
    /// </param>
    /// <param name="bitmap">The rendering, valid until this rasteriser renders again; empty on an error.</param>
    public RasterError Render(scoped in OutlineSpans outline, int ppem, out GlyphBitmap bitmap)
    {
        bitmap = default;
        if (!HasSizes(outline))
        {
            return RasterError.InvalidArgument;
        }

        MeasureBox(outline.Points, out long xMin, out long yMin, out long xMax, out long yMax);

        // ft_glyphslot_preset_bitmap: whole pixels around the outline's box.
        long left = (xMin >> 6) + ((xMin & 63) >> 6);
        long bottom = (yMin >> 6) + ((yMin & 63) >> 6);
        long right = (xMax >> 6) + (((xMax & 63) + 63) >> 6);
        long top = (yMax >> 6) + (((yMax & 63) + 63) >> 6);
        long width = right - left;
        long rows = top - bottom;

        bool tooLarge = width >= MaxBitmapSide || rows >= MaxBitmapSide
            || left < -MaxBitmapEdge || right >= MaxBitmapEdge
            || bottom < -MaxBitmapEdge || top >= MaxBitmapEdge
            || (ppem >= 0 && (width > ((long)PpemLimitFactor * ppem) || rows > ((long)PpemLimitFactor * ppem)));
        if (tooLarge)
        {
            return RasterError.RasterOverflow;
        }

        if (width == 0 || rows == 0)
        {
            bitmap = new GlyphBitmap((int)left, (int)top, (int)width, (int)rows, default);
            return RasterError.None;
        }

        // FreeType allocates up to 4 GB for one; an array here holds 2 GB less one.
        if ((width * rows) > int.MaxValue)
        {
            return RasterError.RasterOverflow;
        }

        int pixelCount = (int)(width * rows);
        if (_pixels.Length < (pixelCount + BlockCells))
        {
            _pixels = new byte[Math.Max(pixelCount + BlockCells, _pixels.Length * 2)];
        }

        Span<byte> pixels = _pixels.AsSpan(0, pixelCount);
        pixels.Clear();

        // The outline is moved so the bitmap's bottom left is the origin of the rasteriser.
        _cropped = false;
        _scale = 1;
        _shiftX = (int)(64 * -left);
        _shiftY = (int)(64 * -bottom);
        RasterError error = outline.Overlap
            ? RenderOverlap(outline, pixels, (int)width, (int)rows)
            : RasterRender(outline, _pixels, (int)width, (int)width, (int)rows);
        if (error == RasterError.None)
        {
            bitmap = new GlyphBitmap((int)left, (int)top, (int)width, (int)rows, pixels);
        }

        return error;
    }

    /// <summary>
    /// Renders an outline into a bitmap of the caller's, as FT_Outline_Get_Bitmap does for 8-bit grey: the outline's
    /// own coordinates are in pixels from the bitmap's bottom left, and what's outside it is cut off. Coverage is
    /// written over what is there only where the outline has any, so the caller clears the target first.
    /// </summary>
    /// <param name="outline">The outline; its overlap flag is not used here, as FreeType's isn't.</param>
    /// <param name="width">Pixels across.</param>
    /// <param name="rows">Pixels down.</param>
    /// <param name="target">The bitmap, the top row first.</param>
    /// <param name="pitch">Bytes from one row to the next, at least <paramref name="width"/>.</param>
    public RasterError RenderInto(in OutlineSpans outline, int width, int rows, Span<byte> target, int pitch)
    {
        if (!HasSizes(outline))
        {
            return RasterError.InvalidArgument;
        }

        MeasureBox(outline.Points, out long xMin, out long yMin, out long xMax, out long yMax);
        if (xMin < -FarCoordinate || yMin < -FarCoordinate || xMax > FarCoordinate || yMax > FarCoordinate)
        {
            return RasterError.InvalidOutline;
        }

        bool sized = width > 0 && rows > 0;
        if (sized && (pitch < width || target.Length < (((long)(rows - 1) * pitch) + width)))
        {
            return RasterError.InvalidArgument;
        }

        _cropped = true;
        _scale = 1;
        _shiftX = 0;
        _shiftY = 0;
        return RasterRender(outline, target, pitch, width, rows);
    }

    // An outline's counts are 16-bit in FreeType, and each point has a tag.
    private static bool HasSizes(in OutlineSpans outline)
    {
        int pointCount = outline.Points.Length;
        return outline.Tags.Length >= pointCount && pointCount <= ushort.MaxValue
            && outline.ContourEnds.Length <= ushort.MaxValue;
    }

    // FT_Outline_Get_CBox, two points to a vector.
    private static void MeasureBox(
        ReadOnlySpan<OutlinePoint> points, out long xMin, out long yMin, out long xMax, out long yMax)
    {
        if (points.IsEmpty)
        {
            xMin = 0;
            yMin = 0;
            xMax = 0;
            yMax = 0;
            return;
        }

        Vector128<int> least = Vector128.Create(points[0].X, points[0].Y, points[0].X, points[0].Y);
        Vector128<int> greatest = least;
        foreach (Vector128<int> pair in MemoryMarshal.Cast<OutlinePoint, Vector128<int>>(points))
        {
            least = Vector128.Min(least, pair);
            greatest = Vector128.Max(greatest, pair);
        }

        // The last point, which an odd count leaves out of the pairs.
        OutlinePoint last = points[^1];
        xMin = Math.Min(Math.Min(least[0], least[2]), last.X);
        yMin = Math.Min(Math.Min(least[1], least[3]), last.Y);
        xMax = Math.Max(Math.Max(greatest[0], greatest[2]), last.X);
        yMax = Math.Max(Math.Max(greatest[1], greatest[3]), last.Y);
    }

    // ft_smooth_raster_overlap: the outline at four times the size, its rows averaged down into the bitmap.
    private RasterError RenderOverlap(in OutlineSpans outline, Span<byte> pixels, int width, int rows)
    {
        int sampleWidth = width * OverlapScale;
        if (sampleWidth > MaxOverlapWidth)
        {
            return RasterError.RasterOverflow;
        }

        if (_samples.Length < sampleWidth)
        {
            _samples = new byte[Math.Max(sampleWidth, _samples.Length * 2)];
        }

        _scale = OverlapScale;
        _shiftX *= OverlapScale;
        _shiftY *= OverlapScale;
        return RasterRender(outline, pixels, width, sampleWidth, rows * OverlapScale);
    }

    // gray_raster_render: checks the outline and the target, then converts it. For an overlap rendering the width and
    // the rows are the scaled ones and the target the bitmap they are averaged down into.
    private RasterError RasterRender(in OutlineSpans outline, Span<byte> target, int pitch, int width, int rows)
    {
        if (outline.Points.IsEmpty || outline.ContourEnds.IsEmpty)
        {
            return RasterError.None;
        }

        if (outline.Points.Length != (outline.ContourEnds[^1] + 1))
        {
            return RasterError.InvalidOutline;
        }

        if (width <= 0 || rows <= 0)
        {
            return RasterError.None;
        }

        _width = width;
        _rows = rows;
        return Convert(outline, target, pitch);
    }

    // gray_convert_glyph: the box in bands of the rows whose cells there is room for.
    private RasterError Convert(in OutlineSpans outline, Span<byte> target, int pitch)
    {
        _rowCells = (_width + WordCells) / WordCells * WordCells;
        int leastRows = Math.Clamp(MaxBandCells / _rowCells, 1, MinBandRows);
        int bandRows = Math.Min(Math.Max(BandCells / _rowCells, leastRows), _rows);
        _leftCells = (bandRows + 1) * _rowCells;
        int cellCount = _leftCells + bandRows + 1;
        if (_cells.Length < cellCount)
        {
            _cells = new Cell[Math.Max(cellCount, Math.Min(_cells.Length * 2, BandCells))];
            _marks = new byte[(_cells.Length / BlockCells) + 1];
        }

        _outsideCell = _cells.Length - 1;
        for (_minEy = 0; _minEy < _rows; _minEy = _maxEy)
        {
            _maxEy = Math.Min(_minEy + bandRows, _rows);
            _bandRows = _maxEy - _minEy;
            RasterError error = Decompose(outline);
            if (error != RasterError.None)
            {
                Array.Clear(_cells);
                Array.Clear(_marks);
                LetGoOfLargeCells();
                return error;
            }

            Sweep(target, pitch, outline.EvenOddFill);
        }

        LetGoOfLargeCells();
        return RasterError.None;
    }

    // A glyph far wider than text's leaves cells that no other needs; the next such glyph makes its own.
    private void LetGoOfLargeCells()
    {
        if (_cells.Length > BandCells * 16)
        {
            _cells = [];
            _marks = [];
        }
    }

    // gray_sweep and gray_sweep_direct: each row's cells, left to right, into coverage.
    private void Sweep(Span<byte> target, int pitch, bool evenOdd)
    {
        int rowBlocks = _rowCells / BlockCells;
        for (int row = 0; row < _bandRows; row++)
        {
            Span<CellBlock> blocks = MemoryMarshal.Cast<Cell, CellBlock>(_cells.AsSpan(row * _rowCells, _rowCells));
            Span<ulong> marks = MemoryMarshal.Cast<byte, ulong>(_marks.AsSpan(row * rowBlocks, rowBlocks));
            ref Cell left = ref _cells[_leftCells + row];
            int y = _minEy + row;
            if (_scale == 1)
            {
                Span<byte> line = target[((_rows - 1 - y) * pitch)..];
                SweepRow(blocks, marks, left.Cover, _cropped ? line[.._width] : line, evenOdd);
            }
            else
            {
                Span<byte> samples = _samples.AsSpan(0, _width);
                samples.Clear();
                SweepRow(blocks, marks, left.Cover, samples, evenOdd);
                AverageDown(samples, target.Slice(((_rows - 1 - y) / OverlapScale) * pitch, _width / OverlapScale));
            }

            left = default;
        }

        // What points on the band's top edge left is the next band's, which finds it again.
        _cells.AsSpan(_bandRows * _rowCells, _rowCells).Clear();
        _marks.AsSpan(_bandRows * rowBlocks, rowBlocks).Clear();
    }

    // One row: the cover of the edges so far, less what the edges in a pixel leave of it uncovered, and where no edge
    // has been a run of that cover. Pixels the outline doesn't reach are left as they were, and the row's cells and
    // marks left zero.
    private static void SweepRow(
        Span<CellBlock> blocks, Span<ulong> marks, int leftCover, Span<byte> line, bool evenOdd)
    {
        int cover = leftCover * (OnePixel * 2);
        int swept = 0;
        for (int word = 0; word < marks.Length; word++)
        {
            ulong marked = marks[word];
            marks[word] = 0;
            while (marked != 0)
            {
                // The lowest mark's byte is the next block along.
                int block = (word * WordBlocks) + (BitOperations.TrailingZeroCount(marked) / 8);
                marked &= marked - 1;
                if (block > swept && cover != 0)
                {
                    FillRun(line, swept, block, cover, evenOdd);
                }

                int x = Math.Min(block * BlockCells, line.Length);
                cover = SweepBlock(ref blocks[block], cover, line[x..], evenOdd);
                swept = block + 1;
            }
        }

        if (cover != 0)
        {
            FillRun(line, swept, blocks.Length, cover, evenOdd);
        }
    }

    // The pixels of the blocks from one up to another, as many as the line has, which no edge has been in.
    private static void FillRun(Span<byte> line, int fromBlock, int toBlock, int cover, bool evenOdd)
    {
        int start = Math.Min(fromBlock * BlockCells, line.Length);
        int end = Math.Min(toBlock * BlockCells, line.Length);
        line[start..end].Fill(Coverage(cover, evenOdd));
    }

    // A block's pixels, as many as the line has left, from the cover of the edges before them. Gives that with theirs
    // added, and leaves the cells zero.
    private static int SweepBlock(ref CellBlock cells, int cover, Span<byte> line, bool evenOdd)
    {
        Vector128<int> covers = Vector128.Narrow(cells.First.AsInt64(), cells.Second.AsInt64());
        Vector128<int> areas = Vector128.Narrow(cells.First.AsInt64() >>> 32, cells.Second.AsInt64() >>> 32);
        cells = default;

        // Each pixel's cover is its own and those of the pixels before it.
        covers <<= PixelBits + 1;
        covers += Vector128.Shuffle(covers, Vector128.Create(-1, 0, 1, 2));
        covers += Vector128.Shuffle(covers, Vector128.Create(-1, -1, 0, 1));
        covers += Vector128.Create(cover);
        areas = covers - areas;

        // FT_FILL_RULE, as Coverage has it.
        Vector128<int> coverage = areas >> CoverageShift;
        coverage ^= evenOdd ? (coverage << (31 - EvenOddBit)) >> 31 : coverage >> 31;
        coverage &= Vector128.Create(evenOdd ? byte.MaxValue : int.MaxValue);
        Vector128<short> held = Vector128.Min(
            Vector128.NarrowWithSaturation(coverage, coverage), Vector128.Create((short)byte.MaxValue));
        uint pixels = Bytes(held);

        // Every bit of the pixels with no area, which keep what they have.
        Vector128<int> empty = Vector128.Equals(areas, Vector128<int>.Zero);
        uint untouched = Bytes(Vector128.NarrowWithSaturation(empty, empty));
        if (line.Length >= BlockCells)
        {
            MemoryMarshal.Write(line, pixels | (MemoryMarshal.Read<uint>(line) & untouched));
            return covers[3];
        }

        for (int x = 0; x < line.Length; x++)
        {
            line[x] = (byte)(pixels | (line[x] & untouched));
            pixels >>= 8;
            untouched >>= 8;
        }

        return covers[3];
    }

    // FT_FILL_RULE: an area as a coverage byte. By the even-odd rule every other 256 counts down, and by the other an
    // area is negative where the outline winds the other way and more than 255 is held at it.
    private static byte Coverage(int area, bool evenOdd)
    {
        int coverage = area >> CoverageShift;
        if (evenOdd)
        {
            return unchecked((byte)(coverage ^ ((coverage << (31 - EvenOddBit)) >> 31)));
        }

        return (byte)Math.Min(coverage ^ (coverage >> 31), byte.MaxValue);
    }

    // The low bytes of the first four shorts.
    private static uint Bytes(Vector128<short> shorts) => Vector128.Narrow(shorts, shorts).AsUInt32()[0];

    // ft_smooth_overlap_spans: a pixel is the sum of its sixteen samples, each worth a sixteenth, with a total of 256
    // held at 255.
    private static void AverageDown(ReadOnlySpan<byte> samples, Span<byte> line)
    {
        for (int x = 0; x < samples.Length; x++)
        {
            const int SamplesPerPixel = OverlapScale * OverlapScale;
            ref byte pixel = ref line[x / OverlapScale];
            int sum = pixel + ((samples[x] + (SamplesPerPixel / 2)) / SamplesPerPixel);
            pixel = (byte)(sum - (sum >> 8));
        }
    }

    private Vec Point(in OutlinePoint point) => new((point.X * _scale) + _shiftX, (point.Y * _scale) + _shiftY);

    // FT_Outline_Decompose, with gray_move_to, gray_line_to, gray_conic_to and gray_cubic_to as its callbacks.
    private RasterError Decompose(in OutlineSpans outline)
    {
        int first = 0;
        foreach (int last in outline.ContourEnds)
        {
            if (last < first || last >= outline.Points.Length)
            {
                return RasterError.InvalidOutline;
            }

            int count = last + 1 - first;
            RasterError error = DecomposeContour(outline.Points.Slice(first, count), outline.Tags.Slice(first, count));
            if (error != RasterError.None)
            {
                return error;
            }

            first = last + 1;
        }

        return RasterError.None;
    }

    // One contour: its start, then lines, conics and cubics, and the closing of it.
    private RasterError DecomposeContour(ReadOnlySpan<OutlinePoint> points, ReadOnlySpan<byte> tags)
    {
        Vec start = Point(points[0]);
        int point = 1;
        switch (tags[0] & 3)
        {
            case OutlineTag.Cubic:
                // A contour cannot start with a cubic control point.
                return RasterError.InvalidOutline;

            case OutlineTag.Conic:
                // Start at the last point if it is on the curve, else at the middle of the two, and come to the
                // control point after it.
                Vec last = Point(points[^1]);
                point = 0;
                if ((tags[^1] & 3) == OutlineTag.OnCurve)
                {
                    start = last;
                    points = points[..^1];
                }
                else
                {
                    start = Middle(start, last);
                }

                break;
        }

        MoveTo(start);
        while (point < points.Length)
        {
            Vec next = Point(points[point]);
            int tag = tags[point] & 3;
            point++;
            if (tag == OutlineTag.OnCurve)
            {
                LineTo(next);
                continue;
            }

            if (tag == OutlineTag.Conic)
            {
                if (!ConicsTo(next, start, points, tags, ref point))
                {
                    return RasterError.InvalidOutline;
                }

                continue;
            }

            if (point >= points.Length || (tags[point] & 3) != OutlineTag.Cubic)
            {
                return RasterError.InvalidOutline;
            }

            Vec second = Point(points[point]);
            point++;
            Vec end = point < points.Length ? Point(points[point]) : start;
            point++;
            CubicTo(next, second, end);
        }

        // Close the contour with a line segment, which after a curve that ended at the start is nothing.
        LineTo(start);
        return RasterError.None;
    }

    // The conics from a control point to the next point on the curve, with one halfway between two control points
    // that follow each other, or to the contour's start where there is none. False for a cubic control point.
    private bool ConicsTo(
        Vec control, Vec start, ReadOnlySpan<OutlinePoint> points, ReadOnlySpan<byte> tags, ref int point)
    {
        while (point < points.Length)
        {
            Vec next = Point(points[point]);
            int tag = tags[point] & 3;
            point++;
            if (tag == OutlineTag.OnCurve)
            {
                ConicTo(control, next);
                return true;
            }

            if (tag != OutlineTag.Conic)
            {
                return false;
            }

            ConicTo(control, Middle(control, next));
            control = next;
        }

        ConicTo(control, start);
        return true;
    }

    private static Vec Middle(Vec first, Vec second) => new((first.X + second.X) / 2, (first.Y + second.Y) / 2);
}
