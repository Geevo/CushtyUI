using System.Numerics;

/// <summary>What a shape on a <see cref="Canvas"/> does to it.</summary>
/// <param name="Color">The colour it leaves.</param>
/// <param name="Strength">How solid it leaves it: 0 is clear, 1 hides what's under the picture.</param>
/// <param name="Mixes">Whether it's laid over what was there, rather than taking its place.</param>
public readonly record struct Ink(ColorF Color, float Strength, bool Mixes)
{
    /// <summary>Makes the picture clear, by that much, so the lights under it show.</summary>
    public static Ink Clear(float share) => new(Canvas.Night, 1 - share, false);

    /// <summary>Makes it dark again.</summary>
    public static Ink Dark(float strength) => new(Canvas.Night, strength, false);

    /// <summary>Lays a colour over it.</summary>
    public static Ink Of(uint rgb, float strength) => new(ColorF.FromRgb(rgb), strength, true);
}

/// <summary>A picture the screen's size, drawn on in its units: dark all over, until shapes make it clear.</summary>
public sealed class Canvas
{
    private const int Density = 2; // the picture's pixels in each unit
    private const int Width = 960 * Density;
    private const int Height = 540 * Density;

    private readonly float[] _red = new float[Width * Height], _green = new float[Width * Height];
    private readonly float[] _blue = new float[Width * Height], _solid = new float[Width * Height];

    public Canvas(float darkness)
    {
        _red.AsSpan().Fill(Night.R);
        _green.AsSpan().Fill(Night.G);
        _blue.AsSpan().Fill(Night.B);
        _solid.AsSpan().Fill(darkness);
    }

    public static ColorF Night => ColorF.FromRgb(0x04050A);

    /// <summary>A line with round ends.</summary>
    public void Line(Vector2 from, Vector2 to, float width, Ink ink)
    {
        Vector2 along = to - from;
        float length = MathF.Max(along.LengthSquared(), 0.0001f), half = width / 2;
        var margin = new Vector2(half + 1);
        Shape(Vector2.Min(from, to) - margin, Vector2.Max(from, to) + margin, ink, point =>
        {
            float share = Math.Clamp(Vector2.Dot(point - from, along) / length, 0, 1);
            return Vector2.Distance(point, from + (along * share)) - half;
        });
    }

    /// <summary>Lines from each point to the next.</summary>
    public void Path(ReadOnlySpan<Vector2> points, float width, Ink ink)
    {
        for (int point = 1; point < points.Length; point++)
        {
            Line(points[point - 1], points[point], width, ink);
        }
    }

    public void Disc(Vector2 middle, float radius, Ink ink) =>
        Shape(middle - new Vector2(radius + 1), middle + new Vector2(radius + 1), ink,
            point => Vector2.Distance(point, middle) - radius);

    /// <summary>A circle's outline; <paramref name="radius"/> is to the middle of the line.</summary>
    public void Ring(Vector2 middle, float radius, float width, Ink ink) =>
        Shape(middle - new Vector2(radius + width), middle + new Vector2(radius + width), ink,
            point => MathF.Abs(Vector2.Distance(point, middle) - radius) - (width / 2));

    public void Box(float x, float y, float width, float height, Ink ink, float corner = 0) =>
        Shape(new Vector2(x - 1, y - 1), new Vector2(x + width + 1, y + height + 1), ink,
            point => FromBox(point, x, y, width, height, corner));

    /// <summary>A box's outline, inside its edge.</summary>
    public void Frame(float x, float y, float width, float height, float line, Ink ink, float corner = 0) =>
        Shape(new Vector2(x - 1, y - 1), new Vector2(x + width + 1, y + height + 1), ink,
            point => MathF.Abs(FromBox(point, x, y, width, height, corner) + (line / 2)) - (line / 2));

    public ImageSource ToImage()
    {
        byte[] pixels = new byte[Width * Height * 4];
        for (int at = 0; at < Width * Height; at++)
        {
            pixels[at * 4] = (byte)(_red[at] * 255);
            pixels[(at * 4) + 1] = (byte)(_green[at] * 255);
            pixels[(at * 4) + 2] = (byte)(_blue[at] * 255);
            pixels[(at * 4) + 3] = (byte)(_solid[at] * 255);
        }

        return ImageSource.FromPixels(Width, Height, pixels, Density);
    }

    private static float FromBox(Vector2 point, float x, float y, float width, float height, float corner)
    {
        Vector2 half = new(width / 2, height / 2);
        Vector2 off = Vector2.Abs(point - new Vector2(x, y) - half) - half + new Vector2(corner);
        return Vector2.Max(off, Vector2.Zero).Length() + MathF.Min(MathF.Max(off.X, off.Y), 0) - corner;
    }

    // Each pixel in the shape's bounds, by how far its middle is from the shape's edge: under 0 is inside.
    private void Shape(Vector2 low, Vector2 high, Ink ink, Func<Vector2, float> distance)
    {
        int left = Math.Max((int)(low.X * Density), 0), top = Math.Max((int)(low.Y * Density), 0);
        int right = Math.Min((int)(high.X * Density) + 1, Width);
        int bottom = Math.Min((int)(high.Y * Density) + 1, Height);
        for (int y = top; y < bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                float outside = distance(new Vector2(x + 0.5f, y + 0.5f) / Density);
                float share = Math.Clamp(0.5f - (outside * Density), 0, 1);
                if (share > 0)
                {
                    Put((y * Width) + x, ink, share);
                }
            }
        }
    }

    private void Put(int at, Ink ink, float share)
    {
        float was = _solid[at];
        float solid, mix;
        if (ink.Mixes)
        {
            float laid = ink.Strength * share;
            solid = laid + (was * (1 - laid));
            mix = solid > 0 ? laid / solid : 0;
        }
        else
        {
            solid = was + ((ink.Strength - was) * share);
            mix = share;
        }

        _solid[at] = solid;
        _red[at] += (ink.Color.R - _red[at]) * mix;
        _green[at] += (ink.Color.G - _green[at]) * mix;
        _blue[at] += (ink.Color.B - _blue[at]) * mix;
    }
}
