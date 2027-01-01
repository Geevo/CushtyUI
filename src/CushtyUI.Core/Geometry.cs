using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CushtyUI;

/// <summary>Axis-aligned rectangle in logical (DPI-independent) pixels.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct RectF(float X, float Y, float Width, float Height)
{
    /// <summary>The right edge: <c>X + Width</c>.</summary>
    public float Right => X + Width;
    /// <summary>The bottom edge: <c>Y + Height</c>.</summary>
    public float Bottom => Y + Height;
    /// <summary>The point in the middle.</summary>
    public Vector2 Center => new(X + (Width * 0.5f), Y + (Height * 0.5f));

    /// <summary>Whether a point is inside: the left and top edges count, the right and bottom don't.</summary>
    public bool Contains(float px, float py) => px >= X && py >= Y && px < Right && py < Bottom;

    /// <summary>A rectangle of this size round a middle point.</summary>
    public static RectF FromCenter(float cx, float cy, float width, float height) =>
        new(cx - (width * 0.5f), cy - (height * 0.5f), width, height);

    /// <summary>Larger than any window: a clip that cuts nothing.</summary>
    public static RectF Infinite => new(-1e7f, -1e7f, 2e7f, 2e7f);

    /// <summary>It has no width or no height.</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>The part both cover; empty where they don't meet.</summary>
    public RectF Intersect(RectF other)
    {
        float x0 = MathF.Max(X, other.X), y0 = MathF.Max(Y, other.Y);
        float x1 = MathF.Min(Right, other.Right), y1 = MathF.Min(Bottom, other.Bottom);
        return new RectF(x0, y0, MathF.Max(0, x1 - x0), MathF.Max(0, y1 - y0));
    }

    /// <summary>The smallest rect covering both.</summary>
    public RectF Union(RectF other)
    {
        float x0 = MathF.Min(X, other.X), y0 = MathF.Min(Y, other.Y);
        return new RectF(x0, y0, MathF.Max(Right, other.Right) - x0, MathF.Max(Bottom, other.Bottom) - y0);
    }

    /// <summary>Whether the two overlap. Ones that only touch along an edge don't.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Intersects(RectF other) => X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;

    /// <summary>This rectangle moved by <paramref name="dx"/> and <paramref name="dy"/>, the same size.</summary>
    public RectF Offset(float dx, float dy) => new(X + dx, Y + dy, Width, Height);
}

/// <summary>Straight (non-premultiplied) RGBA colour, components in 0..1, sRGB-encoded.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct ColorF(float R, float G, float B, float A = 1f)
{
    /// <summary>From a web colour, <c>0x3373E6</c>, and how solid it is.</summary>
    public static ColorF FromRgb(uint rgb, float alpha = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);

    /// <summary>No colour at all.</summary>
    public static ColorF Transparent => default;

    /// <summary>Solid white.</summary>
    public static ColorF White => new(1, 1, 1);

    /// <summary>Solid black.</summary>
    public static ColorF Black => new(0, 0, 0);

    /// <summary>Red, green, blue and alpha as a vector's X, Y, Z and W.</summary>
    public Vector4 ToVector4() => new(R, G, B, A);

    /// <summary>"#RRGGBB", or "#RRGGBBAA" when not opaque, as an inspector shows it.</summary>
    public override string ToString()
    {
        Span<char> text = stackalloc char[9];
        return new string(text[..WriteHex(this, A < 1, text)]);
    }

    /// <summary>
    /// "#rgb", "#rrggbb" or "#rrggbbaa" (the # is optional); throws <see cref="FormatException"/> otherwise.
    /// </summary>
    public static ColorF Hex(ReadOnlySpan<char> text)
    {
        if (!TryParseHex(text, alpha: true, out ColorF color))
        {
            throw new FormatException($"Not a hex colour: {text}");
        }

        return color;
    }

    /// <summary>Reads "#rgb", "#rrggbb" or "#rrggbbaa", with or without the #.</summary>
    public static bool TryParseHex(ReadOnlySpan<char> text, out ColorF color) =>
        TryParseHex(text, alpha: true, out color);

    /// <summary>
    /// Writes #RRGGBB (or #RRGGBBAA) into <paramref name="dest"/> (9 chars at most); returns the length.
    /// </summary>
    public static int WriteHex(ColorF color, bool alpha, Span<char> dest)
    {
        const string Digits = "0123456789ABCDEF";
        dest[0] = '#';
        int length = 1;
        Span<float> parts = [color.R, color.G, color.B, color.A];
        for (int i = 0; i < (alpha ? 4 : 3); i++)
        {
            int level = (int)MathF.Round(Math.Clamp(parts[i], 0, 1) * 255);
            dest[length++] = Digits[level >> 4];
            dest[length++] = Digits[level & 15];
        }

        return length;
    }

    /// <summary>Reads #RGB, #RRGGBB or (with <paramref name="alpha"/>) #RRGGBBAA, with or without the #.</summary>
    public static bool TryParseHex(ReadOnlySpan<char> text, bool alpha, out ColorF color)
    {
        color = default;
        text = text.Trim();
        if (text.StartsWith("#"))
        {
            text = text[1..];
        }

        Span<int> channels = stackalloc int[4];
        channels[3] = 255;
        if (text.Length == 3)
        {
            for (int i = 0; i < 3; i++)
            {
                int digit = HexDigit(text[i]);
                if (digit < 0)
                {
                    return false;
                }

                channels[i] = digit * 17;
            }
        }
        else if (text.Length == 6 || (alpha && text.Length == 8))
        {
            for (int i = 0; i < text.Length / 2; i++)
            {
                int high = HexDigit(text[2 * i]);
                int low = HexDigit(text[(2 * i) + 1]);
                if (high < 0 || low < 0)
                {
                    return false;
                }

                channels[i] = (high * 16) + low;
            }
        }
        else
        {
            return false;
        }

        color = new ColorF(channels[0] / 255f, channels[1] / 255f, channels[2] / 255f, channels[3] / 255f);
        return true;
    }

    private static int HexDigit(char character) => character switch
    {
        >= '0' and <= '9' => character - '0',
        >= 'a' and <= 'f' => character - 'a' + 10,
        >= 'A' and <= 'F' => character - 'A' + 10,
        _ => -1,
    };

    /// <summary>This colour with another alpha.</summary>
    public ColorF WithAlpha(float alpha) => new(R, G, B, alpha);

    /// <summary>
    /// <paramref name="top"/> laid over <paramref name="under"/>: the hover or pressed look of a filled control,
    /// <c>ColorF.Over(theme.Accent, theme.Hover)</c>, as the built-in buttons do it.
    /// </summary>
    public static ColorF Over(ColorF under, ColorF top) =>
        new(
            under.R + ((top.R - under.R) * top.A),
            under.G + ((top.G - under.G) * top.A),
            under.B + ((top.B - under.B) * top.A),
            under.A + (top.A * (1 - under.A)));

    /// <summary>
    /// A step <paramref name="amount"/> (0 to 1) from this colour towards <paramref name="other"/>, in sRGB as CSS's
    /// color-mix does by default.
    /// </summary>
    public ColorF Mix(ColorF other, float amount) =>
        new(
            R + ((other.R - R) * amount),
            G + ((other.G - G) * amount),
            B + ((other.B - B) * amount),
            A + ((other.A - A) * amount));

    /// <summary>WCAG's relative luminance of the colour, 0 for black to 1 for white, ignoring alpha.</summary>
    public float Luminance =>
        (0.2126f * LinearForLuminance(R)) + (0.7152f * LinearForLuminance(G)) + (0.0722f * LinearForLuminance(B));

    /// <summary>WCAG's contrast ratio between this colour and <paramref name="other"/>, 1 to 21, ignoring alpha: text
    /// wants 4.5, or 3 from 24 px or for a control's edge.</summary>
    public float Contrast(ColorF other)
    {
        float mine = Luminance, theirs = other.Luminance;
        return (MathF.Max(mine, theirs) + 0.05f) / (MathF.Min(mine, theirs) + 0.05f);
    }

    /// <summary>
    /// This colour, as little lighter or darker as it takes to reach <paramref name="minContrast"/> against
    /// <paramref name="background"/>, keeping its hue and chroma in Oklab: the accent as text on a dark page, a tag's
    /// colour on its own tint, an avatar's fill under white initials (<c>fill.ReadableOn(ColorF.White)</c>). A colour
    /// that already reads is returned as it is; one that can't reach it either way comes back as black or white,
    /// whichever is further.
    /// </summary>
    public ColorF ReadableOn(ColorF background, float minContrast = 4.5f)
    {
        // Most text reads already, and saying so takes a few nanoseconds, less than looking it up: a page of 2,000
        // labels on as many tints asked for each on every render.
        if (ClearlyReadsOn(background, minContrast) || Contrast(background) >= minContrast)
        {
            return this;
        }

        // The search takes a few microseconds; pages ask for the same few pairs every render, so the answers are kept,
        // a small table per thread.
        Readable[] cache = s_readable ??= new Readable[64];
        int slot = (HashCode.Combine(this, background, minContrast) & int.MaxValue) % cache.Length;
        ref Readable hit = ref cache[slot];
        if (hit.Set && hit.From == this && hit.On == background && hit.Min == minContrast)
        {
            return hit.Result;
        }

        ColorF result = SearchReadable(background, minContrast);
        hit = new Readable(this, background, minContrast, result, true);
        return result;
    }

    // Whether the contrast is enough by more than a quick luminance can be wrong by: what it says yes to, Contrast does
    // too. A label's colour is asked for on every render, and nearly all are far from the line.
    private bool ClearlyReadsOn(ColorF background, float minContrast)
    {
        const float MostWrong = 0.003f;
        var mine = new Vector4(R, G, B, 0);
        var under = new Vector4(background.R, background.G, background.B, 0);
        if (Vector4.Clamp(mine, Vector4.Zero, Vector4.One) != mine
            || Vector4.Clamp(under, Vector4.Zero, Vector4.One) != under)
        {
            return false;
        }

        float luminance = QuickLuminance(mine), luminanceUnder = QuickLuminance(under);
        float lighter = MathF.Max(luminance, luminanceUnder) - MostWrong;
        float darker = MathF.Min(luminance, luminanceUnder) + MostWrong;
        return lighter + 0.05f >= minContrast * (darker + 0.05f);
    }

    // Luminance with a cubic in place of each channel's power of 2.4, within 0.0017 of it from 0 to 1.
    private static float QuickLuminance(Vector4 channels)
    {
        Vector4 slope = (channels * 0.305306f) + new Vector4(0.682171f);
        Vector4 linear = channels * ((channels * slope) + new Vector4(0.0125229f));
        return Vector4.Dot(linear, new Vector4(0.2126f, 0.7152f, 0.0722f, 0));
    }

    private readonly record struct Readable(ColorF From, ColorF On, float Min, ColorF Result, bool Set);

    [ThreadStatic] private static Readable[]? s_readable;

    private ColorF SearchReadable(ColorF background, float minContrast)
    {
        if (Contrast(background) >= minContrast)
        {
            return this;
        }

        (float lightness, float greenRed, float blueYellow, _) = ToOklab();
        float backgroundLightness = background.ToOklab().L;
        // Away from the background first; the other way only if that can't get there.
        bool lighter = lightness >= backgroundLightness;
        for (int attempt = 0; attempt < 2; attempt++, lighter = !lighter)
        {
            float far = lighter ? 1f : 0f;
            if (FromOklab(far, greenRed, blueYellow, A).Contrast(background) < minContrast)
            {
                continue;
            }

            float near = lightness;
            for (int i = 0; i < 24; i++)
            {
                float mid = (near + far) * 0.5f;
                if (FromOklab(mid, greenRed, blueYellow, A).Contrast(background) >= minContrast)
                {
                    far = mid;
                }
                else
                {
                    near = mid;
                }
            }

            return FromOklab(far, greenRed, blueYellow, A);
        }

        ColorF white = new(1, 1, 1, A), black = new(0, 0, 0, A);
        return white.Contrast(background) >= black.Contrast(background) ? white : black;
    }

    /// <summary>
    /// The colour in Oklab: lightness 0 to 1, and the a and b axes (about -0.4 to 0.4), with its alpha.
    /// </summary>
    public (float L, float A, float B, float Alpha) ToOklab()
    {
        float red = ToLinear(R), green = ToLinear(G), blue = ToLinear(B);
        float longCone = MathF.Cbrt((0.4122214708f * red) + (0.5363325363f * green) + (0.0514459929f * blue));
        float mediumCone = MathF.Cbrt((0.2119034982f * red) + (0.6806995451f * green) + (0.1073969566f * blue));
        float shortCone = MathF.Cbrt((0.0883024619f * red) + (0.2817188376f * green) + (0.6299787005f * blue));
        return ((0.2104542553f * longCone) + (0.7936177850f * mediumCone) - (0.0040720468f * shortCone),
            (1.9779984951f * longCone) - (2.4285922050f * mediumCone) + (0.4505937099f * shortCone),
            (0.0259040371f * longCone) + (0.7827717662f * mediumCone) - (0.8086757660f * shortCone), A);
    }

    /// <summary>A colour from Oklab (see <see cref="ToOklab"/>), clamped into sRGB.</summary>
    public static ColorF FromOklab(float lightness, float greenRed, float blueYellow, float alpha = 1f)
    {
        float longCone = lightness + (0.3963377774f * greenRed) + (0.2158037573f * blueYellow);
        float mediumCone = lightness - (0.1055613458f * greenRed) - (0.0638541728f * blueYellow);
        float shortCone = lightness - (0.0894841775f * greenRed) - (1.2914855480f * blueYellow);
        longCone = longCone * longCone * longCone;
        mediumCone = mediumCone * mediumCone * mediumCone;
        shortCone = shortCone * shortCone * shortCone;
        return new(ToSrgb((4.0767416621f * longCone) - (3.3077115913f * mediumCone) + (0.2309699292f * shortCone)),
            ToSrgb((-1.2684380046f * longCone) + (2.6097574011f * mediumCone) - (0.3413193965f * shortCone)),
            ToSrgb((-0.0041960863f * longCone) - (0.7034186147f * mediumCone) + (1.7076147010f * shortCone)), alpha);
    }

    // ToLinear for WCAG's luminance, from a table between points 1/4096 apart, as a contrast is asked of every label
    // on every render and MathF.Pow took most of it: a luminance within 1.4e-7 of the formula's, about a float's own
    // step. Oklab's conversions keep the formula, so mixed colours stay as they were.
    private static float LinearForLuminance(float channel)
    {
        if (channel <= 0.04045f || channel >= 1f)
        {
            return ToLinear(channel);
        }

        float place = channel * LinearSteps;
        int below = (int)place;
        float[] table = LinearTable;
        return table[below] + ((table[below + 1] - table[below]) * (place - below));
    }

    private const int LinearSteps = 4096;

    private static readonly float[] LinearTable = MakeLinearTable();

    private static float[] MakeLinearTable()
    {
        var table = new float[LinearSteps + 1];
        for (int i = 0; i <= LinearSteps; i++)
        {
            table[i] = (float)Math.Pow(((i / (double)LinearSteps) + 0.055) / 1.055, 2.4);
        }

        return table;
    }

    private static float ToLinear(float channel) =>
        channel <= 0.04045f ? channel / 12.92f : MathF.Pow((channel + 0.055f) / 1.055f, 2.4f);

    private static float ToSrgb(float channel)
    {
        channel = Math.Clamp(channel, 0f, 1f);
        return channel <= 0.0031308f ? channel * 12.92f : (1.055f * MathF.Pow(channel, 1 / 2.4f)) - 0.055f;
    }
}

/// <summary>Pixel snapping.</summary>
internal static class PixelSnap
{
    /// <summary>
    /// Rounds to the nearest whole number with halves going up. Unlike <see cref="MathF.Round(float)"/>
    /// (halves to even), this commutes with integer shifts: an edge at 365.5 and one at 372.5 both round up,
    /// so a box moved by whole pixels keeps its snapped size. A half a hair under (float error: an icon half a pixel
    /// into a card at 1.25, the card at 1501 one frame and 1502 the next) rounds up too, or the icon stepped a pixel
    /// against the card in some frames of a drag and not others.
    /// </summary>
    public static float Round(float value) => MathF.Floor(value + (0.5f + (1f / 256)));

    /// <summary>
    /// The whole pixel a glyph's pen falls in, as <see cref="Round"/> does: a pen a hair under a whole pixel counts as
    /// on it, or a letter stepped a pixel against the rest of its line in some frames of a drag.
    /// </summary>
    public static float Floor(float value) => MathF.Floor(value + (1f / 256));

    /// <summary>
    /// <see cref="Floor"/> counted in parts of a pixel: how many of a whole one's <paramref name="bins"/> (a power of
    /// two) lie below it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int BinsBelow(float value, int bins)
    {
        float position = (value + (1f / 256)) * bins;
        int whole = float.ConvertToIntegerNative<int>(position);
        return whole > position ? whole - 1 : whole;
    }
}
