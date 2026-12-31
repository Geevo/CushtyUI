using System.Globalization;
using System.Numerics;
using System.Text;

namespace CushtyUI.Imaging;

/// <summary>
/// Draws an SVG file to pixels with CushtyUI's own paths and rasterizer, in place of nanosvg: the shapes (path,
/// rect, circle, ellipse, line, polyline, polygon), groups and <c>use</c>, transforms, fills and strokes with
/// caps, joins and dashes, opacity, linear and radial gradients, presentation attributes, <c>style</c>
/// attributes and a style sheet's class, id and element rules, and lengths in any unit at 96 dots an inch.
/// Not drawn, as nanosvg did not draw them: text, images, clip paths, masks, patterns and filters.
/// </summary>
public static class SvgDecoder
{
    // The size a browser gives an SVG that states none.
    private const int DefaultWidth = 300;
    private const int DefaultHeight = 150;
    private const float DotsAnInch = 96;
    private const float FontSize = 16;
    private const int DeepestUse = 16;
    private const int GradientSteps = 256;

    /// <summary>
    /// Draws <paramref name="data"/> at the size its header states (<see cref="ImageHeader.TryReadSize"/>), or
    /// fitted into 300 by 150 where it states none. False, with <paramref name="error"/>, when it isn't SVG, has
    /// nothing with a size, or is larger than <paramref name="maxPixels"/>.
    /// </summary>
    public static bool TryDecode(
        ReadOnlySpan<byte> data, long maxPixels, out int width, out int height, out byte[] rgba, out string? error)
    {
        return TryDecode(
            data, maxPixels, drawnWidth: 0, drawnHeight: 0, out width, out height, out rgba, out error);
    }

    /// <summary>
    /// The same, fitted into <paramref name="drawnWidth"/> by <paramref name="drawnHeight"/> px rather than the
    /// size the file states, as a window's icon is; 0 for the stated size.
    /// </summary>
    public static bool TryDecode(
        ReadOnlySpan<byte> data, long maxPixels, int drawnWidth, int drawnHeight,
        out int width, out int height, out byte[] rgba, out string? error)
    {
        (width, height, rgba, error) = (0, 0, [], null);
        SvgElement? root = SvgXml.Parse(Encoding.UTF8.GetString(data));
        SvgElement? svg = root == null ? null : FindSvg(root, 0);
        if (svg == null)
        {
            error = "Not an SVG file.";
            return false;
        }

        var document = new Document(svg);
        bool sized = ImageHeader.TryReadSize(data, out long statedWidth, out long statedHeight);
        if (sized && (statedWidth > maxPixels || statedHeight > maxPixels || statedWidth * statedHeight > maxPixels))
        {
            error = $"{statedWidth}x{statedHeight} is larger than an image is let be";
            return false;
        }

        long targetWidth = sized ? statedWidth : DefaultWidth;
        long targetHeight = sized ? statedHeight : DefaultHeight;
        if (drawnWidth > 0 && drawnHeight > 0)
        {
            (targetWidth, targetHeight) = (drawnWidth, drawnHeight);
        }

        if (!document.Layout(targetWidth, targetHeight))
        {
            error = "The SVG has no size and draws nothing to take one from.";
            return false;
        }

        if ((long)document.PixelWidth * document.PixelHeight > maxPixels)
        {
            error = $"{document.PixelWidth}x{document.PixelHeight} is larger than an image is let be";
            return false;
        }

        (width, height) = (document.PixelWidth, document.PixelHeight);
        rgba = document.Draw();
        return true;
    }

    // The next number's text in a list of them, empty at its end. Between two there are spaces, a comma, or nothing
    // where a sign or a second point starts the next: "-384.57-499.8", ".5.5".
    internal static ReadOnlySpan<char> NextNumber(ReadOnlySpan<char> text, ref int at)
    {
        const string Separators = " ,\t\n\r";
        while (at < text.Length && Separators.Contains(text[at]))
        {
            at++;
        }

        int start = at;
        bool pointSeen = false; // or an exponent, which has none after it
        for (; at < text.Length && !Separators.Contains(text[at]); at++)
        {
            char character = text[at];
            bool signStarts = character is '+' or '-' && at > start && text[at - 1] is not ('e' or 'E');
            if (signStarts || (character == '.' && pointSeen))
            {
                break;
            }

            pointSeen |= character is '.' or 'e' or 'E';
        }

        return text[start..at];
    }

    private static SvgElement? FindSvg(SvgElement element, int depth)
    {
        if (element.Name == "svg")
        {
            return element;
        }

        foreach (SvgElement child in element.Children)
        {
            if (depth < 8 && FindSvg(child, depth + 1) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private enum PaintKind : byte
    {
        None,
        Colour,
        Gradient,
    }

    private readonly record struct Paint(PaintKind Kind, ColorF Colour, string? Gradient)
    {
        // Its colour is currentColor: that of the element it paints, which one inside may set anew.
        public bool IsCurrent { get; init; }

        public static Paint Of(ColorF colour)
        {
            return new Paint(PaintKind.Colour, colour, null);
        }

        public Paint For(ColorF current)
        {
            return IsCurrent ? this with { Colour = current } : this;
        }
    }

    // What an element inherits from the ones round it, and what it sets for itself.
    private struct Style
    {
        public Paint Fill;
        public Paint Stroke;
        public float FillOpacity;
        public float StrokeOpacity;
        public float Opacity;
        public float StrokeWidth;
        public LineCap Cap;
        public LineJoin Join;
        public float MiterLimit;
        public FillRule FillRule;
        public float[]? Dashes;
        public float DashOffset;
        public ColorF Colour;
        public bool Hidden;
        public Matrix3x2 Transform;

        public static Style Initial => new()
        {
            Fill = Paint.Of(new ColorF(0, 0, 0)),
            FillOpacity = 1,
            StrokeOpacity = 1,
            Opacity = 1,
            StrokeWidth = 1,
            MiterLimit = 4,
            Colour = new ColorF(0, 0, 0),
            Transform = Matrix3x2.Identity,
        };
    }

    private sealed class Document(SvgElement svg)
    {
        private readonly Dictionary<string, SvgElement> _byId = new(StringComparer.Ordinal);
        private readonly List<(string Selector, string Declarations)> _rules = [];
        private readonly Dictionary<SvgElement, uint[]?> _stopColours = [];
        private readonly PathBuilder _builder = new();
        private readonly PathRasterizer _rasterizer = new();
        private RectF _view;
        private Matrix3x2 _toPixels;
        private byte[] _pixels = [];

        // While the drawing's bounds are being taken rather than drawn.
        private bool _measuring;
        private Vector2 _boundsMin = new(float.MaxValue);
        private Vector2 _boundsMax = new(float.MinValue);

        public int PixelWidth { get; private set; }

        public int PixelHeight { get; private set; }

        // The size the file gives the picture, the box of its coordinates, and from them the pixels: fitted into
        // the target, keeping its shape, as SDL_image fitted nanosvg's.
        public bool Layout(long targetWidth, long targetHeight)
        {
            Index(svg, 0);
            bool hasView = TryViewBox(svg.Get("viewBox"), out _view);
            float width = Length(svg.Get("width"), 0, percentOf: 0);
            float height = Length(svg.Get("height"), 0, percentOf: 0);
            if (!hasView)
            {
                if (width > 0 && height > 0)
                {
                    _view = new RectF(0, 0, width, height);
                }
                else
                {
                    // Neither a size nor a view box: the picture is as large as what it draws.
                    _view = new RectF(0, 0, 100, 100);
                    _measuring = true;
                    _toPixels = Matrix3x2.Identity;
                    DrawChildren(svg, RootStyle(), 0);
                    _measuring = false;
                    _elementsDrawn = 0;
                    Vector2 extent = _boundsMax - _boundsMin;
                    if (!(extent.X > 0) || !(extent.Y > 0))
                    {
                        return false;
                    }

                    _view = new RectF(_boundsMin.X, _boundsMin.Y, extent.X, extent.Y);
                }
            }

            width = width > 0 ? width : _view.Width;
            height = height > 0 ? height : _view.Height;
            if (!(width > 0) || !(height > 0) || !(_view.Width > 0) || !(_view.Height > 0))
            {
                return false;
            }

            float scale = MathF.Min(targetWidth / width, targetHeight / height);
            float pixelWidth = MathF.Ceiling(width * scale);
            float pixelHeight = MathF.Ceiling(height * scale);
            if (!(pixelWidth >= 1) || !(pixelHeight >= 1) || pixelWidth > int.MaxValue || pixelHeight > int.MaxValue)
            {
                return false;
            }

            PixelWidth = (int)pixelWidth;
            PixelHeight = (int)pixelHeight;
            _toPixels = ViewToPixels(width * scale, height * scale, svg.Get("preserveAspectRatio"));
            return true;
        }

        // The view box onto the picture: by default scaled evenly to fit and centred, as preserveAspectRatio
        // xMidYMid meet.
        private Matrix3x2 ViewToPixels(float width, float height, string? aspect)
        {
            float scaleX = width / _view.Width;
            float scaleY = height / _view.Height;
            string setting = aspect ?? "xMidYMid meet";
            float alignX = 0.5f;
            float alignY = 0.5f;
            if (!setting.Contains("none", StringComparison.Ordinal))
            {
                bool slice = setting.Contains("slice", StringComparison.Ordinal);
                float even = slice ? MathF.Max(scaleX, scaleY) : MathF.Min(scaleX, scaleY);
                (scaleX, scaleY) = (even, even);
                alignX = setting.Contains("xMin", StringComparison.Ordinal) ? 0 : alignX;
                alignX = setting.Contains("xMax", StringComparison.Ordinal) ? 1 : alignX;
                alignY = setting.Contains("YMin", StringComparison.Ordinal) ? 0 : alignY;
                alignY = setting.Contains("YMax", StringComparison.Ordinal) ? 1 : alignY;
            }

            float offsetX = (width - (_view.Width * scaleX)) * alignX;
            float offsetY = (height - (_view.Height * scaleY)) * alignY;
            return Matrix3x2.CreateTranslation(-_view.X, -_view.Y) * Matrix3x2.CreateScale(scaleX, scaleY)
                * Matrix3x2.CreateTranslation(offsetX, offsetY);
        }

        // Every element by its id, and the style sheets' rules.
        private void Index(SvgElement element, int depth)
        {
            if (element.Get("id") is { Length: > 0 } id)
            {
                _byId.TryAdd(id, element);
            }

            if (element.Name == "style")
            {
                ReadStyleSheet(element.Text.ToString());
            }

            foreach (SvgElement child in element.Children)
            {
                if (depth < 64)
                {
                    Index(child, depth + 1);
                }
            }
        }

        // selector, selector { name: value; ... } with comments taken out.
        private void ReadStyleSheet(string css)
        {
            int at = 0;
            while (at < css.Length)
            {
                int open = css.IndexOf('{', at);
                int close = open < 0 ? -1 : css.IndexOf('}', open);
                if (close < 0)
                {
                    return;
                }

                string declarations = css[(open + 1)..close];
                foreach (string selector in css[at..open].Split(','))
                {
                    string trimmed = WithoutComments(selector).Trim();
                    if (trimmed.Length > 0 && !trimmed.Contains(' '))
                    {
                        _rules.Add((trimmed, WithoutComments(declarations)));
                    }
                }

                at = close + 1;
            }
        }

        private static string WithoutComments(string css)
        {
            int open = css.IndexOf("/*", StringComparison.Ordinal);
            while (open >= 0)
            {
                int close = css.IndexOf("*/", open + 2, StringComparison.Ordinal);
                css = close < 0 ? css[..open] : css.Remove(open, close + 2 - open);
                open = css.IndexOf("/*", StringComparison.Ordinal);
            }

            return css;
        }

        public byte[] Draw()
        {
            _pixels = new byte[PixelWidth * PixelHeight * 4];
            DrawChildren(svg, RootStyle(), 0);

            // Drawn premultiplied; given back with its colours as they are under their alpha.
            for (int pixel = 0; pixel < _pixels.Length; pixel += 4)
            {
                int alpha = _pixels[pixel + 3];
                if (alpha is 0 or 255)
                {
                    continue;
                }

                _pixels[pixel] = (byte)Math.Min(255, ((_pixels[pixel] * 255) + (alpha / 2)) / alpha);
                _pixels[pixel + 1] = (byte)Math.Min(255, ((_pixels[pixel + 1] * 255) + (alpha / 2)) / alpha);
                _pixels[pixel + 2] = (byte)Math.Min(255, ((_pixels[pixel + 2] * 255) + (alpha / 2)) / alpha);
            }

            return _pixels;
        }

        // What the svg element itself sets for everything in it. Its transform is the view box's, not an attribute.
        private Style RootStyle()
        {
            Style style = StyleOf(svg, Style.Initial);
            style.Transform = Matrix3x2.Identity;
            return style;
        }

        private void DrawChildren(SvgElement parent, Style inherited, int depth)
        {
            foreach (SvgElement child in parent.Children)
            {
                DrawElement(child, inherited, depth);
            }
        }

        // The groups and symbols in the middle of being drawn: a use of one of them leads back to itself and
        // draws nothing, as SVG has it.
        private readonly HashSet<SvgElement> _inUse = [];

        // A use of a use of a use, each twice, is a million shapes from twenty lines: past this many elements
        // drawn, the rest of the file is left undrawn.
        private const int MostElementsDrawn = 100_000;
        private int _elementsDrawn;

        private void DrawElement(SvgElement element, Style inherited, int depth)
        {
            if (depth > DeepestUse * 4 || ++_elementsDrawn > MostElementsDrawn)
            {
                return;
            }

            switch (element.Name)
            {
                case "g":
                case "svg":
                case "a":
                case "switch":
                    {
                        Style style = StyleOf(element, inherited);
                        // In the list a use looks in, so one inside the group that names the group draws nothing.
                        if (!style.Hidden && _inUse.Add(element))
                        {
                            DrawChildren(element, style, depth + 1);
                            _inUse.Remove(element);
                        }

                        break;
                    }

                case "use":
                    DrawUse(element, inherited, depth);
                    break;

                case "path":
                case "rect":
                case "circle":
                case "ellipse":
                case "line":
                case "polyline":
                case "polygon":
                    DrawShape(element, StyleOf(element, inherited));
                    break;
            }
        }

        // use draws another element, moved by its x and y.
        private void DrawUse(SvgElement element, Style inherited, int depth)
        {
            string? reference = element.Get("href");
            bool found = reference is { Length: > 1 } && reference[0] == '#';
            if (!found || !_byId.TryGetValue(reference![1..], out SvgElement? target) || depth > DeepestUse)
            {
                return;
            }

            if (_inUse.Contains(target))
            {
                return;
            }

            Style style = StyleOf(element, inherited);
            float x = Length(element.Get("x"), 0, _view.Width);
            float y = Length(element.Get("y"), 0, _view.Height);
            style.Transform = Matrix3x2.CreateTranslation(x, y) * style.Transform;
            if (style.Hidden)
            {
                return;
            }

            if (target.Name == "symbol")
            {
                _inUse.Add(target);
                DrawChildren(target, style, depth + 1);
                _inUse.Remove(target);
            }
            else
            {
                DrawElement(target, style, depth + 1);
            }
        }

        // Style ------------------------------------------------------------------------------------

        // An element's style: what it inherits, then what it's given, each over the one before.
        private Style StyleOf(SvgElement element, Style inherited)
        {
            Style style = inherited;

            // Opacity is not inherited: it is this element's own, multiplied into everything inside it.
            float opacity = 1;
            foreach ((string name, string value) in DeclarationsOf(element))
            {
                Apply(ref style, ref opacity, name, value);
            }

            // Only now is the element's own colour known: a rule may set it after an attribute has used it.
            style.Fill = style.Fill.For(style.Colour);
            style.Stroke = style.Stroke.For(style.Colour);

            if (element.Get("transform") is { } transform)
            {
                style.Transform = ParseTransform(transform) * inherited.Transform;
            }

            style.Opacity = inherited.Opacity * Math.Clamp(opacity, 0, 1);
            return style;
        }

        // The style of an element where it stands in the file, not where it's used: a gradient's stops take theirs so.
        private Style StyleWhereItIs(SvgElement element)
        {
            return StyleOf(element, element.Parent == null ? Style.Initial : StyleWhereItIs(element.Parent));
        }

        // What an element is given, later over earlier: its attributes, then the style sheets' rules for it, then its
        // own style attribute.
        private IEnumerable<(string Name, string Value)> DeclarationsOf(SvgElement element)
        {
            foreach ((string name, string value) in element.Attributes)
            {
                yield return (name, value);
            }

            string? classes = element.Get("class");
            string? id = element.Get("id");
            foreach ((string selector, string declarations) in _rules)
            {
                if (!Matches(selector, element.Name, classes, id))
                {
                    continue;
                }

                foreach ((string Name, string Value) declaration in Split(declarations))
                {
                    yield return declaration;
                }
            }

            foreach ((string Name, string Value) declaration in Split(element.Get("style") ?? ""))
            {
                yield return declaration;
            }
        }

        private static bool Matches(string selector, string name, string? classes, string? id)
        {
            if (selector[0] == '#')
            {
                return id != null && selector.AsSpan(1).SequenceEqual(id);
            }

            int dot = selector.IndexOf('.');
            if (dot < 0)
            {
                return selector == name || selector == "*";
            }

            // tag.class or .class
            bool tagMatches = dot == 0 || selector.AsSpan(0, dot).SequenceEqual(name);
            if (!tagMatches || classes == null)
            {
                return false;
            }

            ReadOnlySpan<char> wanted = selector.AsSpan(dot + 1);
            foreach (Range part in classes.AsSpan().Split(' '))
            {
                if (classes.AsSpan()[part].SequenceEqual(wanted))
                {
                    return true;
                }
            }

            return false;
        }

        private static IEnumerable<(string Name, string Value)> Split(string declarations)
        {
            foreach (string declaration in declarations.Split(';'))
            {
                int colon = declaration.IndexOf(':');
                if (colon > 0)
                {
                    yield return (declaration[..colon].Trim(), declaration[(colon + 1)..].Trim());
                }
            }
        }

        private void Apply(ref Style style, ref float opacity, string name, string value)
        {
            value = value.Trim();
            if (value == "inherit")
            {
                return;
            }

            float diagonal = MathF.Sqrt(((_view.Width * _view.Width) + (_view.Height * _view.Height)) / 2);
            switch (name)
            {
                case "fill":
                    style.Fill = ParsePaint(value, style.Colour, style.Fill);
                    break;
                case "stroke":
                    style.Stroke = ParsePaint(value, style.Colour, style.Stroke);
                    break;
                case "color":
                    if (TryParseColour(value, style.Colour, out ColorF colour))
                    {
                        style.Colour = colour;
                    }

                    break;
                case "fill-opacity":
                    style.FillOpacity = Fraction(value, style.FillOpacity);
                    break;
                case "stroke-opacity":
                    style.StrokeOpacity = Fraction(value, style.StrokeOpacity);
                    break;
                case "opacity":
                    opacity = Fraction(value, opacity);
                    break;
                case "stroke-width":
                    style.StrokeWidth = MathF.Max(0, Length(value, style.StrokeWidth, diagonal));
                    break;
                case "stroke-linecap":
                    style.Cap = value switch
                    {
                        "round" => LineCap.Round,
                        "square" => LineCap.Square,
                        _ => LineCap.Butt,
                    };
                    break;
                case "stroke-linejoin":
                    style.Join = value switch
                    {
                        "round" => LineJoin.Round,
                        "bevel" => LineJoin.Bevel,
                        _ => LineJoin.Miter,
                    };
                    break;
                case "stroke-miterlimit":
                    style.MiterLimit = MathF.Max(1, Number(value, style.MiterLimit));
                    break;
                case "fill-rule":
                    style.FillRule = value == "evenodd" ? FillRule.EvenOdd : FillRule.NonZero;
                    break;
                case "stroke-dasharray":
                    style.Dashes = ParseDashes(value, diagonal);
                    break;
                case "stroke-dashoffset":
                    style.DashOffset = Length(value, 0, diagonal);
                    break;
                case "display":
                    style.Hidden |= value == "none";
                    break;
                case "visibility":
                    style.Hidden = value is "hidden" or "collapse" || (style.Hidden && value != "visible");
                    break;
            }
        }

        private float[]? ParseDashes(string value, float diagonal)
        {
            if (value == "none")
            {
                return null;
            }

            var dashes = new List<float>();
            float total = 0;
            foreach (string part in value.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
            {
                float dash = Length(part, -1, diagonal);
                if (dash < 0 || dashes.Count >= 32)
                {
                    return null;
                }

                dashes.Add(dash);
                total += dash;
            }

            if (dashes.Count == 0 || !(total > 0))
            {
                return null;
            }

            // An odd number of lengths is the list twice over, so that dash and gap alternate.
            if (dashes.Count % 2 == 1)
            {
                dashes.AddRange([.. dashes]);
            }

            return [.. dashes];
        }

        private static Paint ParsePaint(string value, ColorF current, Paint before)
        {
            if (value == "none" || value == "transparent")
            {
                return default;
            }

            if (value.StartsWith("url(", StringComparison.Ordinal))
            {
                int hash = value.IndexOf('#');
                int close = value.IndexOf(')');
                if (hash > 0 && close > hash)
                {
                    string id = value[(hash + 1)..close].Trim('"', '\'', ' ');

                    // What follows the reference is drawn where the reference leads nowhere.
                    string fallback = value[(close + 1)..].Trim();
                    ColorF colour = default;
                    bool hasFallback = fallback.Length > 0 && TryParseColour(fallback, current, out colour);
                    return new Paint(PaintKind.Gradient, hasFallback ? colour : default, id)
                    {
                        IsCurrent = IsCurrentColour(fallback),
                    };
                }

                return default;
            }

            return TryParseColour(value, current, out ColorF parsed)
                ? Paint.Of(parsed) with { IsCurrent = IsCurrentColour(value) }
                : before;
        }

        // Shapes -----------------------------------------------------------------------------------

        private void DrawShape(SvgElement element, Style style)
        {
            if (style.Hidden)
            {
                return;
            }

            _builder.Clear();
            float width = _view.Width;
            float height = _view.Height;
            float diagonal = MathF.Sqrt(((width * width) + (height * height)) / 2);
            switch (element.Name)
            {
                case "path":
                    try
                    {
                        _builder.Path(element.Get("d") ?? "");
                    }
                    catch (Exception malformed) when (malformed is FormatException or ArgumentException)
                    {
                        // Path data that goes wrong is drawn as far as it went right.
                    }

                    break;

                case "rect":
                    {
                        float rectWidth = Length(element.Get("width"), 0, width);
                        float rectHeight = Length(element.Get("height"), 0, height);
                        if (!(rectWidth > 0) || !(rectHeight > 0))
                        {
                            return;
                        }

                        // One corner radius given stands for both.
                        float radiusX = Length(element.Get("rx"), -1, width);
                        float radiusY = Length(element.Get("ry"), -1, height);
                        radiusX = radiusX < 0 ? MathF.Max(radiusY, 0) : radiusX;
                        radiusY = radiusY < 0 ? radiusX : radiusY;
                        float x = Length(element.Get("x"), 0, width);
                        float y = Length(element.Get("y"), 0, height);
                        AddRoundedRect(x, y, rectWidth, rectHeight, radiusX, radiusY);
                        break;
                    }

                case "circle":
                case "ellipse":
                    {
                        float both = Length(element.Get("r"), 0, diagonal);
                        bool circle = element.Name == "circle";
                        float radiusX = circle ? both : Length(element.Get("rx"), 0, width);
                        float radiusY = circle ? both : Length(element.Get("ry"), 0, height);
                        if (!(radiusX > 0) || !(radiusY > 0))
                        {
                            return;
                        }

                        float centreX = Length(element.Get("cx"), 0, width);
                        float centreY = Length(element.Get("cy"), 0, height);
                        _builder.MoveTo(centreX + radiusX, centreY)
                            .ArcTo(radiusX, radiusY, 0, false, true, centreX - radiusX, centreY)
                            .ArcTo(radiusX, radiusY, 0, false, true, centreX + radiusX, centreY)
                            .Close();
                        break;
                    }

                case "line":
                    _builder.MoveTo(Length(element.Get("x1"), 0, width), Length(element.Get("y1"), 0, height))
                        .LineTo(Length(element.Get("x2"), 0, width), Length(element.Get("y2"), 0, height));
                    break;

                default:
                    AddPoints(element.Get("points") ?? "", close: element.Name == "polygon");
                    break;
            }

            RectF bounds = _builder.Bounds;
            Matrix3x2 toPixels = style.Transform * _toPixels;
            if (_measuring)
            {
                Measure(bounds, style.Transform);
                return;
            }

            float fillAlpha = style.Opacity * style.FillOpacity;
            if (style.Fill.Kind != PaintKind.None && fillAlpha > 0 && element.Name != "line")
            {
                VectorPath path = _builder.BuildUnregistered(Canvas, style.FillRule, default, toPixels);
                Composite(path, style.Fill, fillAlpha, bounds, toPixels);
            }

            // A stroke's width is scaled by the transform's mean scale; where the transform is uneven, so is not
            // the stroke.
            float strokeScale = MathF.Sqrt(MathF.Abs(toPixels.GetDeterminant()));
            float strokeWidth = style.StrokeWidth * strokeScale;
            float strokeAlpha = style.Opacity * style.StrokeOpacity;
            if (style.Stroke.Kind == PaintKind.None || !(strokeAlpha > 0) || !(strokeWidth > 0))
            {
                return;
            }

            var stroke = new PathStroke(strokeWidth, style.Cap, style.Join, style.MiterLimit);
            VectorPath outline = _builder.BuildUnregistered(Canvas, FillRule.NonZero, stroke, toPixels);
            if (style.Dashes != null)
            {
                outline = Dashed(outline, style.Dashes, style.DashOffset, strokeScale, stroke);
            }

            Composite(outline, style.Stroke, strokeAlpha, bounds, toPixels);
        }

        // The picture in pixels, which is the space paths are handed to the rasterizer in.
        private RectF Canvas => new(0, 0, Math.Max(1, PixelWidth), Math.Max(1, PixelHeight));

        private void Measure(RectF bounds, Matrix3x2 transform)
        {
            if (bounds.Width <= 0 && bounds.Height <= 0)
            {
                return;
            }

            ReadOnlySpan<Vector2> corners =
            [
                new(bounds.X, bounds.Y), new(bounds.Right, bounds.Y), new(bounds.X, bounds.Bottom),
                new(bounds.Right, bounds.Bottom),
            ];
            foreach (Vector2 corner in corners)
            {
                Vector2 point = Vector2.Transform(corner, transform);
                _boundsMin = Vector2.Min(_boundsMin, point);
                _boundsMax = Vector2.Max(_boundsMax, point);
            }
        }

        // A rectangle whose corners are quarter ellipses.
        private void AddRoundedRect(float x, float y, float width, float height, float radiusX, float radiusY)
        {
            radiusX = MathF.Min(radiusX, width / 2);
            radiusY = MathF.Min(radiusY, height / 2);
            if (!(radiusX > 0) || !(radiusY > 0))
            {
                _builder.MoveTo(x, y).LineTo(x + width, y).LineTo(x + width, y + height).LineTo(x, y + height).Close();
                return;
            }

            float right = x + width;
            float bottom = y + height;
            _builder.MoveTo(x + radiusX, y)
                .LineTo(right - radiusX, y)
                .ArcTo(radiusX, radiusY, 0, false, true, right, y + radiusY)
                .LineTo(right, bottom - radiusY)
                .ArcTo(radiusX, radiusY, 0, false, true, right - radiusX, bottom)
                .LineTo(x + radiusX, bottom)
                .ArcTo(radiusX, radiusY, 0, false, true, x, bottom - radiusY)
                .LineTo(x, y + radiusY)
                .ArcTo(radiusX, radiusY, 0, false, true, x + radiusX, y)
                .Close();
        }

        private void AddPoints(string points, bool close)
        {
            var numbers = new List<float>();
            int at = 0;
            while (NextNumber(points, ref at) is { Length: > 0 } part)
            {
                if (!float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                {
                    break;
                }

                numbers.Add(number);
            }

            for (int index = 0; index + 1 < numbers.Count; index += 2)
            {
                if (index == 0)
                {
                    _builder.MoveTo(numbers[0], numbers[1]);
                }
                else
                {
                    _builder.LineTo(numbers[index], numbers[index + 1]);
                }
            }

            if (close && numbers.Count >= 4)
            {
                _builder.Close();
            }
        }

        // A stroked path cut into its dashes: each subpath flattened to lines and walked, a dash at a time.
        private VectorPath Dashed(VectorPath path, float[] dashes, float offset, float scale, PathStroke stroke)
        {
            var lines = new List<Vector2>();
            var starts = new List<int>();
            Flatten(path, lines, starts);
            float total = 0;
            foreach (float dash in dashes)
            {
                total += dash * scale;
            }

            if (!(total > 0))
            {
                return path;
            }

            // A line a million pixels long in dashes a thousandth of one would never end: past this many dashes
            // the rest of the path is left undrawn.
            const int MostDashes = 200_000;
            int dashCount = 0;
            _builder.Clear();
            for (int subpath = 0; subpath < starts.Count && dashCount < MostDashes; subpath++)
            {
                int first = starts[subpath];
                int end = subpath + 1 < starts.Count ? starts[subpath + 1] : lines.Count;

                // Where in the pattern the subpath begins.
                float phase = ((offset * scale % total) + total) % total;
                int dash = 0;
                while (phase >= dashes[dash] * scale)
                {
                    phase -= dashes[dash] * scale;
                    dash = (dash + 1) % dashes.Length;
                }

                float left = (dashes[dash] * scale) - phase;
                bool drawing = dash % 2 == 0;
                if (drawing)
                {
                    _builder.MoveTo(lines[first].X, lines[first].Y);
                }

                for (int index = first; index + 1 < end; index++)
                {
                    Vector2 from = lines[index];
                    Vector2 to = lines[index + 1];
                    float length = Vector2.Distance(from, to);
                    float walked = 0;
                    while (length - walked > left && dashCount++ < MostDashes)
                    {
                        walked += left;
                        Vector2 at = Vector2.Lerp(from, to, walked / length);
                        if (drawing)
                        {
                            _builder.LineTo(at.X, at.Y);
                        }
                        else
                        {
                            _builder.MoveTo(at.X, at.Y);
                        }

                        drawing = !drawing;
                        dash = (dash + 1) % dashes.Length;
                        left = MathF.Max(dashes[dash] * scale, 1e-3f);
                    }

                    left -= length - walked;
                    if (drawing)
                    {
                        _builder.LineTo(to.X, to.Y);
                    }
                }
            }

            return _builder.BuildUnregistered(Canvas, FillRule.NonZero, stroke, Matrix3x2.Identity);
        }

        // A path's subpaths as runs of points, curves cut into lines a quarter pixel from them at most.
        private static void Flatten(VectorPath path, List<Vector2> lines, List<int> starts)
        {
            ReadOnlySpan<PathVerb> verbs = path.Verbs;
            ReadOnlySpan<Vector2> points = path.Points;
            int point = 0;
            Vector2 start = default;
            foreach (PathVerb verb in verbs)
            {
                switch (verb)
                {
                    case PathVerb.Move:
                        starts.Add(lines.Count);
                        start = points[point++];
                        lines.Add(start);
                        break;

                    case PathVerb.Line:
                        lines.Add(points[point++]);
                        break;

                    case PathVerb.Close:
                        if (lines.Count > 0)
                        {
                            lines.Add(start);
                        }

                        break;

                    default:
                        {
                            Vector2 from = lines.Count > 0 ? lines[^1] : start;
                            Vector2 control1 = points[point];
                            Vector2 control2 = points[point + 1];
                            Vector2 to = points[point + 2];
                            point += 3;
                            float bend = (from - (2 * control1) + control2).Length()
                                + (control1 - (2 * control2) + to).Length();
                            int pieces = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(bend * 3)), 1, 200);
                            for (int piece = 1; piece <= pieces; piece++)
                            {
                                float along = piece / (float)pieces;
                                float rest = 1 - along;
                                lines.Add(
                                    (rest * rest * rest * from) + (3 * rest * rest * along * control1)
                                    + (3 * rest * along * along * control2) + (along * along * along * to));
                            }

                            break;
                        }
                }
            }
        }

        // Painting ---------------------------------------------------------------------------------

        // A path's coverage, in a colour or a gradient, drawn over what is there.
        private void Composite(VectorPath path, Paint paint, float alpha, RectF bounds, Matrix3x2 toPixels)
        {
            Gradient? gradient = null;
            if (paint.Kind == PaintKind.Gradient)
            {
                gradient = ResolveGradient(paint.Gradient!, bounds, toPixels);
                if (gradient == null && paint.Colour.A <= 0)
                {
                    return;
                }
            }

            if (!_rasterizer.Rasterize(path, 1, Canvas, out int left, out int top))
            {
                return;
            }

            ColorF flat = paint.Colour;
            int red = (int)MathF.Round(Math.Clamp(flat.R, 0, 1) * 255);
            int green = (int)MathF.Round(Math.Clamp(flat.G, 0, 1) * 255);
            int blue = (int)MathF.Round(Math.Clamp(flat.B, 0, 1) * 255);
            float flatAlpha = Math.Clamp(flat.A, 0, 1) * alpha;
            byte[] coverage = _rasterizer.Coverage;
            int width = _rasterizer.Width;
            for (int row = 0; row < _rasterizer.Height; row++)
            {
                int y = top + row;
                if (y < 0 || y >= PixelHeight)
                {
                    continue;
                }

                for (int column = 0; column < width; column++)
                {
                    int x = left + column;
                    int covered = coverage[(row * width) + column];
                    if (covered == 0 || x < 0 || x >= PixelWidth)
                    {
                        continue;
                    }

                    float sourceAlpha = flatAlpha;
                    if (gradient != null)
                    {
                        uint colour = gradient.At(x + 0.5f, y + 0.5f);
                        red = (int)(colour & 0xFF);
                        green = (int)((colour >> 8) & 0xFF);
                        blue = (int)((colour >> 16) & 0xFF);
                        sourceAlpha = (colour >> 24) / 255f * alpha;
                    }

                    // Source over destination, both premultiplied.
                    int source = (int)MathF.Round(sourceAlpha * covered);
                    int keep = 255 - source;
                    Span<byte> pixel = _pixels.AsSpan(((y * PixelWidth) + x) * 4, 4);
                    pixel[0] = (byte)(((red * source) + (pixel[0] * keep) + 127) / 255);
                    pixel[1] = (byte)(((green * source) + (pixel[1] * keep) + 127) / 255);
                    pixel[2] = (byte)(((blue * source) + (pixel[2] * keep) + 127) / 255);
                    pixel[3] = (byte)(source + (((pixel[3] * keep) + 127) / 255));
                }
            }
        }

        // A gradient ready to be asked its colour at a pixel.
        private sealed class Gradient(uint[] colours, Matrix3x2 fromPixels, bool radial, int spread)
        {
            // Straight RGBA, alpha in the top byte, at GradientSteps places along the gradient.
            public uint At(float x, float y)
            {
                Vector2 point = Vector2.Transform(new Vector2(x, y), fromPixels);
                float along = radial ? point.Length() : point.X;
                switch (spread)
                {
                    case 1:
                        {
                            // reflect: there and back again
                            float turn = along % 2;
                            turn = turn < 0 ? turn + 2 : turn;
                            along = turn > 1 ? 2 - turn : turn;
                            break;
                        }

                    case 2:
                        along -= MathF.Floor(along);
                        break;
                }

                int index = (int)(Math.Clamp(along, 0, 1) * (GradientSteps - 1));
                return colours[index];
            }
        }

        private Gradient? ResolveGradient(string id, RectF bounds, Matrix3x2 toPixels)
        {
            if (!_byId.TryGetValue(id, out SvgElement? element))
            {
                return null;
            }

            bool radial = element.Name == "radialGradient";
            if (!radial && element.Name != "linearGradient")
            {
                return null;
            }

            // A gradient takes what it doesn't say from the one it refers to, and that from the next.
            var chain = new List<SvgElement> { element };
            while (chain.Count < 8 && chain[^1].Get("href") is { Length: > 1 } next && next[0] == '#'
                && _byId.TryGetValue(next[1..], out SvgElement? referred) && !chain.Contains(referred))
            {
                chain.Add(referred);
            }

            string? Inherited(string name)
            {
                foreach (SvgElement link in chain)
                {
                    if (link.Get(name) is { } value)
                    {
                        return value;
                    }
                }

                return null;
            }

            SvgElement? withStops = chain.Find(link => link.Children.Exists(child => child.Name == "stop"));
            uint[]? colours = withStops == null ? null : StopColoursOnce(withStops);
            if (colours == null)
            {
                return null;
            }

            bool inBounds = Inherited("gradientUnits") != "userSpaceOnUse";
            if (inBounds && (!(bounds.Width > 0) || !(bounds.Height > 0)))
            {
                return null;
            }

            // In the shape's bounds lengths are fractions of them; else they are the picture's own units.
            float width = inBounds ? 1 : _view.Width;
            float height = inBounds ? 1 : _view.Height;
            float diagonal = inBounds ? 1 : MathF.Sqrt(((width * width) + (height * height)) / 2);
            Matrix3x2 unit;
            if (radial)
            {
                float centreX = Length(Inherited("cx"), 0.5f * width, width);
                float centreY = Length(Inherited("cy"), 0.5f * height, height);
                float radius = Length(Inherited("r"), 0.5f * diagonal, diagonal);
                if (!(radius > 0))
                {
                    return null;
                }

                unit = Matrix3x2.CreateScale(radius) * Matrix3x2.CreateTranslation(centreX, centreY);
            }
            else
            {
                var from = new Vector2(Length(Inherited("x1"), 0, width), Length(Inherited("y1"), 0, height));
                var to = new Vector2(Length(Inherited("x2"), width, width), Length(Inherited("y2"), 0, height));
                Vector2 direction = to - from;
                if (!(direction.LengthSquared() > 0))
                {
                    return null;
                }

                // The unit square's x axis laid along the gradient's line.
                unit = new Matrix3x2(direction.X, direction.Y, -direction.Y, direction.X, from.X, from.Y);
            }

            string? ownTransform = Inherited("gradientTransform");
            Matrix3x2 own = ownTransform == null ? Matrix3x2.Identity : ParseTransform(ownTransform);
            Matrix3x2 box = inBounds
                ? Matrix3x2.CreateScale(bounds.Width, bounds.Height) * Matrix3x2.CreateTranslation(bounds.X, bounds.Y)
                : Matrix3x2.Identity;
            Matrix3x2 gradientToPixels = unit * own * box * toPixels;
            if (!Matrix3x2.Invert(gradientToPixels, out Matrix3x2 fromPixels))
            {
                return null;
            }

            int spread = Inherited("spreadMethod") switch
            {
                "reflect" => 1,
                "repeat" => 2,
                _ => 0,
            };
            return new Gradient(colours, fromPixels, radial, spread);
        }

        // They're the same whatever is painted with them, and a file may paint thousands of shapes with one gradient.
        private uint[]? StopColoursOnce(SvgElement gradient)
        {
            if (!_stopColours.TryGetValue(gradient, out uint[]? colours))
            {
                colours = StopColours(gradient);
                _stopColours.Add(gradient, colours);
            }

            return colours;
        }

        // The gradient's colours at GradientSteps places, from its stops. A stop's offset is never before the
        // one before it.
        private uint[]? StopColours(SvgElement gradient)
        {
            var offsets = new List<float>();
            var stops = new List<ColorF>();
            Style around = StyleWhereItIs(gradient);
            foreach (SvgElement child in gradient.Children)
            {
                if (child.Name != "stop")
                {
                    continue;
                }

                Style style = around;
                float unused = 1;
                var paint = Paint.Of(new ColorF(0, 0, 0));
                float stopOpacity = 1;
                foreach ((string name, string value) in DeclarationsOf(child))
                {
                    switch (name)
                    {
                        case "stop-color":
                            paint = ParsePaint(value.Trim(), style.Colour, paint);
                            break;
                        case "stop-opacity":
                            stopOpacity = Fraction(value.Trim(), stopOpacity);
                            break;
                        default:
                            Apply(ref style, ref unused, name, value);
                            break;
                    }
                }

                ColorF colour = paint.For(style.Colour).Colour;
                float offset = Fraction(child.Get("offset") ?? "0", 0);
                offsets.Add(offsets.Count > 0 ? MathF.Max(offset, offsets[^1]) : offset);
                stops.Add(colour with { A = colour.A * stopOpacity });
            }

            if (stops.Count == 0)
            {
                return null;
            }

            uint[] colours = new uint[GradientSteps];
            int stop = 0;
            for (int step = 0; step < GradientSteps; step++)
            {
                float along = step / (float)(GradientSteps - 1);
                while (stop + 1 < stops.Count && along >= offsets[stop + 1])
                {
                    stop++;
                }

                ColorF colour = stops[stop];
                if (along >= offsets[stop] && stop + 1 < stops.Count)
                {
                    float span = offsets[stop + 1] - offsets[stop];
                    float part = span > 0 ? (along - offsets[stop]) / span : 0;
                    ColorF next = stops[stop + 1];
                    colour = new ColorF(
                        colour.R + ((next.R - colour.R) * part), colour.G + ((next.G - colour.G) * part),
                        colour.B + ((next.B - colour.B) * part), colour.A + ((next.A - colour.A) * part));
                }

                colours[step] = Pack(colour);
            }

            return colours;
        }

        private static uint Pack(ColorF colour)
        {
            uint red = (uint)MathF.Round(Math.Clamp(colour.R, 0, 1) * 255);
            uint green = (uint)MathF.Round(Math.Clamp(colour.G, 0, 1) * 255);
            uint blue = (uint)MathF.Round(Math.Clamp(colour.B, 0, 1) * 255);
            uint alpha = (uint)MathF.Round(Math.Clamp(colour.A, 0, 1) * 255);
            return red | (green << 8) | (blue << 16) | (alpha << 24);
        }

        // Values -----------------------------------------------------------------------------------

        // A length in the picture's units: a number with px, pt, pc, mm, cm, in, em or ex, or a percentage of
        // what the attribute is measured against.
        private static float Length(string? text, float missing, float percentOf)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return missing;
            }

            ReadOnlySpan<char> value = text.AsSpan().Trim();
            int digits = 0;
            while (digits < value.Length && (char.IsAsciiDigit(value[digits]) || value[digits] is '.' or '-' or '+'
                || (value[digits] is 'e' or 'E' && digits + 1 < value.Length
                    && (char.IsAsciiDigit(value[digits + 1]) || value[digits + 1] is '-' or '+'))))
            {
                digits++;
            }

            bool parsed = float.TryParse(
                value[..digits], NumberStyles.Float, CultureInfo.InvariantCulture, out float number);
            if (!parsed || !float.IsFinite(number))
            {
                return missing;
            }

            return value[digits..].Trim() switch
            {
                "%" => percentOf > 0 ? number / 100 * percentOf : missing,
                "pt" => number * DotsAnInch / 72,
                "pc" => number * DotsAnInch / 6,
                "mm" => number * DotsAnInch / 25.4f,
                "cm" => number * DotsAnInch / 2.54f,
                "in" => number * DotsAnInch,
                "em" => number * FontSize,
                "ex" => number * FontSize / 2,
                _ => number,
            };
        }

        private static float Number(ReadOnlySpan<char> text, float missing)
        {
            bool parsed = float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float number);
            return parsed && float.IsFinite(number) ? number : missing;
        }

        // An opacity or an offset: a number, or a percentage of one.
        private static float Fraction(string text, float missing)
        {
            text = text.Trim();
            bool percent = text.EndsWith('%');
            float number = Number(percent ? text[..^1] : text, float.NaN);
            if (float.IsNaN(number))
            {
                return missing;
            }

            return Math.Clamp(percent ? number / 100 : number, 0, 1);
        }

        private static bool TryViewBox(string? text, out RectF view)
        {
            view = default;
            Span<float> numbers = stackalloc float[4];
            int count = 0, at = 0;
            while (NextNumber(text, ref at) is { Length: > 0 } part)
            {
                if (count == numbers.Length)
                {
                    return false;
                }

                numbers[count++] = Number(part, float.NaN);
            }

            if (count != numbers.Length)
            {
                return false;
            }

            view = new RectF(numbers[0], numbers[1], numbers[2], numbers[3]);
            return float.IsFinite(numbers[0]) && float.IsFinite(numbers[1]) && numbers[2] > 0 && numbers[3] > 0
                && float.IsFinite(numbers[2]) && float.IsFinite(numbers[3]);
        }

        // matrix(a b c d e f) translate(x y) scale(x y) rotate(angle cx cy) skewX(angle) skewY(angle), each
        // applied inside the ones before it.
        private static Matrix3x2 ParseTransform(string text)
        {
            Matrix3x2 result = Matrix3x2.Identity;
            Span<float> numbers = stackalloc float[6];
            int at = 0;
            while (at < text.Length)
            {
                int open = text.IndexOf('(', at);
                int close = open < 0 ? -1 : text.IndexOf(')', open);
                if (close < 0)
                {
                    break;
                }

                string name = text[at..open].Trim(' ', ',', '\t', '\n', '\r');
                int count = 0;
                ReadOnlySpan<char> values = text.AsSpan(open + 1, close - open - 1);
                int next = 0;
                while (NextNumber(values, ref next) is { Length: > 0 } part)
                {
                    if (count < numbers.Length)
                    {
                        numbers[count++] = Number(part, 0);
                    }
                }

                const float Degrees = MathF.PI / 180;
                Matrix3x2 step = Matrix3x2.Identity;
                switch (name)
                {
                    case "matrix" when count == 6:
                        step = new Matrix3x2(numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5]);
                        break;
                    case "translate" when count >= 1:
                        step = Matrix3x2.CreateTranslation(numbers[0], count > 1 ? numbers[1] : 0);
                        break;
                    case "scale" when count >= 1:
                        step = Matrix3x2.CreateScale(numbers[0], count > 1 ? numbers[1] : numbers[0]);
                        break;
                    case "rotate" when count >= 1:
                        {
                            var centre = count >= 3 ? new Vector2(numbers[1], numbers[2]) : Vector2.Zero;
                            step = Matrix3x2.CreateRotation(numbers[0] * Degrees, centre);
                            break;
                        }

                    case "skewX" when count >= 1:
                        step = new Matrix3x2(1, 0, MathF.Tan(numbers[0] * Degrees), 1, 0, 0);
                        break;
                    case "skewY" when count >= 1:
                        step = new Matrix3x2(1, MathF.Tan(numbers[0] * Degrees), 0, 1, 0, 0);
                        break;
                }

                result = step * result;
                at = close + 1;
            }

            return result;
        }
    }

    // Colours ----------------------------------------------------------------------------------------

    // In any case, as CSS's words are: many files have it as currentcolor.
    private static bool IsCurrentColour(string text)
    {
        return text.Equals("currentColor", StringComparison.OrdinalIgnoreCase);
    }

    // #rgb, #rrggbb and with alpha, rgb() and rgba() in numbers or percentages, a colour by name, or
    // currentColor.
    private static bool TryParseColour(string text, ColorF current, out ColorF colour)
    {
        colour = default;
        if (text.Length == 0)
        {
            return false;
        }

        if (IsCurrentColour(text))
        {
            colour = current;
            return true;
        }

        if (text[0] == '#')
        {
            ReadOnlySpan<char> hex = text.AsSpan(1).Trim();
            bool isHex = uint.TryParse(
                hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value);
            if (!isHex)
            {
                return false;
            }

            switch (hex.Length)
            {
                case 3:
                    colour = new ColorF(((value >> 8) & 15) / 15f, ((value >> 4) & 15) / 15f, (value & 15) / 15f);
                    return true;
                case 4:
                    colour = new ColorF(
                        ((value >> 12) & 15) / 15f, ((value >> 8) & 15) / 15f, ((value >> 4) & 15) / 15f,
                        (value & 15) / 15f);
                    return true;
                case 6:
                    colour = ColorF.FromRgb(value);
                    return true;
                case 8:
                    colour = ColorF.FromRgb(value >> 8, (value & 0xFF) / 255f);
                    return true;
                default:
                    return false;
            }
        }

        if (text.StartsWith("rgb", StringComparison.Ordinal))
        {
            int open = text.IndexOf('(');
            int close = text.IndexOf(')');
            if (open < 0 || close < open)
            {
                return false;
            }

            string[] parts = text[(open + 1)..close].Split(
                [' ', ',', '/', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
            {
                return false;
            }

            Span<float> channels = [0, 0, 0, 1];
            for (int index = 0; index < Math.Min(parts.Length, 4); index++)
            {
                string part = parts[index];
                bool percent = part.EndsWith('%');
                bool parsed = float.TryParse(
                    percent ? part[..^1] : part, NumberStyles.Float, CultureInfo.InvariantCulture, out float number);
                if (!parsed)
                {
                    return false;
                }

                // Colours run to 255 and alpha to 1; a percentage is of either.
                float whole = index < 3 && !percent ? 255 : (percent ? 100 : 1);
                channels[index] = Math.Clamp(number / whole, 0, 1);
            }

            colour = new ColorF(channels[0], channels[1], channels[2], channels[3]);
            return true;
        }

        if (NamedColours.TryGetValue(text, out uint named))
        {
            colour = ColorF.FromRgb(named);
            return true;
        }

        return false;
    }

    // CSS's colour names.
    private static readonly Dictionary<string, uint> NamedColours = ReadNamedColours(
        "aliceblue f0f8ff antiquewhite faebd7 aqua 00ffff aquamarine 7fffd4 azure f0ffff beige f5f5dc bisque ffe4c4 "
        + "black 000000 blanchedalmond ffebcd blue 0000ff blueviolet 8a2be2 brown a52a2a burlywood deb887 "
        + "cadetblue 5f9ea0 chartreuse 7fff00 chocolate d2691e coral ff7f50 cornflowerblue 6495ed cornsilk fff8dc "
        + "crimson dc143c cyan 00ffff darkblue 00008b darkcyan 008b8b darkgoldenrod b8860b darkgray a9a9a9 "
        + "darkgreen 006400 darkgrey a9a9a9 darkkhaki bdb76b darkmagenta 8b008b darkolivegreen 556b2f "
        + "darkorange ff8c00 darkorchid 9932cc darkred 8b0000 darksalmon e9967a darkseagreen 8fbc8f "
        + "darkslateblue 483d8b darkslategray 2f4f4f darkslategrey 2f4f4f darkturquoise 00ced1 darkviolet 9400d3 "
        + "deeppink ff1493 deepskyblue 00bfff dimgray 696969 dimgrey 696969 dodgerblue 1e90ff firebrick b22222 "
        + "floralwhite fffaf0 forestgreen 228b22 fuchsia ff00ff gainsboro dcdcdc ghostwhite f8f8ff gold ffd700 "
        + "goldenrod daa520 gray 808080 grey 808080 green 008000 greenyellow adff2f honeydew f0fff0 hotpink ff69b4 "
        + "indianred cd5c5c indigo 4b0082 ivory fffff0 khaki f0e68c lavender e6e6fa lavenderblush fff0f5 "
        + "lawngreen 7cfc00 lemonchiffon fffacd lightblue add8e6 lightcoral f08080 lightcyan e0ffff "
        + "lightgoldenrodyellow fafad2 lightgray d3d3d3 lightgreen 90ee90 lightgrey d3d3d3 lightpink ffb6c1 "
        + "lightsalmon ffa07a lightseagreen 20b2aa lightskyblue 87cefa lightslategray 778899 lightslategrey 778899 "
        + "lightsteelblue b0c4de lightyellow ffffe0 lime 00ff00 limegreen 32cd32 linen faf0e6 magenta ff00ff "
        + "maroon 800000 mediumaquamarine 66cdaa mediumblue 0000cd mediumorchid ba55d3 mediumpurple 9370db "
        + "mediumseagreen 3cb371 mediumslateblue 7b68ee mediumspringgreen 00fa9a mediumturquoise 48d1cc "
        + "mediumvioletred c71585 midnightblue 191970 mintcream f5fffa mistyrose ffe4e1 moccasin ffe4b5 "
        + "navajowhite ffdead navy 000080 oldlace fdf5e6 olive 808000 olivedrab 6b8e23 orange ffa500 "
        + "orangered ff4500 orchid da70d6 palegoldenrod eee8aa palegreen 98fb98 paleturquoise afeeee "
        + "palevioletred db7093 papayawhip ffefd5 peachpuff ffdab9 peru cd853f pink ffc0cb plum dda0dd "
        + "powderblue b0e0e6 purple 800080 rebeccapurple 663399 red ff0000 rosybrown bc8f8f royalblue 4169e1 "
        + "saddlebrown 8b4513 salmon fa8072 sandybrown f4a460 seagreen 2e8b57 seashell fff5ee sienna a0522d "
        + "silver c0c0c0 skyblue 87ceeb slateblue 6a5acd slategray 708090 slategrey 708090 snow fffafa "
        + "springgreen 00ff7f steelblue 4682b4 tan d2b48c teal 008080 thistle d8bfd8 tomato ff6347 "
        + "turquoise 40e0d0 violet ee82ee wheat f5deb3 white ffffff whitesmoke f5f5f5 yellow ffff00 "
        + "yellowgreen 9acd32");

    private static Dictionary<string, uint> ReadNamedColours(string list)
    {
        var colours = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        string[] parts = list.Split(' ');
        for (int index = 0; index + 1 < parts.Length; index += 2)
        {
            colours[parts[index]] = uint.Parse(
                parts[index + 1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        }

        return colours;
    }
}
