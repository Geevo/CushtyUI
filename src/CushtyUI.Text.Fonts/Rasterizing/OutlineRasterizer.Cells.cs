// The folder groups the rasteriser; the namespace is the project's, as the other font code will share it.
#pragma warning disable IDE0130

namespace CushtyUI.Text.Fonts;

// The cells: where a flattened outline's edges leave their area and cover (ftgrays.c's gray_set_cell,
// gray_render_line, gray_render_conic and gray_render_cubic). Coordinates here are the 24.8 the cells work in; the
// largest an outline may have, 0x1000000 in 26.6, is 2^26 of them, so they and their sums are ints where FreeType's
// TPos is a long.
public sealed partial class OutlineRasterizer
{
    private static int Trunc(int position)
    {
        return position >> PixelBits;
    }

    private static int Fract(int position)
    {
        return position & PixelMask;
    }

    private static int Upscale(int coordinate)
    {
        return coordinate * UpscaleFactor;
    }

    // FT_UDIVPREP: the reciprocal that stands in for divisions by a line's extent.
    private static ulong Reciprocal(int extent)
    {
        return uint.MaxValue / (uint)extent;
    }

    // FT_UDIV: a value times a reciprocal, shifted down, as the division it replaces.
    private static int ReciprocalDivide(long value, ulong reciprocal)
    {
        return unchecked((int)(((ulong)value * reciprocal) >> 32));
    }

    // gray_set_cell: the cell later edges leave their area in, its block marked. What's left of the box goes in the
    // row's cell for that, which the sweep reads for its cover alone, and what's right of it or outside the band in a
    // cell nothing reads.
    private int EnterCell(int ex, int ey)
    {
        int row = ey - _minEy;
        if (HasCell(ex, ey))
        {
            int cell = (row * _rowCells) + ex;
            _marks[cell / BlockCells] = Marked;
            return cell;
        }

        return ex < 0 && (uint)row < (uint)_bandRows ? _leftCells + row : _outsideCell;
    }

    // Whether a pixel has a cell of its own: one in the box and the band, or just past their right and top edges.
    private bool HasCell(int ex, int ey) => (uint)ex <= (uint)_width && (uint)(ey - _minEy) <= (uint)_bandRows;

    // FT_INTEGRATE.
    private static void Integrate(ref Cell cell, int cover, int fraction)
    {
        cell.Cover = unchecked(cell.Cover + cover);
        cell.Area = unchecked(cell.Area + (cover * fraction));
    }

    private void MoveTo(Vec to)
    {
        _x = Upscale(to.X);
        _y = Upscale(to.Y);
        _cell = EnterCell(Trunc(_x), Trunc(_y));
    }

    private void LineTo(Vec to)
    {
        RenderLine(Upscale(to.X), Upscale(to.Y));
    }

    // gray_render_line (the FT_INT64 one): a straight line from the current point as the cells it crosses.
    private void RenderLine(int toX, int toY)
    {
        int ex1 = Trunc(_x);
        int ey1 = Trunc(_y);
        int ex2 = Trunc(toX);
        int ey2 = Trunc(toY);
        if (ex1 == ex2 && ey1 == ey2)
        {
            Integrate(ref _cells[_cell], toY - _y, Fract(_x) + Fract(toX));
        }
        else if ((ey1 <= _maxEy || ey2 <= _maxEy) && (ey1 >= _minEy || ey2 >= _minEy))
        {
            // Any line with some of it in the band's rows or on their top edge.
            if (toY == _y)
            {
                _cell = EnterCell(ex2, ey2);
            }
            else if (toX == _x)
            {
                CrossRows(toY);
            }
            else
            {
                CrossCells(toX, toY);
            }
        }

        _x = toX;
        _y = toY;
    }

    // A vertical line from one row to another. What it leaves above and below the band is nothing, so it starts and
    // stops at the band's edges, or at the row on its top edge, which a later line may go on from.
    private void CrossRows(int toY)
    {
        int ex = Trunc(_x);
        int ey = Trunc(_y);
        int ey2 = Trunc(toY);
        int twiceX = Fract(_x) * 2;
        int step = Direction(ey2 - ey);
        int leaveY = step > 0 ? OnePixel : 0;
        int enterY = OnePixel - leaveY;
        int fy = Fract(_y);
        int row = Math.Clamp(ey, _minEy, _maxEy);
        int lastRow = Math.Clamp(ey2, _minEy, _maxEy);
        if (row != ey)
        {
            fy = enterY;
        }

        int cell = EnterCell(ex, row);
        bool inside = HasCell(ex, row);
        int stepRow = step * _rowCells;
        Cell[] cells = _cells;
        byte[] marks = _marks;
        while (row != lastRow)
        {
            Integrate(ref cells[cell], leaveY - fy, twiceX);
            fy = enterY;
            row += step;
            if (inside)
            {
                cell += stepRow;
                marks[cell / BlockCells] = Marked;
            }
            else
            {
                cell = EnterCell(ex, row);
            }
        }

        if (lastRow == ey2)
        {
            Integrate(ref cells[cell], Fract(toY) - fy, twiceX);
            _cell = cell;
        }
        else
        {
            // On past the band: through the rest of the last row, which counts only if it is the bottom one.
            Integrate(ref cells[cell], leaveY - fy, twiceX);
            _cell = EnterCell(ex, ey2);
        }
    }

    // Any other line from one cell to another. FreeType asks at each cell which of its four sides
    // the line leaves by. A line keeps its direction, so it can only leave by the side it heads for across or the one
    // it heads for up or down, and lead says which: the distance across to the one times the line's height, less the
    // distance to the other times its width, in the cell's 256ths. A line through the very corner leaves by the side,
    // but for one going up and left, as in FreeType. From one cell with its own to another, every cell between has
    // its own too, a place or a row away.
    private void CrossCells(int toX, int toY)
    {
        int ex = Trunc(_x);
        int ey = Trunc(_y);
        int ex2 = Trunc(toX);
        int ey2 = Trunc(toY);
        int dx = toX - _x;
        int dy = toY - _y;
        int stepX = Direction(dx);
        int stepY = Direction(dy);
        int leaveX = stepX > 0 ? OnePixel : 0;
        int leaveY = stepY > 0 ? OnePixel : 0;
        int width = FixedMath.Abs(dx);
        int height = FixedMath.Abs(dy);
        long widthPixel = (long)width * OnePixel;
        long heightPixel = (long)height * OnePixel;
        ulong widthReciprocal = ex != ex2 ? Reciprocal(width) : 0;
        ulong heightReciprocal = ey != ey2 ? Reciprocal(height) : 0;

        // Where the line meets the side or the edge, times its width or its height, is this and lead.
        long sideOffset = stepY > 0 ? widthPixel : 0;
        long edgeOffset = stepX > 0 ? heightPixel : 0;
        int fx = Fract(_x);
        int fy = Fract(_y);
        long lead = ((long)((leaveX - fx) * stepX) * height) - ((long)((leaveY - fy) * stepY) * width);
        int cornerLead = stepY > stepX ? 0 : 1;
        bool inside = HasCell(ex, ey) && HasCell(ex2, ey2);
        int stepRow = stepY * _rowCells;
        int cell = _cell;
        Cell[] cells = _cells;
        byte[] marks = _marks;
        do
        {
            ref Cell left = ref cells[cell];
            if (lead < cornerLead)
            {
                int sideY = ReciprocalDivide(sideOffset + (lead * stepY), widthReciprocal);
                Integrate(ref left, sideY - fy, fx + leaveX);
                fx = OnePixel - leaveX;
                fy = sideY;
                lead += heightPixel;
                ex += stepX;
                cell += stepX;
            }
            else
            {
                int edgeX = ReciprocalDivide(edgeOffset - (lead * stepX), heightReciprocal);
                Integrate(ref left, leaveY - fy, fx + edgeX);
                fx = edgeX;
                fy = OnePixel - leaveY;
                lead -= widthPixel;
                ey += stepY;
                cell += stepRow;
            }

            if (inside)
            {
                marks[cell / BlockCells] = Marked;
            }
            else
            {
                cell = EnterCell(ex, ey);
            }
        }
        while (ex != ex2 || ey != ey2);

        _cell = cell;
        Integrate(ref cells[cell], Fract(toY) - fy, fx + Fract(toX));
    }

    // Whether a cubic piece's four points are all above the band and its top edge, or all below it.
    private bool OutsideBand(ReadOnlySpan<Vec> piece)
    {
        bool above = true;
        bool below = true;
        for (int point = 0; point < 4; point++)
        {
            int row = Trunc(piece[point].Y);
            above &= row > _maxEy;
            below &= row < _minEy;
        }

        return above || below;
    }

    // 1 for a positive extent, -1 for a negative one.
    private static int Direction(int extent) => (extent >> 31) | 1;

    // gray_render_conic (the FT_INT64 one): forward differences on values scaled by 2^32, in as many equal steps in
    // the curve's parameter as halve its distance from the chord down to a quarter of a pixel.
    private void ConicTo(Vec control, Vec to)
    {
        int p0x = _x;
        int p0y = _y;
        int p1x = Upscale(control.X);
        int p1y = Upscale(control.Y);
        int p2x = Upscale(to.X);
        int p2y = Upscale(to.Y);

        // Short-cut the arc that is wholly above or below the band.
        bool above = Trunc(p0y) > _maxEy && Trunc(p1y) > _maxEy && Trunc(p2y) > _maxEy;
        bool below = Trunc(p0y) < _minEy && Trunc(p1y) < _minEy && Trunc(p2y) < _minEy;
        if (above || below)
        {
            _x = p2x;
            _y = p2y;
            return;
        }

        int bx = p1x - p0x;
        int by = p1y - p0y;
        int ax = p2x - p1x - bx;
        int ay = p2y - p1y - by;

        int deviation = Math.Max(FixedMath.Abs(ax), FixedMath.Abs(ay));
        if (deviation <= (OnePixel / 4))
        {
            RenderLine(p2x, p2y);
            return;
        }

        // Each bisection reduces the deviation exactly four-fold.
        int shift = 16;
        do
        {
            deviation >>= 2;
            shift--;
        }
        while (deviation > (OnePixel / 4));

        uint count = 0x10000U >> shift;

        long rx = (long)ax << (shift + shift);
        long ry = (long)ay << (shift + shift);
        long qx = ((long)bx << (shift + 17)) + rx;
        long qy = ((long)by << (shift + 17)) + ry;
        rx *= 2;
        ry *= 2;
        long px = (long)p0x << 32;
        long py = (long)p0y << 32;

        do
        {
            px += qx;
            py += qy;
            qx += rx;
            qy += ry;
            RenderLine((int)(px >> 32), (int)(py >> 32));
            count--;
        }
        while (count != 0);
    }

    // gray_split_cubic: the arc at base[0..3] as two, the second ending at base[6].
    private static void SplitCubic(Span<Vec> arc)
    {
        arc[6].X = arc[3].X;
        int left = arc[0].X + arc[1].X;
        int middle = arc[1].X + arc[2].X;
        int right = arc[2].X + arc[3].X;
        arc[5].X = right >> 1;
        right += middle;
        arc[4].X = right >> 2;
        arc[1].X = left >> 1;
        left += middle;
        arc[2].X = left >> 2;
        arc[3].X = (left + right) >> 3;

        arc[6].Y = arc[3].Y;
        left = arc[0].Y + arc[1].Y;
        middle = arc[1].Y + arc[2].Y;
        right = arc[2].Y + arc[3].Y;
        arc[5].Y = right >> 1;
        right += middle;
        arc[4].Y = right >> 2;
        arc[1].Y = left >> 1;
        left += middle;
        arc[2].Y = left >> 2;
        arc[3].Y = (left + right) >> 3;
    }

    // gray_render_cubic: binary splits until each piece's control points are within half a pixel of the chord's
    // trisection points, then a line. The stack holds the pieces still to do, the last first.
    private void CubicTo(Vec control1, Vec control2, Vec to)
    {
        Span<Vec> stack = _bezier;
        stack[0] = new Vec(Upscale(to.X), Upscale(to.Y));
        stack[1] = new Vec(Upscale(control2.X), Upscale(control2.Y));
        stack[2] = new Vec(Upscale(control1.X), Upscale(control1.Y));
        stack[3] = new Vec(_x, _y);

        int arc = 0;
        while (true)
        {
            Span<Vec> current = stack[arc..];

            // A piece wholly above or below the band, as its control points are, leaves nothing in it: its lines
            // would only move the current point to its end. Splitting it further would find the same.
            if (OutsideBand(current))
            {
                _x = current[0].X;
                _y = current[0].Y;
                if (arc == 0)
                {
                    return;
                }

                arc -= 3;
                continue;
            }

            bool flat = Math.Abs((2 * current[0].X) - (3 * current[1].X) + current[3].X) <= (OnePixel / 2)
                && Math.Abs((2 * current[0].Y) - (3 * current[1].Y) + current[3].Y) <= (OnePixel / 2)
                && Math.Abs(current[0].X - (3 * current[2].X) + (2 * current[3].X)) <= (OnePixel / 2)
                && Math.Abs(current[0].Y - (3 * current[2].Y) + (2 * current[3].Y)) <= (OnePixel / 2);
            if (!flat)
            {
                SplitCubic(current);
                arc += 3;
                continue;
            }

            RenderLine(current[0].X, current[0].Y);
            if (arc == 0)
            {
                return;
            }

            arc -= 3;
        }
    }
}
