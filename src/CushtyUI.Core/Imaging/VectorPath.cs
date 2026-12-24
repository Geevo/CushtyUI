using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;

namespace CushtyUI.Imaging;

/// <summary>How a filled path decides what is inside where its outlines overlap (SVG <c>fill-rule</c>).</summary>
public enum FillRule : byte
{
    /// <summary>Inside unless the outlines round it cancel out: a hole is drawn the other way round.</summary>
    NonZero,
    /// <summary>Inside where an odd number of outlines go round it: any outline within another is a hole.</summary>
    EvenOdd,
}

/// <summary>The shape of an open stroke's ends (SVG <c>stroke-linecap</c>).</summary>
public enum LineCap : byte
{
    /// <summary>Cut square at the end point.</summary>
    Butt,
    /// <summary>A half circle past the end point.</summary>
    Round,
    /// <summary>Half a line's width past the end point, cut square.</summary>
    Square,
}

/// <summary>The shape of a stroke's corners (SVG <c>stroke-linejoin</c>).</summary>
public enum LineJoin : byte
{
    /// <summary>Carried on to a sharp point.</summary>
    Miter,
    /// <summary>Rounded off.</summary>
    Round,
    /// <summary>Cut off flat.</summary>
    Bevel,
}

/// <summary>A path's stroke: width in view-box units; 0 = the path is filled.</summary>
public readonly record struct PathStroke(float Width, LineCap Cap = LineCap.Butt, LineJoin Join = LineJoin.Miter,
    float MiterLimit = 4)
{
    /// <summary>The path is filled rather than drawn as a line: <see cref="Width"/> is 0.</summary>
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
    private static readonly Lock RegistryLock = new();
    // Every path by id, held weakly: one the app and every element showing it have let go of is collected, its id
    // then finding nothing. Dead ids are swept as paths are made, once there are twice as many as were alive.
    private static readonly Dictionary<int, WeakReference<VectorPath>> ById = [];
    private static readonly Remembered<(string, RectF, FillRule)> Parsed = new();
    private static readonly Remembered<(Shape, RectF, float, RectF)> Shapes = new();
    private static int s_nextId;
    private static int s_sweepAt = 64;

    private readonly PathVerb[] _verbs;
    private readonly Vector2[] _points;
    private readonly IconLayer[] _layers = [];

    // A themed icon's layers in each theme it has been drawn under: one bitmap per theme, made once.
    private Dictionary<object, VectorPath>? _themed;

    // The path in each stroke asked of it (WithStroke), kept with it and collected with it.
    private Dictionary<PathStroke, VectorPath>? _stroked;

    // A directional path's mirror image, made the first time a window right to left draws it.
    private VectorPath? _turned;

    private enum Shape : byte { Circle, Rect }

    internal VectorPath(
        PathVerb[] verbs, Vector2[] points, RectF viewBox, FillRule fill, PathStroke stroke, IconLayer[]? layers = null,
        bool registered = true)
    {
        if (!(viewBox.Width > 0) || !(viewBox.Height > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(viewBox), "The view box must have a positive size.");
        }

        _verbs = verbs;
        _points = points;
        _layers = layers ?? [];
        ViewBox = viewBox;
        Fill = fill;
        Stroke = stroke;
        if (!registered)
        {
            return;
        }

        lock (RegistryLock)
        {
            Id = ++s_nextId;
            if (ById.Count >= s_sweepAt)
            {
                SweepCollected();
            }

            ById[Id] = new WeakReference<VectorPath>(this);
        }
    }

    // Forgets the ids of paths collected, and sweeps again once there are twice as many as are left.
    private static void SweepCollected()
    {
        foreach ((int id, WeakReference<VectorPath> reference) in ById)
        {
            if (!reference.TryGetTarget(out _))
            {
                ById.Remove(id);
            }
        }

        s_sweepAt = Math.Max(64, ById.Count * 2);
    }

    /// <summary>How many paths are registered and not yet collected (tests).</summary>
    internal static int LiveCount
    {
        get
        {
            lock (RegistryLock)
            {
                int live = 0;
                foreach (WeakReference<VectorPath> reference in ById.Values)
                {
                    if (reference.TryGetTarget(out _))
                    {
                        live++;
                    }
                }

                return live;
            }
        }
    }

    /// <summary>
    /// Unique, positive; what the compositor is sent. 0 for a path made only to be rasterized once, which is kept
    /// nowhere (<see cref="PathBuilder.BuildUnregistered"/>).
    /// </summary>
    public int Id { get; }

    /// <summary>
    /// The coordinate space of the points; the element draws it scaled to fit its box (aspect kept, centred).
    /// </summary>
    public RectF ViewBox { get; }

    /// <summary>Which parts are inside, where the path crosses or surrounds itself.</summary>
    public FillRule Fill { get; }

    /// <summary>A stroke width of 0: filled.</summary>
    public PathStroke Stroke { get; }

    /// <summary>
    /// The path's steps in order: move, line, curve or close. Their points are in <see cref="Points"/>.
    /// </summary>
    public ReadOnlySpan<PathVerb> Verbs => _verbs;

    /// <summary>One per Move and Line, three per Cubic, none per Close.</summary>
    public ReadOnlySpan<Vector2> Points => _points;

    /// <summary>The path with this stroke instead of a fill (the same object each time for the same stroke).</summary>
    public VectorPath WithStroke(float width, LineCap cap = LineCap.Butt, LineJoin join = LineJoin.Miter,
        float miterLimit = 4)
    {
        var stroke = new PathStroke(width, cap, join, miterLimit);
        if (stroke == Stroke)
        {
            return this;
        }

        lock (RegistryLock)
        {
            if (_stroked != null && _stroked.TryGetValue(stroke, out VectorPath? cached))
            {
                return cached;
            }
        }

        var path = new VectorPath(_verbs, _points, ViewBox, Fill, stroke) { TurnsRound = TurnsRound };
        lock (RegistryLock)
        {
            _stroked ??= [];
            return _stroked.TryAdd(stroke, path) ? path : _stroked[stroke];
        }
    }

    /// <summary>
    /// It points along a line, an arrow or a chevron for back and forward: in a window laid out right to left it's
    /// drawn turned round (<see cref="Turned"/>), as the line it points along is. See <see cref="Directional"/>.
    /// </summary>
    public bool TurnsRound { get; private init; }

    /// <summary>
    /// The same path marked as pointing along a line, <c>Parse("M5 12h14M13 6l6 6-6 6").Directional()</c> for a
    /// forward arrow: it points left where the window is laid out right to left, as in Arabic.
    /// </summary>
    public VectorPath Directional() =>
        TurnsRound ? this : new VectorPath(_verbs, _points, ViewBox, Fill, Stroke, _layers) { TurnsRound = true };

    /// <summary>Its mirror image across the middle of its view box, made once.</summary>
    public VectorPath Turned
    {
        get
        {
            if (_turned != null)
            {
                return _turned;
            }

            var points = new Vector2[_points.Length];
            float across = (2 * ViewBox.X) + ViewBox.Width;
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = new Vector2(across - _points[i].X, _points[i].Y);
            }

            var turned = new VectorPath(_verbs, points, ViewBox, Fill, Stroke, _layers) { _turned = this };
            lock (RegistryLock)
            {
                _turned ??= turned;
                return _turned;
            }
        }
    }

    /// <summary>The registered path with this id, or null once it was let go of and collected.</summary>
    public static VectorPath? Find(int id)
    {
        lock (RegistryLock)
        {
            return ById.TryGetValue(id, out WeakReference<VectorPath>? reference)
                && reference.TryGetTarget(out VectorPath? path)
                ? path
                : null;
        }
    }

    /// <summary>
    /// The layers of an icon made with <see cref="Layered(float, IconLayer[])"/>, drawn in turn, each over the one
    /// before; empty for a plain path, which is drawn in the element's text colour.
    /// </summary>
    public ReadOnlySpan<IconLayer> Layers => _layers;

    /// <summary>
    /// An icon of several paths in colours of their own, as an SVG of filled shapes is: a file's sheet, its folded
    /// corner and a coloured mark, or a folder's back and front in two shades with a gradient. <c>ui.Icon</c> draws it
    /// as one element, rasterized once per size into the colour atlas as emoji are; the element's text colour no
    /// longer tints it, but its opacity still fades it. Each layer's path is in the same square view box from (0, 0).
    /// Make it once and keep it, not in <c>Render</c>: each call makes a new path, rasterized anew. One let go of (a
    /// diagram's, edited) is collected once no element shows it.
    /// </summary>
    public static VectorPath Layered(float viewBoxSize, params IconLayer[] layers) =>
        Layered(new RectF(0, 0, viewBoxSize, viewBoxSize), layers);

    /// <inheritdoc cref="Layered(float, IconLayer[])"/>
    public static VectorPath Layered(RectF viewBox, params IconLayer[] layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        if (layers.Length == 0)
        {
            throw new ArgumentException("A layered icon needs at least one layer.", nameof(layers));
        }

        foreach (IconLayer layer in layers)
        {
            ArgumentNullException.ThrowIfNull(layer.Path, nameof(layers));
            if (layer.Path.ViewBox != viewBox)
            {
                throw new ArgumentException(
                    $"Each layer's path must be in the icon's view box {viewBox}; one is in {layer.Path.ViewBox}.",
                    nameof(layers));
            }

            if (layer.Path.Layers.Length > 0)
            {
                throw new ArgumentException("A layer is a plain path, not a layered icon.", nameof(layers));
            }

            if (layer.Clip is { } clip && clip.ViewBox != viewBox)
            {
                throw new ArgumentException(
                    $"A layer's clip must be in the icon's view box {viewBox}; one is in {clip.ViewBox}.",
                    nameof(layers));
            }
        }

        return new VectorPath([], [], viewBox, FillRule.NonZero, default, [.. layers]);
    }

    /// <summary>Whether a layer takes its colour from the theme (<see cref="IconLayer.ThemeColor"/>).</summary>
    public bool Themed => HasThemedLayer();

    private bool HasThemedLayer()
    {
        foreach (IconLayer layer in _layers)
        {
            if (layer.ThemeColor != null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The icon with each themed layer in <paramref name="theme"/>'s colour: itself if no layer is themed. Made once
    /// per theme and kept, so <c>ui.Icon</c> calls it each render; a theme change draws the new colours at once rather
    /// than fading them, as the icon is one bitmap.
    /// </summary>
    public VectorPath ForTheme(object theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (_layers.Length == 0 || !HasThemedLayer())
        {
            return this;
        }

        lock (RegistryLock)
        {
            _themed ??= new Dictionary<object, VectorPath>(ReferenceEqualityComparer.Instance);
            if (_themed.TryGetValue(theme, out VectorPath? made))
            {
                return made;
            }
        }

        var layers = new IconLayer[_layers.Length];
        for (int i = 0; i < layers.Length; i++)
        {
            IconLayer layer = _layers[i];
            layers[i] = layer.ThemeColor is { } color ? layer with { Color = color(theme), ThemeColor = null } : layer;
        }

        var variant = new VectorPath([], [], ViewBox, FillRule.NonZero, default, layers);
        lock (RegistryLock)
        {
            return _themed.TryAdd(theme, variant) ? variant : _themed[theme];
        }
    }

    /// <summary>
    /// A circle, as SVG <c>&lt;circle cx cy r&gt;</c>, in a square view box from (0, 0). The same arguments return the
    /// same path, so it can be called in <c>Render</c>.
    /// </summary>
    public static VectorPath Circle(float cx, float cy, float radius, float viewBoxSize = 24) =>
        Cached(Shape.Circle, new RectF(cx, cy, radius, 0), 0, new RectF(0, 0, viewBoxSize, viewBoxSize));

    /// <summary>
    /// A rectangle, its corners rounded by <paramref name="radius"/>, as SVG <c>&lt;rect x y width height rx&gt;</c>,
    /// in a square view box from (0, 0). The same arguments return the same path, so it can be called in <c>Render</c>.
    /// </summary>
    public static VectorPath Rect(
        float x, float y, float width, float height, float radius = 0, float viewBoxSize = 24) =>
        Cached(Shape.Rect, new RectF(x, y, width, height), radius, new RectF(0, 0, viewBoxSize, viewBoxSize));

    // place holds a circle's centre and radius (its width), or a rectangle's place and size.
    private static VectorPath Cached(Shape shape, RectF place, float radius, RectF viewBox)
    {
        var key = (shape, place, radius, viewBox);
        lock (RegistryLock)
        {
            if (Shapes.TryGet(key, out VectorPath? cached))
            {
                return cached;
            }
        }

        PathBuilder builder = shape == Shape.Circle
            ? new PathBuilder().Circle(place.X, place.Y, place.Width)
            : new PathBuilder().Rect(place.X, place.Y, place.Width, place.Height, radius);
        VectorPath path = builder.Build(viewBox);
        lock (RegistryLock)
        {
            return Shapes.Add(key, path);
        }
    }

    // Paths remembered by what made them, held weakly as the registry holds them: the same arguments give the same
    // path while anything holds it (the app, or an element showing it), and one let go of is made again if asked for.
    // Used under RegistryLock.
    private sealed class Remembered<TKey> where TKey : notnull
    {
        private readonly Dictionary<TKey, WeakReference<VectorPath>> _paths = [];
        private int _sweepAt = 64;

        public bool TryGet(TKey key, [NotNullWhen(true)] out VectorPath? path)
        {
            path = null;
            return _paths.TryGetValue(key, out WeakReference<VectorPath>? reference)
                && reference.TryGetTarget(out path);
        }

        // The path remembered for the key if one still is, else this one, remembered from now.
        public VectorPath Add(TKey key, VectorPath path)
        {
            if (TryGet(key, out VectorPath? remembered))
            {
                return remembered;
            }

            if (_paths.Count >= _sweepAt)
            {
                foreach ((TKey made, WeakReference<VectorPath> reference) in _paths)
                {
                    if (!reference.TryGetTarget(out _))
                    {
                        _paths.Remove(made);
                    }
                }

                _sweepAt = Math.Max(64, _paths.Count * 2);
            }

            _paths[key] = new WeakReference<VectorPath>(path);
            return path;
        }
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
        lock (RegistryLock)
        {
            if (Parsed.TryGet((data, viewBox, fill), out VectorPath? cached))
            {
                return cached;
            }
        }

        var builder = new PathBuilder();
        new SvgPathParser(data, builder).Run();
        VectorPath path = builder.Build(viewBox, fill);
        lock (RegistryLock)
        {
            return Parsed.Add((data, viewBox, fill), path);
        }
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
        var builder = new PathBuilder();
        new SvgPathParser(data, builder).Run();
        RectF bounds = builder.Bounds;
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
            if (_layers.Length > 0)
            {
                RectF all = _layers[0].Path.Bounds;
                foreach (IconLayer layer in _layers.AsSpan(1))
                {
                    all = all.Union(layer.Path.Bounds);
                }

                return all;
            }

            if (_points.Length == 0)
            {
                return default;
            }

            Vector2 min = _points[0], max = _points[0];
            foreach (Vector2 point in _points)
            {
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }

            return new RectF(min.X, min.Y, max.X - min.X, max.Y - min.Y);
        }
    }

    /// <summary>The path back as SVG path data (absolute M, L, C and Z), for tests and logs.</summary>
    public override string ToString()
    {
        var text = new System.Text.StringBuilder();
        int pointIndex = 0;
        foreach (PathVerb verb in _verbs)
        {
            if (text.Length > 0)
            {
                text.Append(' ');
            }

            switch (verb)
            {
                case PathVerb.Move:
                    text.Append('M');
                    Append(text, _points[pointIndex++]);
                    break;
                case PathVerb.Line:
                    text.Append('L');
                    Append(text, _points[pointIndex++]);
                    break;
                case PathVerb.Cubic:
                    text.Append('C');
                    Append(text, _points[pointIndex++]);
                    text.Append(' ');
                    Append(text, _points[pointIndex++]);
                    text.Append(' ');
                    Append(text, _points[pointIndex++]);
                    break;
                default:
                    text.Append('Z');
                    break;
            }
        }

        return text.ToString();

        static void Append(System.Text.StringBuilder text, Vector2 point) =>
            text.Append(MathF.Round(point.X, 3).ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(MathF.Round(point.Y, 3).ToString(CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// One layer of a layered icon (<see cref="VectorPath.Layered(float, IconLayer[])"/>): a path filled with a colour,
/// <c>new IconLayer(sheet, paper)</c>, with a colour from the theme, <c>new IconLayer(sheet, ThemeColor: theme =>
/// theme.Field)</c>, or with a linear gradient across it, <c>new IconLayer(front, Gradient: ...)</c>; and cut to
/// <see cref="Clip"/>'s shape if it has one, as SVG's <c>clip-path</c>.
/// </summary>
/// <param name="Path">The layer's shape, in the icon's view box.</param>
/// <param name="Color">Its colour, unless it has a theme colour or a gradient.</param>
/// <param name="Gradient">A gradient across it in place of a colour.</param>
/// <param name="ThemeColor">Its colour in a theme: <c>ui.Icon</c> draws the icon in the window's theme.</param>
/// <param name="Clip">A shape in the icon's view box that the layer is cut to.</param>
public readonly record struct IconLayer(
    VectorPath Path,
    ColorF Color = default,
    IconGradient? Gradient = null,
    Func<object, ColorF>? ThemeColor = null,
    VectorPath? Clip = null);

/// <summary>
/// A linear gradient across an icon layer, as SVG's <c>&lt;linearGradient&gt;</c>: <see cref="From"/> where it is
/// <see cref="Start"/>, <see cref="To"/> where it is <see cref="End"/>, and the colours held beyond them. The points
/// are in the view box's coordinates, as SVG's <c>gradientUnits="userSpaceOnUse"</c>, or with
/// <see cref="InShapeBounds"/> fractions of the layer's bounds from (0, 0) at its top left to (1, 1) at its bottom
/// right, as SVG's default <c>objectBoundingBox</c>, so a diagonal is skewed with a box that isn't square.
/// </summary>
public readonly record struct IconGradient(
    Vector2 From,
    Vector2 To,
    ColorF Start,
    ColorF End,
    bool InShapeBounds = false)
{
    /// <summary>
    /// From top to bottom of the layer's shape, as SVG's <c>x1="0" y1="0" x2="0" y2="1"</c> in bounding-box units.
    /// </summary>
    public static IconGradient Down(ColorF start, ColorF end) =>
        new(Vector2.Zero, Vector2.UnitY, start, end, InShapeBounds: true);

    /// <summary>From left to right of the layer's shape, in bounding-box units.</summary>
    public static IconGradient Across(ColorF start, ColorF end) =>
        new(Vector2.Zero, Vector2.UnitX, start, end, InShapeBounds: true);
}

/// <summary>Builds a <see cref="VectorPath"/> from moves, lines, curves and arcs.</summary>
public sealed class PathBuilder
{
    private readonly List<PathVerb> _verbs = [];
    private readonly List<Vector2> _points = [];
    private Vector2 _current, _start;
    private bool _open; // a Move began the current subpath

    /// <summary>Where the path has got to: the next line or curve starts here.</summary>
    public Vector2 Current => _current;

    /// <summary>The bounds of the points so far (control points included).</summary>
    internal RectF Bounds
    {
        get
        {
            if (_points.Count == 0)
            {
                return default;
            }

            Vector2 min = _points[0], max = _points[0];
            foreach (Vector2 point in _points)
            {
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }

            return new RectF(min.X, min.Y, max.X - min.X, max.Y - min.Y);
        }
    }

    /// <summary>Lifts the pen and starts a new shape at a point.</summary>
    public PathBuilder MoveTo(float x, float y)
    {
        // A move right after a move replaces it.
        if (_verbs.Count > 0 && _verbs[^1] == PathVerb.Move)
        {
            _points[^1] = new(x, y);
        }
        else
        {
            _verbs.Add(PathVerb.Move);
            _points.Add(new(x, y));
        }

        _current = _start = new(x, y);
        _open = true;
        return this;
    }

    private void EnsureOpen()
    {
        if (!_open)
        {
            MoveTo(_current.X, _current.Y);
        }
    }

    /// <summary>A straight line from <see cref="Current"/> to a point.</summary>
    public PathBuilder LineTo(float x, float y)
    {
        EnsureOpen();
        _verbs.Add(PathVerb.Line);
        _points.Add(_current = new(x, y));
        return this;
    }

    /// <summary>
    /// A curve from <see cref="Current"/> to (<paramref name="x"/>, <paramref name="y"/>), pulled towards the two
    /// control points: SVG's <c>C</c>.
    /// </summary>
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
        Vector2 p0 = _current, control = new(x1, y1), end = new(x, y);
        Vector2 c1 = p0 + (control - p0) * (2f / 3), c2 = end + (control - end) * (2f / 3);
        return CubicTo(c1.X, c1.Y, c2.X, c2.Y, x, y);
    }

    /// <summary>An SVG elliptical arc to (x, y) (the <c>A</c> command), as up to four cubics.</summary>
    public PathBuilder ArcTo(float rx, float ry, float rotationDegrees, bool largeArc, bool sweep, float x, float y)
    {
        EnsureOpen();
        Vector2 p0 = _current, p1 = new(x, y);
        if (p0 == p1)
        {
            return this;
        }

        rx = MathF.Abs(rx);
        ry = MathF.Abs(ry);
        if (rx == 0 || ry == 0)
        {
            return LineTo(x, y);
        }
        // SVG implementation notes, F.6.5: endpoint to centre parameterisation.
        double phi = rotationDegrees * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (p0.X - p1.X) * 0.5, dy = (p0.Y - p1.Y) * 0.5;
        double x1p = cos * dx + sin * dy, y1p = -sin * dx + cos * dy;
        double radiusXSquared = (double)rx * rx;
        double radiusYSquared = (double)ry * ry;
        double lambda = x1p * x1p / radiusXSquared + y1p * y1p / radiusYSquared;
        if (lambda > 1)
        {
            double scale = Math.Sqrt(lambda);
            rx = (float)(rx * scale);
            ry = (float)(ry * scale);
            radiusXSquared = (double)rx * rx;
            radiusYSquared = (double)ry * ry;
        }

        double numerator = radiusXSquared * radiusYSquared
            - radiusXSquared * y1p * y1p
            - radiusYSquared * x1p * x1p;
        double denominator = radiusXSquared * y1p * y1p + radiusYSquared * x1p * x1p;
        double sign = largeArc == sweep ? -1 : 1;
        double coef = denominator == 0 ? 0 : Math.Sqrt(Math.Max(0, numerator / denominator)) * sign;
        double cxp = coef * rx * y1p / ry, cyp = -coef * ry * x1p / rx;
        double cx = cos * cxp - sin * cyp + (p0.X + p1.X) * 0.5, cy = sin * cxp + cos * cyp + (p0.Y + p1.Y) * 0.5;
        double theta1 = Angle(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry);
        double delta = Angle((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry);
        if (!sweep && delta > 0)
        {
            delta -= 2 * Math.PI;
        }
        else if (sweep && delta < 0)
        {
            delta += 2 * Math.PI;
        }

        int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI / 2) - 1e-9));
        double step = delta / segments, handleLength = 4.0 / 3 * Math.Tan(step / 4);
        double angle = theta1;
        for (int i = 0; i < segments; i++)
        {
            double c1 = Math.Cos(angle), s1 = Math.Sin(angle), c2 = Math.Cos(angle + step), s2 = Math.Sin(angle + step);
            // Unit-circle control points, then scaled, rotated and moved to the centre.
            (double ax, double ay) = Map(c1 - handleLength * s1, s1 + handleLength * c1);
            (double bx, double by) = Map(c2 + handleLength * s2, s2 - handleLength * c2);
            (double ex, double ey) = i == segments - 1 ? (x, y) : Map(c2, s2);
            CubicTo((float)ax, (float)ay, (float)bx, (float)by, (float)ex, (float)ey);
            angle += step;
        }

        return this;

        (double, double) Map(double ux, double uy) =>
            (cx + cos * rx * ux - sin * ry * uy, cy + sin * rx * ux + cos * ry * uy);

        static double Angle(double ux, double uy, double vx, double vy)
        {
            double angle = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
            return angle;
        }
    }

    /// <summary>A straight line back to where this shape started, joined there.</summary>
    public PathBuilder Close()
    {
        if (_open && _verbs.Count > 0 && _verbs[^1] != PathVerb.Move)
        {
            _verbs.Add(PathVerb.Close);
        }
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

    /// <summary>
    /// Adds SVG path data (<c>d</c>), as <see cref="VectorPath.Parse(string, float, FillRule)"/> reads it, to what is
    /// built so far: a glyph that is a circle or a rounded rectangle and a few strokes,
    /// <c>new PathBuilder().Circle(11, 11, 7).Path("M16 16l5 5")</c>. Throws <see cref="FormatException"/> on malformed
    /// data.
    /// </summary>
    public PathBuilder Path(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        new SvgPathParser(data, this).Run();
        return this;
    }

    /// <summary>A circle (two arcs), as SVG <c>&lt;circle&gt;</c>.</summary>
    public PathBuilder Circle(float cx, float cy, float radius) =>
        MoveTo(cx + radius, cy).ArcTo(radius, radius, 0, false, true, cx - radius, cy)
            .ArcTo(radius, radius, 0, false, true, cx + radius, cy).Close();

    /// <summary>A rectangle, optionally rounded, as SVG <c>&lt;rect&gt;</c>.</summary>
    public PathBuilder Rect(float x, float y, float width, float height, float radius = 0)
    {
        radius = Math.Clamp(radius, 0, MathF.Min(width, height) * 0.5f);
        if (radius <= 0)
        {
            return MoveTo(x, y).LineTo(x + width, y).LineTo(x + width, y + height).LineTo(x, y + height).Close();
        }

        return MoveTo(x + radius, y).LineTo(x + width - radius, y)
            .ArcTo(radius, radius, 0, false, true, x + width, y + radius)
            .LineTo(x + width, y + height - radius)
            .ArcTo(radius, radius, 0, false, true, x + width - radius, y + height)
            .LineTo(x + radius, y + height).ArcTo(radius, radius, 0, false, true, x, y + height - radius)
            .LineTo(x, y + radius).ArcTo(radius, radius, 0, false, true, x + radius, y).Close();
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

    /// <summary>
    /// A registered path in a square view box from 0 to <paramref name="viewBoxSize"/>, as icons are drawn in.
    /// </summary>
    public VectorPath Build(float viewBoxSize = 24, FillRule fill = FillRule.NonZero, PathStroke stroke = default) =>
        Build(new RectF(0, 0, viewBoxSize, viewBoxSize), fill, stroke);

    /// <summary>
    /// The path with every point moved by <paramref name="transform"/>, for one rasterization: it has no
    /// <see cref="VectorPath.Id"/> and no list keeps it, so drawing a file's thousand shapes leaves nothing behind.
    /// </summary>
    internal VectorPath BuildUnregistered(RectF viewBox, FillRule fill, PathStroke stroke, Matrix3x2 transform)
    {
        var points = new Vector2[_points.Count];
        for (int index = 0; index < points.Length; index++)
        {
            points[index] = Vector2.Transform(_points[index], transform);
        }

        return new VectorPath([.. _verbs], points, viewBox, fill, stroke, registered: false);
    }

    /// <summary>Empties the builder, to build another path with it.</summary>
    internal void Clear()
    {
        _verbs.Clear();
        _points.Clear();
        _current = default;
        _start = default;
        _open = false;
    }
}

/// <summary>SVG path data grammar (SVG 2, 9.3.9) into a <see cref="PathBuilder"/>.</summary>
internal ref struct SvgPathParser(string data, PathBuilder builder)
{
    private int _position;
    private Vector2 _lastControl; // the last cubic's second control point, or quadratic's control point
    private char _lastCommand;

    public void Run()
    {
        char command = '\0';
        SkipSeparators();
        while (_position < data.Length)
        {
            char character = data[_position];
            if (char.IsAsciiLetter(character))
            {
                command = character;
                _position++;
            }
            else if (command == '\0')
            {
                throw Error("expected a command");
            }
            else if (command is 'Z' or 'z')
            {
                throw Error("Z takes no arguments");
            }
            // Otherwise: the previous command repeats (after M, an implicit L).
            Command(command);
            if (command == 'M')
            {
                command = 'L';
            }
            else if (command == 'm')
            {
                command = 'l';
            }

            SkipSeparators();
        }
    }

    private void Command(char command)
    {
        bool relative = char.IsAsciiLetterLower(command);
        Vector2 current = builder.Current, origin = relative ? current : default;
        char upper = char.ToUpperInvariant(command);
        switch (upper)
        {
            case 'M':
                {
                    Vector2 point = origin + Point();
                    builder.MoveTo(point.X, point.Y);
                    break;
                }
            case 'L':
                {
                    Vector2 point = origin + Point();
                    builder.LineTo(point.X, point.Y);
                    break;
                }
            case 'H':
                builder.LineTo(origin.X + Number(), current.Y);
                break;
            case 'V':
                builder.LineTo(current.X, origin.Y + Number());
                break;
            case 'C':
                {
                    Vector2 c1 = origin + Point(), c2 = origin + Point(), end = origin + Point();
                    builder.CubicTo(c1.X, c1.Y, c2.X, c2.Y, end.X, end.Y);
                    _lastControl = c2;
                    break;
                }
            case 'S':
                {
                    Vector2 c1 = _lastCommand is 'C' or 'S' ? 2 * current - _lastControl : current;
                    Vector2 c2 = origin + Point(), end = origin + Point();
                    builder.CubicTo(c1.X, c1.Y, c2.X, c2.Y, end.X, end.Y);
                    _lastControl = c2;
                    break;
                }
            case 'Q':
                {
                    Vector2 control = origin + Point(), end = origin + Point();
                    builder.QuadTo(control.X, control.Y, end.X, end.Y);
                    _lastControl = control;
                    break;
                }
            case 'T':
                {
                    Vector2 control = _lastCommand is 'Q' or 'T' ? 2 * current - _lastControl : current;
                    Vector2 end = origin + Point();
                    builder.QuadTo(control.X, control.Y, end.X, end.Y);
                    _lastControl = control;
                    break;
                }
            case 'A':
                {
                    float rx = Number(), ry = Number(), rot = Number();
                    bool large = Flag(), sweep = Flag();
                    Vector2 end = origin + Point();
                    builder.ArcTo(rx, ry, rot, large, sweep, end.X, end.Y);
                    break;
                }
            case 'Z':
                builder.Close();
                break;
            default:
                throw Error($"unknown command '{command}'");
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
        if (_position < data.Length && data[_position] is '0' or '1')
        {
            return data[_position++] == '1';
        }

        throw Error("expected a flag (0 or 1)");
    }

    private float Number()
    {
        SkipSeparators();
        int start = _position;
        if (_position < data.Length && data[_position] is '+' or '-')
        {
            _position++;
        }

        bool digits = false, dot = false;
        while (_position < data.Length)
        {
            char character = data[_position];
            if (char.IsAsciiDigit(character))
            {
                digits = true;
            }
            else if (character == '.' && !dot)
            {
                dot = true;
            }
            else
            {
                break;
            }

            _position++;
        }

        if (!digits)
        {
            throw Error("expected a number");
        }

        if (_position < data.Length && data[_position] is 'e' or 'E')
        {
            int save = _position++;
            if (_position < data.Length && data[_position] is '+' or '-')
            {
                _position++;
            }

            if (_position < data.Length && char.IsAsciiDigit(data[_position]))
            {
                while (_position < data.Length && char.IsAsciiDigit(data[_position]))
                {
                    _position++;
                }
            }
            else
            {
                _position = save;
            }
        }

        return float.Parse(data.AsSpan(start, _position - start), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private void SkipSeparators()
    {
        while (_position < data.Length && (data[_position] is ' ' or ',' or '\t' or '\n' or '\r' or '\f'))
        {
            _position++;
        }
    }

    private readonly FormatException Error(string what) => new($"SVG path data: {what} at {_position}.");
}
