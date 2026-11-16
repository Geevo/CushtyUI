using System.Numerics;
using System.Runtime.InteropServices;

namespace GpuCs;

/// <summary>Axis-aligned rectangle in logical (DPI-independent) pixels.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct RectF(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public Vector2 Center => new(X + Width * 0.5f, Y + Height * 0.5f);

    public bool Contains(float px, float py) => px >= X && py >= Y && px < Right && py < Bottom;

    public static RectF FromCenter(float cx, float cy, float width, float height) =>
        new(cx - width * 0.5f, cy - height * 0.5f, width, height);

    public static RectF Infinite => new(-1e7f, -1e7f, 2e7f, 2e7f);

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public RectF Intersect(RectF o)
    {
        float x0 = MathF.Max(X, o.X), y0 = MathF.Max(Y, o.Y);
        float x1 = MathF.Min(Right, o.Right), y1 = MathF.Min(Bottom, o.Bottom);
        return new RectF(x0, y0, MathF.Max(0, x1 - x0), MathF.Max(0, y1 - y0));
    }

    /// <summary>The smallest rect covering both.</summary>
    public RectF Union(RectF o)
    {
        float x0 = MathF.Min(X, o.X), y0 = MathF.Min(Y, o.Y);
        return new RectF(x0, y0, MathF.Max(Right, o.Right) - x0, MathF.Max(Bottom, o.Bottom) - y0);
    }

    public bool Intersects(RectF o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;

    public RectF Offset(float dx, float dy) => new(X + dx, Y + dy, Width, Height);
}

/// <summary>Straight (non-premultiplied) RGBA colour, components in 0..1, sRGB-encoded.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct ColorF(float R, float G, float B, float A = 1f)
{
    public static ColorF FromRgb(uint rgb, float alpha = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);

    public static ColorF Transparent => default;
    public static ColorF White => new(1, 1, 1);
    public static ColorF Black => new(0, 0, 0);

    public Vector4 ToVector4() => new(R, G, B, A);

    /// <summary>"#RRGGBB", or "#RRGGBBAA" when not opaque, as an inspector shows it.</summary>
    public override string ToString()
    {
        Span<char> text = stackalloc char[9];
        return new string(text[..UI.ColorState.WriteHex(this, A < 1, text)]);
    }

    /// <summary>"#rgb", "#rrggbb" or "#rrggbbaa" (the # is optional); throws <see cref="FormatException"/> otherwise.</summary>
    public static ColorF Hex(ReadOnlySpan<char> text) =>
        UI.ColorState.TryParseHex(text, alpha: true, out ColorF c) ? c : throw new FormatException($"Not a hex colour: {text}");

    /// <summary>Reads "#rgb", "#rrggbb" or "#rrggbbaa", with or without the #.</summary>
    public static bool TryParseHex(ReadOnlySpan<char> text, out ColorF color) => UI.ColorState.TryParseHex(text, alpha: true, out color);

    /// <summary>This colour with another alpha.</summary>
    public ColorF WithAlpha(float alpha) => new(R, G, B, alpha);

    /// <summary>
    /// <paramref name="top"/> laid over <paramref name="under"/>: the hover or pressed look of a filled control,
    /// <c>ColorF.Over(theme.Accent, theme.Hover)</c>, as the built-in buttons do it.
    /// </summary>
    public static ColorF Over(ColorF under, ColorF top) =>
        new(under.R + (top.R - under.R) * top.A, under.G + (top.G - under.G) * top.A, under.B + (top.B - under.B) * top.A, under.A + top.A * (1 - under.A));

    /// <summary>A step <paramref name="t"/> (0 to 1) from this colour towards <paramref name="other"/>, in sRGB as CSS's
    /// color-mix does by default.</summary>
    public ColorF Mix(ColorF other, float t) =>
        new(R + (other.R - R) * t, G + (other.G - G) * t, B + (other.B - B) * t, A + (other.A - A) * t);

    /// <summary>The colour in Oklab: lightness 0 to 1, and the a and b axes (about -0.4 to 0.4), with its alpha.</summary>
    public (float L, float A, float B, float Alpha) ToOklab()
    {
        float r = ToLinear(R), g = ToLinear(G), b = ToLinear(B);
        float l = MathF.Cbrt(0.4122214708f * r + 0.5363325363f * g + 0.0514459929f * b);
        float m = MathF.Cbrt(0.2119034982f * r + 0.6806995451f * g + 0.1073969566f * b);
        float s = MathF.Cbrt(0.0883024619f * r + 0.2817188376f * g + 0.6299787005f * b);
        return (0.2104542553f * l + 0.7936177850f * m - 0.0040720468f * s,
            1.9779984951f * l - 2.4285922050f * m + 0.4505937099f * s,
            0.0259040371f * l + 0.7827717662f * m - 0.8086757660f * s, A);
    }

    /// <summary>A colour from Oklab (see <see cref="ToOklab"/>), clamped into sRGB.</summary>
    public static ColorF FromOklab(float lightness, float a, float b, float alpha = 1f)
    {
        float l = lightness + 0.3963377774f * a + 0.2158037573f * b;
        float m = lightness - 0.1055613458f * a - 0.0638541728f * b;
        float s = lightness - 0.0894841775f * a - 1.2914855480f * b;
        l = l * l * l; m = m * m * m; s = s * s * s;
        return new(ToSrgb(4.0767416621f * l - 3.3077115913f * m + 0.2309699292f * s),
            ToSrgb(-1.2684380046f * l + 2.6097574011f * m - 0.3413193965f * s),
            ToSrgb(-0.0041960863f * l - 0.7034186147f * m + 1.7076147010f * s), alpha);
    }

    private static float ToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    private static float ToSrgb(float c)
    {
        c = Math.Clamp(c, 0f, 1f);
        return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
    }
}

/// <summary>Pixel snapping.</summary>
public static class PixelSnap
{
    /// <summary>
    /// Rounds to the nearest whole number with halves going up. Unlike <see cref="MathF.Round(float)"/>
    /// (halves to even), this commutes with integer shifts: an edge at 365.5 and one at 372.5 both round up,
    /// so a box moved by whole pixels keeps its snapped size. A half a hair under (float error: an icon half a pixel
    /// into a card at 1.25, the card at 1501 one frame and 1502 the next) rounds up too, or the icon stepped a pixel
    /// against the card in some frames of a drag and not others.
    /// </summary>
    public static float Round(float v) => MathF.Floor(v + (0.5f + 1f / 256));

    /// <summary>
    /// The whole pixel a glyph's pen falls in, as <see cref="Round"/> does: a pen a hair under a whole pixel counts as on
    /// it, or a letter stepped a pixel against the rest of its line in some frames of a drag.
    /// </summary>
    public static float Floor(float v) => MathF.Floor(v + 1f / 256);
}
