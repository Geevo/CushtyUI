using System.Globalization;
using System.Numerics;

namespace GpuCs.Imaging;

/// <summary>How a filled path decides what is inside where its outlines overlap (SVG <c>fill-rule</c>).</summary>
public enum FillRule : byte { NonZero, EvenOdd }

/// <summary>The shape of an open stroke's ends (SVG <c>stroke-linecap</c>).</summary>
public enum LineCap : byte { Butt, Round, Square }

/// <summary>The shape of a stroke's corners (SVG <c>stroke-linejoin</c>).</summary>
public enum LineJoin : byte { Miter, Round, Bevel }

/// <summary>A path's stroke: width in view-box units; 0 = the path is filled.</summary>
public readonly record struct PathStroke(float Width, LineCap Cap = LineCap.Butt, LineJoin Join = LineJoin.Miter, float MiterLimit = 4)
{
    public bool IsFill => !(Width > 0);
}

/// <summary>A segment kind of a <see cref="VectorPath"/>.</summary>
public enum PathVerb : byte
{
    /// <summary>Starts a subpath at one point.</summary>
    Move,
    /// <summary>A line to one point.</summary>
    Line,
    /// <summary>A cubic Bézier: two control points and the end point.</summary>
    Cubic,
    /// <summary>Closes the subpath with a line back to its start.</summary>
    Close,
}

/// <summary>
/// A vector shape for <c>ui.Icon(...)</c>: outlines in a view box, filled (non-zero or even-odd) or stroked, drawn
/// in the element's text colour. Parse SVG path data (<see cref="Parse(string, float, FillRule)"/>) or build one
/// (<see cref="PathBuilder"/>). Immutable and registered by <see cref="Id"/> so the render thread can find it.
/// <see cref="Parse(string, float, FillRule)"/> and <see cref="WithStroke"/> return the same object for the same
/// arguments, so calling them in <c>Render</c> does not grow anything; paths are never released.
/// </summary>
public sealed class VectorPath
{
    private static readonly object s_lock = new();
    private static readonly Dictionary<int, VectorPath> s_byId = new();
    private static readonly Dictionary<(string, RectF, FillRule), VectorPath> s_parsed = new();
    private static readonly Dictionary<(int, PathStroke), VectorPath> s_stroked = new();
    private static int s_nextId;

    private readonly PathVerb[] _verbs;
    private readonly Vector2[] _points;

    internal VectorPath(PathVerb[] verbs, Vector2[] points, RectF viewBox, FillRule fill, PathStroke stroke)
    {
        if (!(viewBox.Width > 0) || !(viewBox.Height > 0)) throw new ArgumentOutOfRangeException(nameof(viewBox), "The view box must have a positive size.");
        _verbs = verbs;
        _points = points;
        ViewBox = viewBox;
        Fill = fill;
        Stroke = stroke;
        lock (s_lock)
        {
            Id = ++s_nextId;
            s_byId[Id] = this;
        }
    }

    /// <summary>Unique, positive; what the compositor is sent.</summary>
    public int Id { get; }

    /// <summary>The coordinate space of the points; the element draws it scaled to fit its box (aspect kept, centred).</summary>
    public RectF ViewBox { get; }

    public FillRule Fill { get; }

    /// <summary>A stroke width of 0: filled.</summary>
    public PathStroke Stroke { get; }

    public ReadOnlySpan<PathVerb> Verbs => _verbs;

    /// <summary>One per Move and Line, three per Cubic, none per Close.</summary>
    public ReadOnlySpan<Vector2> Points => _points;

    /// <summary>The path with this stroke instead of a fill (the same object each time for the same stroke).</summary>
    public VectorPath WithStroke(float width, LineCap cap = LineCap.Butt, LineJoin join = LineJoin.Miter, float miterLimit = 4)
    {
        var stroke = new PathStroke(width, cap, join, miterLimit);
        if (stroke == Stroke) return this;
        lock (s_lock)
            if (s_stroked.TryGetValue((Id, stroke), out VectorPath? p)) return p;
        var path = new VectorPath(_verbs, _points, ViewBox, Fill, stroke);
        lock (s_lock)
        {
            if (s_stroked.TryGetValue((Id, stroke), out VectorPath? p)) return p;
            s_stroked[(Id, stroke)] = path;
        }
        return path;
    }

    /// <summary>The registered path with this id, or null.</summary>
    public static VectorPath? Find(int id)
    {
        lock (s_lock) return s_byId.TryGetValue(id, out VectorPath? p) ? p : null;
    }

    /// <summary>Parses SVG path data in a square view box from (0, 0) (24 is common for icon sets).</summary>
    public static VectorPath Parse(string data, float viewBoxSize = 24, FillRule fill = FillRule.NonZero) =>
        Parse(data, new RectF(0, 0, viewBoxSize, viewBoxSize), fill);

    /// <summary>
    /// Parses SVG path data (<c>d</c>): M L H V C S Q T A Z in absolute and relative forms, with repeated
    /// arguments and flags written without separators. Arcs become cubics. Throws <see cref="FormatException"/>
    /// on malformed data.
    /// </summary>
    public static VectorPath Parse(string data, RectF viewBox, FillRule fill = FillRule.NonZero)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (s_lock)
            if (s_parsed.TryGetValue((data, viewBox, fill), out VectorPath? p)) return p;
        var b = new PathBuilder();
        new SvgPathParser(data, b).Run();
        VectorPath path = b.Build(viewBox, fill);
        lock (s_lock)
        {
            if (s_parsed.TryGetValue((data, viewBox, fill), out VectorPath? p)) return p;
            s_parsed[(data, viewBox, fill)] = path;
        }
        return path;
    }

    /// <summary>
    /// Parses SVG path data drawn to fill its box whatever coordinates it was written in, as XAML draws a geometry in a
    /// <c>PathIcon</c> or a <c>Path</c> with <c>Stretch="Uniform"</c>: the view box is the square round the path's
    /// bounds (control points included), centred on them. For icon sets that mix scales, a 16-unit icon beside a
    /// 512-unit one, where <see cref="Parse(string, float, FillRule)"/> would need each one's size.
    /// </summary>
    public static VectorPath ParseToFit(string data, FillRule fill = FillRule.NonZero)
    {
        ArgumentNullException.ThrowIfNull(data);
        var b = new PathBuilder();
        new SvgPathParser(data, b).Run();
        RectF bounds = b.Bounds;
        float side = MathF.Max(MathF.Max(bounds.Width, bounds.Height), 1e-3f);
        var square = new RectF(
            bounds.X - (side - bounds.Width) * 0.5f, bounds.Y - (side - bounds.Height) * 0.5f, side, side);
        return Parse(data, square, fill);
    }

    /// <summary>The bounds of the points (control points included).</summary>
    public RectF Bounds
    {
        get
        {
            if (_points.Length == 0) return default;
            Vector2 min = _points[0], max = _points[0];
            foreach (Vector2 p in _points)
            {
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            return new RectF(min.X, min.Y, max.X - min.X, max.Y - min.Y);
        }
    }

    /// <summary>The path back as SVG path data (absolute M, L, C and Z), for tests and logs.</summary>
    public override string ToString()
    {
        var sb = new System.Text.StringBuilder();
        int pi = 0;
        foreach (PathVerb v in _verbs)
        {
            if (sb.Length > 0) sb.Append(' ');
            switch (v)
            {
                case PathVerb.Move: sb.Append('M'); Append(sb, _points[pi++]); break;
                case PathVerb.Line: sb.Append('L'); Append(sb, _points[pi++]); break;
                case PathVerb.Cubic:
                    sb.Append('C');
                    Append(sb, _points[pi++]); sb.Append(' ');
                    Append(sb, _points[pi++]); sb.Append(' ');
                    Append(sb, _points[pi++]);
                    break;
                default: sb.Append('Z'); break;
            }
        }
        return sb.ToString();

        static void Append(System.Text.StringBuilder sb, Vector2 p) =>
            sb.Append(MathF.Round(p.X, 3).ToString(CultureInfo.InvariantCulture)).Append(',').Append(MathF.Round(p.Y, 3).ToString(CultureInfo.InvariantCulture));
    }
}

/// <summary>Builds a <see cref="VectorPath"/> from moves, lines, curves and arcs.</summary>
public sealed class PathBuilder
{
    private readonly List<PathVerb> _verbs = [];
    private readonly List<Vector2> _points = [];
    private Vector2 _current, _start;
    private bool _open; // a Move began the current subpath

    public Vector2 Current => _current;

    /// <summary>The bounds of the points so far (control points included).</summary>
    internal RectF Bounds
    {
        get
        {
            if (_points.Count == 0) return default;
            Vector2 min = _points[0], max = _points[0];
            foreach (Vector2 p in _points)
            {
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            return new RectF(min.X, min.Y, max.X - min.X, max.Y - min.Y);
        }
    }

    public PathBuilder MoveTo(float x, float y)
    {
        // A move right after a move replaces it.
        if (_verbs.Count > 0 && _verbs[^1] == PathVerb.Move) { _points[^1] = new(x, y); }
        else { _verbs.Add(PathVerb.Move); _points.Add(new(x, y)); }
        _current = _start = new(x, y);
        _open = true;
        return this;
    }

    private void EnsureOpen()
    {
        if (!_open) MoveTo(_current.X, _current.Y);
    }

    public PathBuilder LineTo(float x, float y)
    {
        EnsureOpen();
        _verbs.Add(PathVerb.Line);
        _points.Add(_current = new(x, y));
        return this;
    }

    public PathBuilder CubicTo(float x1, float y1, float x2, float y2, float x, float y)
    {
        EnsureOpen();
        _verbs.Add(PathVerb.Cubic);
        _points.Add(new(x1, y1));
        _points.Add(new(x2, y2));
        _points.Add(_current = new(x, y));
        return this;
    }

    /// <summary>A quadratic Bézier (stored as the equal cubic).</summary>
    public PathBuilder QuadTo(float x1, float y1, float x, float y)
    {
        Vector2 p0 = _current, c = new(x1, y1), p = new(x, y);
        Vector2 c1 = p0 + (c - p0) * (2f / 3), c2 = p + (c - p) * (2f / 3);
        return CubicTo(c1.X, c1.Y, c2.X, c2.Y, x, y);
    }

    /// <summary>An SVG elliptical arc to (x, y) (the <c>A</c> command), as up to four cubics.</summary>
    public PathBuilder ArcTo(float rx, float ry, float rotationDegrees, bool largeArc, bool sweep, float x, float y)
    {
        EnsureOpen();
        Vector2 p0 = _current, p1 = new(x, y);
        if (p0 == p1) return this;
        rx = MathF.Abs(rx);
        ry = MathF.Abs(ry);
        if (rx == 0 || ry == 0) return LineTo(x, y);
        // SVG implementation notes, F.6.5: endpoint to centre parameterisation.
        double phi = rotationDegrees * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (p0.X - p1.X) * 0.5, dy = (p0.Y - p1.Y) * 0.5;
        double x1p = cos * dx + sin * dy, y1p = -sin * dx + cos * dy;
        double rxs = (double)rx * rx, rys = (double)ry * ry;
        double lambda = x1p * x1p / rxs + y1p * y1p / rys;
        if (lambda > 1)
        {
            double s = Math.Sqrt(lambda);
            rx = (float)(rx * s);
            ry = (float)(ry * s);
            rxs = (double)rx * rx;
            rys = (double)ry * ry;
        }
        double num = rxs * rys - rxs * y1p * y1p - rys * x1p * x1p, den = rxs * y1p * y1p + rys * x1p * x1p;
        double coef = den == 0 ? 0 : Math.Sqrt(Math.Max(0, num / den)) * (largeArc == sweep ? -1 : 1);
        double cxp = coef * rx * y1p / ry, cyp = -coef * ry * x1p / rx;
        double cx = cos * cxp - sin * cyp + (p0.X + p1.X) * 0.5, cy = sin * cxp + cos * cyp + (p0.Y + p1.Y) * 0.5;
        double theta1 = Angle(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry);
        double delta = Angle((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry);
        if (!sweep && delta > 0) delta -= 2 * Math.PI;
        else if (sweep && delta < 0) delta += 2 * Math.PI;

        int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI / 2) - 1e-9));
        double step = delta / segments, k = 4.0 / 3 * Math.Tan(step / 4);
        double t = theta1;
        for (int i = 0; i < segments; i++)
        {
            double c1 = Math.Cos(t), s1 = Math.Sin(t), c2 = Math.Cos(t + step), s2 = Math.Sin(t + step);
            // Unit-circle control points, then scaled, rotated and moved to the centre.
            (double ax, double ay) = Map(c1 - k * s1, s1 + k * c1);
            (double bx, double by) = Map(c2 + k * s2, s2 - k * c2);
            (double ex, double ey) = i == segments - 1 ? (x, y) : Map(c2, s2);
            CubicTo((float)ax, (float)ay, (float)bx, (float)by, (float)ex, (float)ey);
            t += step;
        }
        return this;

        (double, double) Map(double ux, double uy) =>
            (cx + cos * rx * ux - sin * ry * uy, cy + sin * rx * ux + cos * ry * uy);

        static double Angle(double ux, double uy, double vx, double vy)
        {
            double a = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
            return a;
        }
    }

    public PathBuilder Close()
    {
        if (_open && _verbs.Count > 0 && _verbs[^1] != PathVerb.Move) _verbs.Add(PathVerb.Close);
        else if (_open && _verbs.Count > 0 && _verbs[^1] == PathVerb.Move)
        {
            // An empty subpath: drop the move.
            _verbs.RemoveAt(_verbs.Count - 1);
            _points.RemoveAt(_points.Count - 1);
        }
        _current = _start;
        _open = false;
        return this;
    }

    /// <summary>A circle (two arcs), as SVG <c>&lt;circle&gt;</c>.</summary>
    public PathBuilder Circle(float cx, float cy, float r) =>
        MoveTo(cx + r, cy).ArcTo(r, r, 0, false, true, cx - r, cy).ArcTo(r, r, 0, false, true, cx + r, cy).Close();

    /// <summary>A rectangle, optionally rounded, as SVG <c>&lt;rect&gt;</c>.</summary>
    public PathBuilder Rect(float x, float y, float w, float h, float r = 0)
    {
        r = Math.Clamp(r, 0, MathF.Min(w, h) * 0.5f);
        if (r <= 0) return MoveTo(x, y).LineTo(x + w, y).LineTo(x + w, y + h).LineTo(x, y + h).Close();
        return MoveTo(x + r, y).LineTo(x + w - r, y).ArcTo(r, r, 0, false, true, x + w, y + r)
            .LineTo(x + w, y + h - r).ArcTo(r, r, 0, false, true, x + w - r, y + h)
            .LineTo(x + r, y + h).ArcTo(r, r, 0, false, true, x, y + h - r)
            .LineTo(x, y + r).ArcTo(r, r, 0, false, true, x + r, y).Close();
    }

    /// <summary>A registered path in this view box.</summary>
    public VectorPath Build(RectF viewBox, FillRule fill = FillRule.NonZero, PathStroke stroke = default)
    {
        // A trailing move draws nothing.
        if (_verbs.Count > 0 && _verbs[^1] == PathVerb.Move)
        {
            _verbs.RemoveAt(_verbs.Count - 1);
            _points.RemoveAt(_points.Count - 1);
        }
        return new VectorPath([.. _verbs], [.. _points], viewBox, fill, stroke);
    }

    public VectorPath Build(float viewBoxSize = 24, FillRule fill = FillRule.NonZero, PathStroke stroke = default) =>
        Build(new RectF(0, 0, viewBoxSize, viewBoxSize), fill, stroke);
}

/// <summary>SVG path data grammar (SVG 2, 9.3.9) into a <see cref="PathBuilder"/>.</summary>
internal ref struct SvgPathParser(string data, PathBuilder b)
{
    private int _i;
    private Vector2 _lastControl; // the last cubic's second control point, or quadratic's control point
    private char _lastCommand;

    public void Run()
    {
        char cmd = '\0';
        SkipSeparators();
        while (_i < data.Length)
        {
            char c = data[_i];
            if (char.IsAsciiLetter(c))
            {
                cmd = c;
                _i++;
            }
            else if (cmd == '\0') throw Error("expected a command");
            else if (cmd is 'Z' or 'z') throw Error("Z takes no arguments");
            // Otherwise: the previous command repeats (after M, an implicit L).
            Command(cmd);
            if (cmd == 'M') cmd = 'L';
            else if (cmd == 'm') cmd = 'l';
            SkipSeparators();
        }
    }

    private void Command(char cmd)
    {
        bool rel = char.IsAsciiLetterLower(cmd);
        Vector2 cur = b.Current, o = rel ? cur : default;
        char upper = char.ToUpperInvariant(cmd);
        switch (upper)
        {
            case 'M':
            {
                Vector2 p = o + Point();
                b.MoveTo(p.X, p.Y);
                break;
            }
            case 'L':
            {
                Vector2 p = o + Point();
                b.LineTo(p.X, p.Y);
                break;
            }
            case 'H':
                b.LineTo(o.X + Number(), cur.Y);
                break;
            case 'V':
                b.LineTo(cur.X, o.Y + Number());
                break;
            case 'C':
            {
                Vector2 c1 = o + Point(), c2 = o + Point(), p = o + Point();
                b.CubicTo(c1.X, c1.Y, c2.X, c2.Y, p.X, p.Y);
                _lastControl = c2;
                break;
            }
            case 'S':
            {
                Vector2 c1 = _lastCommand is 'C' or 'S' ? 2 * cur - _lastControl : cur;
                Vector2 c2 = o + Point(), p = o + Point();
                b.CubicTo(c1.X, c1.Y, c2.X, c2.Y, p.X, p.Y);
                _lastControl = c2;
                break;
            }
            case 'Q':
            {
                Vector2 c = o + Point(), p = o + Point();
                b.QuadTo(c.X, c.Y, p.X, p.Y);
                _lastControl = c;
                break;
            }
            case 'T':
            {
                Vector2 c = _lastCommand is 'Q' or 'T' ? 2 * cur - _lastControl : cur;
                Vector2 p = o + Point();
                b.QuadTo(c.X, c.Y, p.X, p.Y);
                _lastControl = c;
                break;
            }
            case 'A':
            {
                float rx = Number(), ry = Number(), rot = Number();
                bool large = Flag(), sweep = Flag();
                Vector2 p = o + Point();
                b.ArcTo(rx, ry, rot, large, sweep, p.X, p.Y);
                break;
            }
            case 'Z':
                b.Close();
                break;
            default:
                throw Error($"unknown command '{cmd}'");
        }
        _lastCommand = upper;
    }

    private Vector2 Point()
    {
        float x = Number();
        return new Vector2(x, Number());
    }

    private bool Flag()
    {
        SkipSeparators();
        if (_i < data.Length && data[_i] is '0' or '1') return data[_i++] == '1';
        throw Error("expected a flag (0 or 1)");
    }

    private float Number()
    {
        SkipSeparators();
        int start = _i;
        if (_i < data.Length && data[_i] is '+' or '-') _i++;
        bool digits = false, dot = false;
        while (_i < data.Length)
        {
            char c = data[_i];
            if (char.IsAsciiDigit(c)) digits = true;
            else if (c == '.' && !dot) dot = true;
            else break;
            _i++;
        }
        if (!digits) throw Error("expected a number");
        if (_i < data.Length && data[_i] is 'e' or 'E')
        {
            int save = _i++;
            if (_i < data.Length && data[_i] is '+' or '-') _i++;
            if (_i < data.Length && char.IsAsciiDigit(data[_i]))
                while (_i < data.Length && char.IsAsciiDigit(data[_i])) _i++;
            else _i = save;
        }
        return float.Parse(data.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private void SkipSeparators()
    {
        while (_i < data.Length && (data[_i] is ' ' or ',' or '\t' or '\n' or '\r' or '\f')) _i++;
    }

    private readonly FormatException Error(string what) => new($"SVG path data: {what} at {_i}.");
}
