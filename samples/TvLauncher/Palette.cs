/// <summary>The two colours a picture is known by, taken from its pixels.</summary>
public static class Palette
{
    private const int Hues = 24;
    private const int Step = 3;            // every third pixel each way is plenty
    private const float LeastColour = 0.03f; // under this share of coloured pixels a picture is grey

    /// <summary>The strongest hue in the picture, and the next one apart from it, or the first darkened.</summary>
    public static (ColorF Color, ColorF Second) Of(int width, int height, ReadOnlySpan<byte> rgba)
    {
        Span<float> weights = stackalloc float[Hues];
        Span<float> saturations = stackalloc float[Hues];
        int seen = 0;
        for (int y = 0; y < height; y += Step)
        {
            for (int x = 0; x < width; x += Step)
            {
                ReadOnlySpan<byte> pixel = rgba.Slice(((y * width) + x) * 4, 4);
                seen++;
                (float hue, float saturation, float value) = Hsv(pixel[0] / 255f, pixel[1] / 255f, pixel[2] / 255f);
                float weight = saturation * value * (pixel[3] / 255f);
                if (saturation > 0.25f && value > 0.2f)
                {
                    int bin = (int)(hue * Hues) % Hues;
                    weights[bin] += weight;
                    saturations[bin] += weight * saturation;
                }
            }
        }

        int first = Heaviest(weights, apartFrom: null);
        if (weights[first] < seen * LeastColour)
        {
            return (Artwork.None.Color, Artwork.None.Second);
        }

        float firstSaturation = Math.Clamp(saturations[first] / weights[first], 0.55f, 0.95f);
        ColorF color = FromHsv((first + 0.5f) / Hues, firstSaturation, 0.88f);
        int second = Heaviest(weights, apartFrom: first);
        return weights[second] > weights[first] * 0.12f
            ? (color, FromHsv((second + 0.5f) / Hues, 0.8f, 0.55f))
            : (color, FromHsv(((first + 0.5f) / Hues) + 0.06f, firstSaturation, 0.42f));
    }

    /// <summary>
    /// The two colours put under a picture with clear parts, so its tile needs no fill of its own: a tile painted twice
    /// is more than a TV box's GPU has time for.
    /// </summary>
    public static void Under(int width, int height, Span<byte> rgba, ColorF color, ColorF second)
    {
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Span<byte> pixel = rgba.Slice(((y * width) + x) * 4, 4);
                if (pixel[3] == 255)
                {
                    continue;
                }

                ColorF under = color.Mix(second, ((x / (float)width) + (y / (float)height)) / 2);
                float shown = pixel[3] / 255f;
                pixel[0] = Over(pixel[0], under.R, shown);
                pixel[1] = Over(pixel[1], under.G, shown);
                pixel[2] = Over(pixel[2], under.B, shown);
                pixel[3] = 255;
            }
        }
    }

    private static byte Over(byte top, float under, float shown) =>
        (byte)Math.Clamp((top * shown) + (under * 255 * (1 - shown)) + 0.5f, 0, 255);

    private static int Heaviest(ReadOnlySpan<float> weights, int? apartFrom)
    {
        int heaviest = apartFrom is { } start ? (start + (Hues / 2)) % Hues : 0;
        for (int bin = 0; bin < Hues; bin++)
        {
            int apart = apartFrom is { } from ? Math.Abs(bin - from) : Hues;
            bool isApart = Math.Min(apart, Math.Abs(Hues - apart)) >= 3 || apartFrom == null;
            if (isApart && weights[bin] > weights[heaviest])
            {
                heaviest = bin;
            }
        }

        return heaviest;
    }

    private static (float Hue, float Saturation, float Value) Hsv(float red, float green, float blue)
    {
        float most = Math.Max(red, Math.Max(green, blue)), range = most - Math.Min(red, Math.Min(green, blue));
        if (range <= 0)
        {
            return (0, 0, most);
        }

        float sixth;
        if (most == red)
        {
            sixth = ((green - blue) / range) + (green < blue ? 6 : 0);
        }
        else if (most == green)
        {
            sixth = ((blue - red) / range) + 2;
        }
        else
        {
            sixth = ((red - green) / range) + 4;
        }

        return (sixth / 6, range / most, most);
    }

    private static ColorF FromHsv(float hue, float saturation, float value)
    {
        float Channel(float offset)
        {
            float place = (offset + (hue * 6)) % 6;
            return value - (value * saturation * Math.Clamp(Math.Min(place, 4 - place), 0, 1));
        }

        return new ColorF(Channel(5), Channel(3), Channel(1));
    }
}
