using System.Numerics;

namespace GpuCs.Imaging;

/// <summary>
/// Turns a <see cref="VectorPath"/> into 8-bit coverage with exact-area anti-aliasing (signed area accumulation,
/// as in font-rs): curves are flattened to lines, each line adds its signed area to the cells it crosses, and a
/// running sum gives the winding per pixel. Strokes become the union of a quad per segment plus joins and caps,
/// all wound the same way, filled non-zero. Not thread-safe: one per render thread; its buffers are reused.
/// </summary>
public sealed class PathRasterizer
{
    private float[] _acc = new float[1024];
    private Vector2[] _poly = new Vector2[256]; // flattened subpath
    private Vector2[] _shape = new Vector2[64];  // one stroke piece
    private Vector2[] _lines = new Vector2[1024]; // line segments as point pairs, in pixels
    private int _lineCount;
    private int _w, _h;

    /// <summary>Flattening tolerance in pixels.</summary>
    public const float Tolerance = 0.1f;

    /// <summary>The coverage of the last <see cref="Rasterize"/>, <see cref="Width"/> × <see cref="Height"/> bytes.</summary>
    public byte[] Coverage { get; private set; } = new byte[256];

    /// <summary>Times a buffer grew (a bigger or more detailed path than any before).</summary>
    public int Growths { get; private set; }

    public int Width => _w;
    public int Height => _h;

    /// <summary>
    /// Rasterizes <paramref name="path"/> scaled by <paramref name="scale"/> pixels per view-box unit, with the view
    /// box's origin at pixel (0, 0). The bitmap covers only what is drawn: its top-left pixel is
    /// (<paramref name="left"/>, <paramref name="top"/>) in that space. False if nothing is drawn.
    /// </summary>
    public bool Rasterize(VectorPath path, float scale, out int left, out int top)
    {
        left = top = 0;
        _w = _h = 0;
        _lineCount = 0;
        Vector2 origin = new(path.ViewBox.X, path.ViewBox.Y);
        PathStroke stroke = path.Stroke;
        float half = stroke.IsFill ? 0 : stroke.Width * 0.5f * scale;
        ReadOnlySpan<PathVerb> verbs = path.Verbs;
        ReadOnlySpan<Vector2> pts = path.Points;
        int pi = 0, n = 0;
        bool closed = false;
        for (int vi = 0; vi <= verbs.Length; vi++)
        {
            PathVerb verb = vi < verbs.Length ? verbs[vi] : PathVerb.Move;
            if (verb == PathVerb.Move || (verb == PathVerb.Close))
            {
                if (verb == PathVerb.Close) closed = true;
                if (n > 0) EmitSubpath(n, closed, stroke, half);
                n = 0;
                closed = false;
                if (verb == PathVerb.Close)
                {
                    // The next segment without a move starts where the subpath started.
                    continue;
                }
                if (vi < verbs.Length) Add(ref n, (pts[pi++] - origin) * scale);
                continue;
            }
            if (n == 0)
            {
                // A segment after Close without a Move: starts at the closed subpath's start.
                Add(ref n, _closeStart);
            }
            if (verb == PathVerb.Line)
                Add(ref n, (pts[pi++] - origin) * scale);
            else
            {
                Vector2 p0 = _poly[n - 1], c1 = (pts[pi] - origin) * scale, c2 = (pts[pi + 1] - origin) * scale, p3 = (pts[pi + 2] - origin) * scale;
                pi += 3;
                Flatten(ref n, p0, c1, c2, p3);
            }
        }
        if (_lineCount == 0) return false;

        // Bounds of what was emitted, one pixel of margin for the area spill.
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i < _lineCount * 2; i++)
        {
            Vector2 p = _lines[i];
            minX = MathF.Min(minX, p.X); maxX = MathF.Max(maxX, p.X);
            minY = MathF.Min(minY, p.Y); maxY = MathF.Max(maxY, p.Y);
        }
        if (!float.IsFinite(minX) || !float.IsFinite(maxX) || !float.IsFinite(minY) || !float.IsFinite(maxY)) return false;
        left = (int)MathF.Floor(minX);
        top = (int)MathF.Floor(minY);
        int w = (int)MathF.Ceiling(maxX) - left, h = (int)MathF.Ceiling(maxY) - top;
        if (w <= 0 || h <= 0 || w > 8192 || h > 8192) return false;
        _w = w;
        _h = h;
        int stride = w + 2;
        if (_acc.Length < stride * h + 2) { _acc = new float[Math.Max(stride * h + 2, _acc.Length * 2)]; Growths++; }
        Array.Clear(_acc, 0, stride * h + 2);
        var shift = new Vector2(left, top);
        for (int i = 0; i < _lineCount; i++) DrawLine(_lines[2 * i] - shift, _lines[2 * i + 1] - shift, stride);

        if (Coverage.Length < w * h) { Coverage = new byte[Math.Max(w * h, Coverage.Length * 2)]; Growths++; }
        bool evenOdd = stroke.IsFill && path.Fill == FillRule.EvenOdd;
        bool any = false;
        for (int y = 0; y < h; y++)
        {
            float sum = 0;
            int row = y * stride;
            for (int x = 0; x < w; x++)
            {
                sum += _acc[row + x];
                float a = MathF.Abs(sum);
                if (evenOdd)
                {
                    a %= 2;
                    if (a > 1) a = 2 - a;
                }
                else if (a > 1) a = 1;
                byte c = (byte)(a * 255 + 0.5f);
                Coverage[y * w + x] = c;
                any |= c != 0;
            }
        }
        return any;
    }

    private Vector2 _closeStart;

    private void Add(ref int n, Vector2 p)
    {
        if (n > 0 && Vector2.DistanceSquared(_poly[n - 1], p) < 1e-10f) return; // no zero-length segments
        if (n == _poly.Length) { Array.Resize(ref _poly, n * 2); Growths++; }
        _poly[n++] = p;
        if (n == 1) _closeStart = p;
    }

    private void Flatten(ref int n, Vector2 p0, Vector2 c1, Vector2 c2, Vector2 p3)
    {
        // Wang's formula: segments for the deviation from the chords to stay under the tolerance.
        Vector2 d1 = p0 - 2 * c1 + c2, d2 = c1 - 2 * c2 + p3;
        float dd = MathF.Sqrt(MathF.Max(d1.LengthSquared(), d2.LengthSquared()));
        int segments = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(0.75f * dd / Tolerance)), 1, 256);
        for (int i = 1; i <= segments; i++)
        {
            float t = i / (float)segments, u = 1 - t;
            Add(ref n, u * u * u * p0 + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * p3);
        }
    }

    private void Line(Vector2 a, Vector2 b)
    {
        if (a.Y == b.Y) return; // horizontal lines add no area
        if (2 * _lineCount + 2 > _lines.Length) { Array.Resize(ref _lines, _lines.Length * 2); Growths++; }
        _lines[2 * _lineCount] = a;
        _lines[2 * _lineCount + 1] = b;
        _lineCount++;
    }

    private void EmitSubpath(int n, bool closed, PathStroke stroke, float half)
    {
        if (stroke.IsFill)
        {
            if (n < 3) return;
            for (int i = 0; i < n; i++) Line(_poly[i], _poly[(i + 1) % n]); // filled subpaths always close
            return;
        }
        if (half <= 0) return;
        if (closed && n > 2 && Vector2.DistanceSquared(_poly[0], _poly[n - 1]) < 1e-10f) n--;
        if (n == 1)
        {
            // A lone point: round and square caps draw a dot, as in SVG.
            if (stroke.Cap == LineCap.Round) Circle(_poly[0], half);
            else if (stroke.Cap == LineCap.Square) Poly(_poly[0] + new Vector2(-half, -half), _poly[0] + new Vector2(half, -half), _poly[0] + new Vector2(half, half), _poly[0] + new Vector2(-half, half));
            return;
        }
        int segments = closed ? n : n - 1;
        for (int i = 0; i < segments; i++)
        {
            Vector2 a = _poly[i], b = _poly[(i + 1) % n];
            Vector2 d = Vector2.Normalize(b - a), nn = new Vector2(-d.Y, d.X) * half;
            if (!closed && stroke.Cap == LineCap.Square)
            {
                if (i == 0) a -= d * half;
                if (i == segments - 1) b += d * half;
            }
            Poly(a + nn, b + nn, b - nn, a - nn);
        }
        // Joins at every interior vertex (all of them when closed).
        int first = closed ? 0 : 1, last = closed ? n : n - 1;
        for (int i = first; i < last; i++)
        {
            Vector2 prev = _poly[(i - 1 + n) % n], v = _poly[i], next = _poly[(i + 1) % n];
            Join(prev, v, next, stroke, half);
        }
        if (!closed && stroke.Cap == LineCap.Round)
        {
            Circle(_poly[0], half);
            Circle(_poly[n - 1], half);
        }
    }

    private void Join(Vector2 prev, Vector2 v, Vector2 next, PathStroke stroke, float half)
    {
        Vector2 d0 = Vector2.Normalize(v - prev), d1 = Vector2.Normalize(next - v);
        float cross = d0.X * d1.Y - d0.Y * d1.X;
        if (MathF.Abs(cross) < 1e-6f && Vector2.Dot(d0, d1) > 0) return; // straight on
        if (stroke.Join == LineJoin.Round)
        {
            Circle(v, half);
            return;
        }
        // The outer side: the left normal (-d.y, d.x) when turning right, the right one otherwise.
        float side = cross > 0 ? -1 : 1;
        Vector2 n0 = new Vector2(-d0.Y, d0.X) * side, n1 = new Vector2(-d1.Y, d1.X) * side;
        Vector2 a = v + n0 * half, b = v + n1 * half;
        float dot = Vector2.Dot(n0, n1);
        if (stroke.Join == LineJoin.Miter && 1 + dot > 1e-6f)
        {
            // Miter length over stroke width = 1 / sin(θ/2) = sqrt(2 / (1 + n0·n1)).
            float ratio = MathF.Sqrt(2 / (1 + dot));
            if (ratio <= stroke.MiterLimit)
            {
                Vector2 m = v + (n0 + n1) * (half / (1 + dot));
                Poly(v, a, m, b);
                return;
            }
        }
        Poly(v, a, b);
    }

    private void Circle(Vector2 c, float r)
    {
        // Enough sides for the chord error to stay under the tolerance.
        int sides = Math.Clamp((int)MathF.Ceiling(MathF.PI / MathF.Acos(MathF.Max(0, 1 - Tolerance / MathF.Max(r, Tolerance)))), 8, 64);
        Span<Vector2> pts = sides <= _shape.Length ? _shape.AsSpan(0, sides) : new Vector2[sides];
        for (int i = 0; i < sides; i++)
        {
            float a = i * MathF.Tau / sides;
            pts[i] = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
        }
        Shape(pts);
    }

    private void Poly(Vector2 a, Vector2 b, Vector2 c)
    {
        _shape[0] = a; _shape[1] = b; _shape[2] = c;
        Shape(_shape.AsSpan(0, 3));
    }

    private void Poly(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        _shape[0] = a; _shape[1] = b; _shape[2] = c; _shape[3] = d;
        Shape(_shape.AsSpan(0, 4));
    }

    /// <summary>A closed convex piece of a stroke, emitted with positive winding whatever its point order.</summary>
    private void Shape(ReadOnlySpan<Vector2> pts)
    {
        float area = 0;
        for (int i = 0; i < pts.Length; i++)
        {
            Vector2 a = pts[i], b = pts[(i + 1) % pts.Length];
            area += a.X * b.Y - b.X * a.Y;
        }
        if (MathF.Abs(area) < 1e-9f) return;
        for (int i = 0; i < pts.Length; i++)
        {
            Vector2 a = pts[i], b = pts[(i + 1) % pts.Length];
            if (area > 0) Line(a, b);
            else Line(b, a);
        }
    }

    /// <summary>Adds the signed area of one line to the accumulation buffer (font-rs <c>draw_line</c>).</summary>
    private void DrawLine(Vector2 p0, Vector2 p1, int stride)
    {
        if (MathF.Abs(p0.Y - p1.Y) <= float.Epsilon) return;
        float dir = 1;
        if (p0.Y > p1.Y)
        {
            (p0, p1) = (p1, p0);
            dir = -1;
        }
        float dxdy = (p1.X - p0.X) / (p1.Y - p0.Y);
        float x = p0.X;
        int y0 = Math.Max(0, (int)p0.Y);
        if (p0.Y < 0) x -= p0.Y * dxdy;
        int yEnd = Math.Min(_h, (int)MathF.Ceiling(p1.Y));
        float[] acc = _acc;
        int maxIndex = stride - 1;
        for (int y = y0; y < yEnd; y++)
        {
            int line = y * stride;
            float dy = MathF.Min(y + 1, p1.Y) - MathF.Max(y, p0.Y);
            float xnext = x + dxdy * dy;
            float d = dy * dir;
            float x0 = Math.Clamp(MathF.Min(x, xnext), 0, maxIndex - 1), x1 = Math.Clamp(MathF.Max(x, xnext), 0, maxIndex - 1);
            float x0floor = MathF.Floor(x0);
            int x0i = (int)x0floor;
            float x1ceil = MathF.Ceiling(x1);
            int x1i = (int)x1ceil;
            if (x1i <= x0i + 1)
            {
                float xmf = 0.5f * (x0 + x1) - x0floor;
                acc[line + x0i] += d - d * xmf;
                acc[line + x0i + 1] += d * xmf;
            }
            else
            {
                float s = 1 / (x1 - x0);
                float x0f = x0 - x0floor;
                float a0 = 0.5f * s * (1 - x0f) * (1 - x0f);
                float x1f = x1 - x1ceil + 1;
                float am = 0.5f * s * x1f * x1f;
                acc[line + x0i] += d * a0;
                if (x1i == x0i + 2)
                    acc[line + x0i + 1] += d * (1 - a0 - am);
                else
                {
                    float a1 = s * (1.5f - x0f);
                    acc[line + x0i + 1] += d * (a1 - a0);
                    for (int xi = x0i + 2; xi < x1i - 1; xi++) acc[line + xi] += d * s;
                    float a2 = a1 + (x1i - x0i - 3) * s;
                    acc[line + x1i - 1] += d * (1 - a2 - am);
                }
                acc[line + x1i] += d * am;
            }
            x = xnext;
        }
    }
}
