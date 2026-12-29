using System.Numerics;
using System.Runtime.InteropServices;

namespace CushtyUI.Imaging;

/// <summary>
/// Turns a <see cref="VectorPath"/> into 8-bit coverage with exact-area anti-aliasing (signed area accumulation,
/// as in font-rs): curves are flattened to lines, each line adds its signed area to the cells it crosses, and a
/// running sum gives the winding per pixel. Strokes become the union of a quad per segment plus joins and caps,
/// all wound the same way, filled non-zero. Not thread-safe: one per render thread; its buffers are reused.
/// </summary>
internal sealed class PathRasterizer
{
    private float[] _acc = new float[1024];
    private Vector2[] _poly = new Vector2[256]; // flattened subpath
    private Vector2[] _shape = new Vector2[64];  // one stroke piece
    private Vector2[] _lines = new Vector2[1024]; // line segments as point pairs, in pixels
    private int _lineCount;
    private int _width, _height;

    /// <summary>Flattening tolerance in pixels.</summary>
    public const float Tolerance = 0.1f;

    /// <summary>
    /// The coverage of the last <see cref="Rasterize"/>, <see cref="Width"/> × <see cref="Height"/> bytes.
    /// </summary>
    public byte[] Coverage { get; private set; } = new byte[256];

    /// <summary>Times a buffer grew (a bigger or more detailed path than any before).</summary>
    public int Growths { get; private set; }

    public int Width => _width;
    public int Height => _height;

    /// <summary>
    /// Rasterizes <paramref name="path"/> scaled by <paramref name="scale"/> pixels per view-box unit, with the view
    /// box's origin at pixel (0, 0). The bitmap covers only what is drawn: its top-left pixel is
    /// (<paramref name="left"/>, <paramref name="top"/>) in that space. False if nothing is drawn.
    /// </summary>
    public bool Rasterize(VectorPath path, float scale, out int left, out int top)
    {
        _clipped = false;
        return RasterizeLines(path, scale, out left, out top);
    }

    /// <summary>
    /// The same, with nothing drawn outside <paramref name="clip"/> (in pixels): a shape much larger than the
    /// picture it is on, as an SVG's may be, costs only the part that shows.
    /// </summary>
    public bool Rasterize(VectorPath path, float scale, RectF clip, out int left, out int top)
    {
        _clipped = true;
        _clip = clip;
        bool any = RasterizeLines(path, scale, out left, out top);
        _clipped = false;
        return any;
    }

    private bool _clipped;
    private RectF _clip;

    /// <summary>
    /// Where <see cref="Rasterize(VectorPath, float, out int, out int)"/> would put the bitmap and, as
    /// <see cref="Width"/> and <see cref="Height"/>, its size, without filling it in.
    /// </summary>
    public bool Measure(VectorPath path, float scale, out int left, out int top)
    {
        _clipped = false;
        return LinesOf(path, scale, out left, out top);
    }

    /// <summary>How many bitmaps it has filled in (tests: a picture's shapes are filled once each).</summary>
    public int Filled { get; private set; }

    private bool LinesOf(VectorPath path, float scale, out int left, out int top)
    {
        left = top = 0;
        _width = _height = 0;
        _lineCount = 0;
        PathStroke stroke = path.Stroke;
        float half = stroke.IsFill ? 0 : stroke.Width * 0.5f * scale;
        EmitLines(path, scale, stroke, half);
        if (_lineCount == 0 || !TryBounds(out left, out top, out int width, out int height))
        {
            return false;
        }

        _width = width;
        _height = height;
        return true;
    }

    private bool RasterizeLines(VectorPath path, float scale, out int left, out int top)
    {
        if (!LinesOf(path, scale, out left, out top))
        {
            return false;
        }

        Filled++;
        (int width, int height) = (_width, _height);
        int stride = width + 2;
        if (_acc.Length < stride * height + 2)
        {
            _acc = new float[Math.Max(stride * height + 2, _acc.Length * 2)];
            Growths++;
        }

        Array.Clear(_acc, 0, stride * height + 2);
        var shift = new Vector2(left, top);
        for (int i = 0; i < _lineCount; i++)
        {
            DrawLine(_lines[2 * i] - shift, _lines[2 * i + 1] - shift, stride);
        }

        if (Coverage.Length < width * height)
        {
            Coverage = new byte[Math.Max(width * height, Coverage.Length * 2)];
            Growths++;
        }

        bool evenOdd = path.Stroke.IsFill && path.Fill == FillRule.EvenOdd;
        return SumCoverage(width, height, stride, evenOdd);
    }

    // The path's subpaths, curves flattened, as lines in pixels: its outline for a fill, a stroke's pieces for one.
    private void EmitLines(VectorPath path, float scale, PathStroke stroke, float half)
    {
        Vector2 origin = new(path.ViewBox.X, path.ViewBox.Y);
        ReadOnlySpan<PathVerb> verbs = path.Verbs;
        ReadOnlySpan<Vector2> points = path.Points;
        int pointIndex = 0, pointCount = 0;
        bool closed = false;
        for (int verbIndex = 0; verbIndex <= verbs.Length; verbIndex++)
        {
            PathVerb verb = verbIndex < verbs.Length ? verbs[verbIndex] : PathVerb.Move;
            if (verb == PathVerb.Move || (verb == PathVerb.Close))
            {
                if (verb == PathVerb.Close)
                {
                    closed = true;
                }

                if (pointCount > 0)
                {
                    EmitSubpath(pointCount, closed, stroke, half);
                }

                pointCount = 0;
                closed = false;
                if (verb == PathVerb.Close)
                {
                    // The next segment without a move starts where the subpath started.
                    continue;
                }

                if (verbIndex < verbs.Length)
                {
                    Add(ref pointCount, (points[pointIndex++] - origin) * scale);
                }

                continue;
            }

            if (pointCount == 0)
            {
                // A segment after Close without a Move: starts at the closed subpath's start.
                Add(ref pointCount, _closeStart);
            }

            if (verb == PathVerb.Line)
            {
                Add(ref pointCount, (points[pointIndex++] - origin) * scale);
            }
            else
            {
                Vector2 p0 = _poly[pointCount - 1];
                Vector2 c1 = (points[pointIndex] - origin) * scale;
                Vector2 c2 = (points[pointIndex + 1] - origin) * scale;
                Vector2 p3 = (points[pointIndex + 2] - origin) * scale;
                pointIndex += 3;
                Flatten(ref pointCount, p0, c1, c2, p3);
            }
        }
    }

    // The whole pixels the lines touch, one pixel of margin for the area spill; false for none, a coordinate that
    // isn't a number, or a bitmap past 8192 a side.
    private bool TryBounds(out int left, out int top, out int width, out int height)
    {
        left = top = width = height = 0;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < _lineCount * 2; i++)
        {
            Vector2 point = _lines[i];
            minX = MathF.Min(minX, point.X);
            maxX = MathF.Max(maxX, point.X);
            minY = MathF.Min(minY, point.Y);
            maxY = MathF.Max(maxY, point.Y);
        }

        if (!float.IsFinite(minX) || !float.IsFinite(maxX) || !float.IsFinite(minY) || !float.IsFinite(maxY))
        {
            return false;
        }

        left = (int)MathF.Floor(minX);
        top = (int)MathF.Floor(minY);
        width = (int)MathF.Ceiling(maxX) - left;
        height = (int)MathF.Ceiling(maxY) - top;
        return width > 0 && height > 0 && width <= 8192 && height <= 8192;
    }

    // Each row's running sum of the areas the lines added is the winding there, as coverage: non-zero clamped to
    // one, even-odd folded. Where no line crosses, the pixels are as covered as the one before: most of a large shape
    // is, inside it or out, so those runs are found and filled together. True if any pixel is covered.
    private bool SumCoverage(int width, int height, int stride, bool evenOdd)
    {
        bool any = false;
        for (int y = 0; y < height; y++)
        {
            float sum = 0;
            byte alpha = 0;
            ReadOnlySpan<float> areas = _acc.AsSpan(y * stride, width);
            ReadOnlySpan<int> bits = MemoryMarshal.Cast<float, int>(areas); // compared many at a time, as floats aren't
            Span<byte> covered = Coverage.AsSpan(y * width, width);
            for (int x = 0; x < width; x++)
            {
                if (bits[x] == 0 && x + 1 < width && bits[x + 1] == 0)
                {
                    int run = bits[x..].IndexOfAnyExcept(0);
                    int end = run < 0 ? width : x + run;
                    covered[x..end].Fill(alpha);
                    x = end - 1;
                    continue;
                }

                sum += areas[x];
                float cover = MathF.Abs(sum);
                if (evenOdd)
                {
                    cover %= 2;
                    if (cover > 1)
                    {
                        cover = 2 - cover;
                    }
                }
                else if (cover > 1)
                {
                    cover = 1;
                }

                alpha = (byte)(cover * 255 + 0.5f);
                covered[x] = alpha;
                any |= alpha != 0;
            }
        }

        return any;
    }

    private Vector2 _closeStart;

    private void Add(ref int count, Vector2 point)
    {
        if (count > 0 && Vector2.DistanceSquared(_poly[count - 1], point) < 1e-10f)
        {
            return; // no zero-length segments
        }

        if (count == _poly.Length)
        {
            Array.Resize(ref _poly, count * 2);
            Growths++;
        }

        _poly[count++] = point;
        if (count == 1)
        {
            _closeStart = point;
        }
    }

    private void Flatten(ref int count, Vector2 p0, Vector2 c1, Vector2 c2, Vector2 p3)
    {
        // Wang's formula: segments for the deviation from the chords to stay under the tolerance.
        Vector2 d1 = p0 - 2 * c1 + c2, d2 = c1 - 2 * c2 + p3;
        float dd = MathF.Sqrt(MathF.Max(d1.LengthSquared(), d2.LengthSquared()));
        int segments = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(0.75f * dd / Tolerance)), 1, 256);
        for (int i = 1; i <= segments; i++)
        {
            float progress = i / (float)segments, rest = 1 - progress;
            Add(ref count,
                rest * rest * rest * p0 + 3 * rest * rest * progress * c1 + 3 * rest * progress * progress * c2
                    + progress * progress * progress * p3);
        }
    }

    private void Line(Vector2 from, Vector2 to)
    {
        if (from.Y == to.Y)
        {
            return; // horizontal lines add no area
        }

        if (_clipped)
        {
            ClippedLine(from, to);
            return;
        }

        Keep(from, to);
    }

    // A line cut to the clip's rows, and what of it lies left or right of the clip moved onto that edge: the
    // area to its right, which is what a line adds, is then right inside the clip and nothing outside it.
    private void ClippedLine(Vector2 from, Vector2 to)
    {
        float top = _clip.Y, bottom = _clip.Bottom;
        if (MathF.Max(from.Y, to.Y) <= top || MathF.Min(from.Y, to.Y) >= bottom)
        {
            return;
        }

        Vector2 direction = to - from;
        from = AtRow(from, direction, Math.Clamp(from.Y, top, bottom));
        to = AtRow(to, direction, Math.Clamp(to.Y, top, bottom));

        // Up to three pieces: where the line crosses the clip's left and right edges.
        Span<float> cuts = [0, 1, 1, 1];
        int pieces = 1;
        float run = to.X - from.X;
        if (run != 0)
        {
            float atLeft = (_clip.X - from.X) / run, atRight = (_clip.Right - from.X) / run;
            float first = MathF.Min(atLeft, atRight), second = MathF.Max(atLeft, atRight);
            if (first > 0 && first < 1)
            {
                cuts[pieces++] = first;
            }

            if (second > 0 && second < 1)
            {
                cuts[pieces++] = second;
            }

            cuts[pieces] = 1;
        }

        Vector2 start = from;
        for (int piece = 1; piece <= pieces; piece++)
        {
            Vector2 end = piece == pieces ? to : Vector2.Lerp(from, to, cuts[piece]);
            float middle = (start.X + end.X) * 0.5f;
            if (middle < _clip.X)
            {
                Keep(new Vector2(_clip.X, start.Y), new Vector2(_clip.X, end.Y));
            }
            else if (middle > _clip.Right)
            {
                Keep(new Vector2(_clip.Right, start.Y), new Vector2(_clip.Right, end.Y));
            }
            else
            {
                Keep(
                    new Vector2(Math.Clamp(start.X, _clip.X, _clip.Right), start.Y),
                    new Vector2(Math.Clamp(end.X, _clip.X, _clip.Right), end.Y));
            }

            start = end;
        }
    }

    // The point of the line through a point at a row.
    private static Vector2 AtRow(Vector2 point, Vector2 direction, float row)
    {
        if (point.Y == row)
        {
            return point;
        }

        return new Vector2(point.X + (direction.X * (row - point.Y) / direction.Y), row);
    }

    private void Keep(Vector2 from, Vector2 to)
    {
        if (from.Y == to.Y)
        {
            return;
        }

        if (2 * _lineCount + 2 > _lines.Length)
        {
            Array.Resize(ref _lines, _lines.Length * 2);
            Growths++;
        }

        _lines[2 * _lineCount] = from;
        _lines[2 * _lineCount + 1] = to;
        _lineCount++;
    }

    private void EmitSubpath(int count, bool closed, PathStroke stroke, float half)
    {
        if (stroke.IsFill)
        {
            if (count < 3)
            {
                return;
            }

            for (int i = 0; i < count; i++)
            {
                Line(_poly[i], _poly[(i + 1) % count]); // filled subpaths always close
            }

            return;
        }

        if (half <= 0)
        {
            return;
        }

        if (closed && count > 2 && Vector2.DistanceSquared(_poly[0], _poly[count - 1]) < 1e-10f)
        {
            count--;
        }

        if (count == 1)
        {
            // A lone point: round and square caps draw a dot, as in SVG.
            if (stroke.Cap == LineCap.Round)
            {
                Circle(_poly[0], half);
            }
            else if (stroke.Cap == LineCap.Square)
            {
                Poly(_poly[0] + new Vector2(-half, -half), _poly[0] + new Vector2(half, -half),
                    _poly[0] + new Vector2(half, half), _poly[0] + new Vector2(-half, half));
            }

            return;
        }

        int segments = closed ? count : count - 1;
        for (int i = 0; i < segments; i++)
        {
            Vector2 start = _poly[i], end = _poly[(i + 1) % count];
            Vector2 direction = Vector2.Normalize(end - start), normal = new Vector2(-direction.Y, direction.X) * half;
            if (!closed && stroke.Cap == LineCap.Square)
            {
                if (i == 0)
                {
                    start -= direction * half;
                }

                if (i == segments - 1)
                {
                    end += direction * half;
                }
            }

            Poly(start + normal, end + normal, end - normal, start - normal);
        }
        // Joins at every interior vertex (all of them when closed).
        int first = closed ? 0 : 1, last = closed ? count : count - 1;
        for (int i = first; i < last; i++)
        {
            Vector2 prev = _poly[(i - 1 + count) % count], vertex = _poly[i], next = _poly[(i + 1) % count];
            Join(prev, vertex, next, stroke, half);
        }

        if (!closed && stroke.Cap == LineCap.Round)
        {
            Circle(_poly[0], half);
            Circle(_poly[count - 1], half);
        }
    }

    private void Join(Vector2 prev, Vector2 vertex, Vector2 next, PathStroke stroke, float half)
    {
        Vector2 d0 = Vector2.Normalize(vertex - prev), d1 = Vector2.Normalize(next - vertex);
        float cross = d0.X * d1.Y - d0.Y * d1.X;
        if (MathF.Abs(cross) < 1e-6f && Vector2.Dot(d0, d1) > 0)
        {
            return; // straight on
        }

        if (stroke.Join == LineJoin.Round)
        {
            Circle(vertex, half);
            return;
        }
        // The outer side: the left normal (-d.y, d.x) when turning right, the right one otherwise.
        float side = cross > 0 ? -1 : 1;
        Vector2 n0 = new Vector2(-d0.Y, d0.X) * side, n1 = new Vector2(-d1.Y, d1.X) * side;
        Vector2 fromEdge = vertex + n0 * half, toEdge = vertex + n1 * half;
        float dot = Vector2.Dot(n0, n1);
        if (stroke.Join == LineJoin.Miter && 1 + dot > 1e-6f)
        {
            // Miter length over stroke width = 1 / sin(θ/2) = sqrt(2 / (1 + n0·n1)).
            float ratio = MathF.Sqrt(2 / (1 + dot));
            if (ratio <= stroke.MiterLimit)
            {
                Vector2 miter = vertex + (n0 + n1) * (half / (1 + dot));
                Poly(vertex, fromEdge, miter, toEdge);
                return;
            }
        }

        Poly(vertex, fromEdge, toEdge);
    }

    private void Circle(Vector2 center, float radius)
    {
        // Enough sides for the chord error to stay under the tolerance.
        float halfStep = MathF.Acos(MathF.Max(0, 1 - Tolerance / MathF.Max(radius, Tolerance)));
        int sides = Math.Clamp((int)MathF.Ceiling(MathF.PI / halfStep), 8, 64);
        Span<Vector2> points = sides <= _shape.Length ? _shape.AsSpan(0, sides) : new Vector2[sides];
        for (int i = 0; i < sides; i++)
        {
            float angle = i * MathF.Tau / sides;
            points[i] = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
        }

        Shape(points);
    }

    private void Poly(Vector2 first, Vector2 second, Vector2 third)
    {
        _shape[0] = first;
        _shape[1] = second;
        _shape[2] = third;
        Shape(_shape.AsSpan(0, 3));
    }

    private void Poly(Vector2 first, Vector2 second, Vector2 third, Vector2 fourth)
    {
        _shape[0] = first;
        _shape[1] = second;
        _shape[2] = third;
        _shape[3] = fourth;
        Shape(_shape.AsSpan(0, 4));
    }

    /// <summary>A closed convex piece of a stroke, emitted with positive winding whatever its point order.</summary>
    private void Shape(ReadOnlySpan<Vector2> points)
    {
        float area = 0;
        for (int i = 0; i < points.Length; i++)
        {
            Vector2 start = points[i], end = points[(i + 1) % points.Length];
            area += start.X * end.Y - end.X * start.Y;
        }

        if (MathF.Abs(area) < 1e-9f)
        {
            return;
        }

        for (int i = 0; i < points.Length; i++)
        {
            Vector2 start = points[i], end = points[(i + 1) % points.Length];
            if (area > 0)
            {
                Line(start, end);
            }
            else
            {
                Line(end, start);
            }
        }
    }

    // From 0 to farthest. It runs for each row of each line, so it leaves out the care Math.Clamp takes with what isn't
    // a number.
    private static float Within(float x, float farthest)
    {
        if (x < 0)
        {
            return 0;
        }

        return x > farthest ? farthest : x;
    }

    /// <summary>Adds the signed area of one line to the accumulation buffer (font-rs <c>draw_line</c>).</summary>
    private void DrawLine(Vector2 p0, Vector2 p1, int stride)
    {
        if (MathF.Abs(p0.Y - p1.Y) <= float.Epsilon)
        {
            return;
        }

        float dir = 1;
        if (p0.Y > p1.Y)
        {
            (p0, p1) = (p1, p0);
            dir = -1;
        }

        float dxdy = (p1.X - p0.X) / (p1.Y - p0.Y);
        float x = p0.X;
        int y0 = Math.Max(0, (int)p0.Y);
        if (p0.Y < 0)
        {
            x -= p0.Y * dxdy;
        }

        int yEnd = Math.Min(_height, (int)MathF.Ceiling(p1.Y));
        float[] acc = _acc;
        float farthest = stride - 2;
        bool rightward = dxdy >= 0;
        for (int y = y0; y < yEnd; y++)
        {
            int line = y * stride;
            float dy = MathF.Min(y + 1, p1.Y) - MathF.Max(y, p0.Y);
            float xnext = x + dxdy * dy;
            float delta = dy * dir;
            float x0 = Within(rightward ? x : xnext, farthest);
            float x1 = Within(rightward ? xnext : x, farthest);
            int x0i = (int)x0;
            float x0floor = x0i;
            float x1ceil = MathF.Ceiling(x1);
            int x1i = (int)x1ceil;
            if (x1i <= x0i + 1)
            {
                float xmf = 0.5f * (x0 + x1) - x0floor;
                acc[line + x0i] += delta - delta * xmf;
                acc[line + x0i + 1] += delta * xmf;
            }
            else
            {
                float inverseWidth = 1 / (x1 - x0);
                float x0f = x0 - x0floor;
                float a0 = 0.5f * inverseWidth * (1 - x0f) * (1 - x0f);
                float x1f = x1 - x1ceil + 1;
                float am = 0.5f * inverseWidth * x1f * x1f;
                acc[line + x0i] += delta * a0;
                if (x1i == x0i + 2)
                {
                    acc[line + x0i + 1] += delta * (1 - a0 - am);
                }
                else
                {
                    float a1 = inverseWidth * (1.5f - x0f);
                    acc[line + x0i + 1] += delta * (a1 - a0);
                    for (int column = x0i + 2; column < x1i - 1; column++)
                    {
                        acc[line + column] += delta * inverseWidth;
                    }

                    float a2 = a1 + (x1i - x0i - 3) * inverseWidth;
                    acc[line + x1i - 1] += delta * (1 - a2 - am);
                }

                acc[line + x1i] += delta * am;
            }

            x = xnext;
        }
    }
}
