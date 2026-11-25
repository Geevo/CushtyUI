using GpuCs.Text;

namespace GpuCs.UI;

/// <summary>
/// App-owned state of a <see cref="Ui{TMsg}.ColorField"/>: keep one instance per field and pass it on every render.
/// The colour is kept as hue, saturation and brightness (so the hue stays put while the colour is grey) and alpha.
/// The tree opens and closes the picker itself and delivers the field's message whenever the colour changes.
/// </summary>
public sealed class ColorState : IFieldPopup, ICommitField
{
    /// <param name="color">The starting colour (sRGB, 0 to 1).</param>
    /// <param name="alpha">The picker has an alpha slider, and the hex text has two more digits.</param>
    public ColorState(ColorF color, bool alpha = false)
    {
        HasAlpha = alpha;
        Hex = new TextEditor(12) { Filter = TextFilter.Hex, MaxLength = alpha ? 9 : 7 };
        Set(color);
    }

    /// <summary>The picker has an alpha slider.</summary>
    public bool HasAlpha { get; }

    /// <summary>Hue in degrees, 0 to 360.</summary>
    public float Hue => HueSlider.Value;

    /// <summary>Saturation, 0 to 1.</summary>
    public float Saturation { get; private set; }

    /// <summary>Brightness (HSV value), 0 to 1.</summary>
    public float Brightness { get; private set; }

    /// <summary>Opacity, 0 to 1 (1 without an alpha slider).</summary>
    public float Alpha => HasAlpha ? AlphaSlider.Value : 1;

    /// <summary>The colour.</summary>
    public ColorF Color => FromHsv(Hue, Saturation, Brightness, Alpha);

    /// <summary>The hex text being edited (#RRGGBB, or #RRGGBBAA with alpha).</summary>
    public TextEditor Hex { get; }

    /// <summary>The picker is open.</summary>
    public bool IsOpen { get; internal set; }

    /// <summary>Closes the picker.</summary>
    public void Close() => IsOpen = false;

    internal readonly SliderState HueSlider = new(0, 360, 0, 1);
    internal readonly SliderState AlphaSlider = new(0, 1, 1, 0.01f);
    internal bool OpenedByKey;
    private ColorF _hexFor;

    bool IFieldPopup.IsOpen { get => IsOpen; set => IsOpen = value; }
    bool IFieldPopup.OpenedByKey { get => OpenedByKey; set => OpenedByKey = value; }
    void IFieldPopup.Opening() => ShowHex();

    /// <summary>Sets the colour; true if it changed. A grey keeps the hue it had.</summary>
    public bool Set(ColorF color)
    {
        // NaN passes Math.Clamp unchanged: a colour or value with one in it (from a screen reader, say) is refused.
        if (float.IsNaN(color.R) || float.IsNaN(color.G) || float.IsNaN(color.B) || float.IsNaN(color.A))
        {
            return false;
        }

        ColorF before = Color;
        float red = Math.Clamp(color.R, 0, 1);
        float green = Math.Clamp(color.G, 0, 1);
        float blue = Math.Clamp(color.B, 0, 1);
        float max = MathF.Max(red, MathF.Max(green, blue));
        float min = MathF.Min(red, MathF.Min(green, blue));
        float chroma = max - min;
        if (chroma > 0)
        {
            // The hue's sixth of the circle, from whichever channel is largest.
            float hue;
            if (max == red)
            {
                hue = (green - blue) / chroma;
            }
            else if (max == green)
            {
                hue = 2 + ((blue - red) / chroma);
            }
            else
            {
                hue = 4 + ((red - green) / chroma);
            }

            hue *= 60;
            if (hue < 0)
            {
                hue += 360;
            }

            HueSlider.Value = hue;
        }

        Saturation = max > 0 ? chroma / max : 0;
        Brightness = max;
        AlphaSlider.Value = HasAlpha ? color.A : 1;
        ShowHex();
        return Color != before;
    }

    // The saturation and brightness square.
    internal bool SetSv(float saturation, float brightness)
    {
        if (float.IsNaN(saturation) || float.IsNaN(brightness))
        {
            return false;
        }

        saturation = Math.Clamp(saturation, 0, 1);
        brightness = Math.Clamp(brightness, 0, 1);
        if (saturation == Saturation && brightness == Brightness)
        {
            return false;
        }

        Saturation = saturation;
        Brightness = brightness;
        ShowHex();
        return true;
    }

    /// <summary>Reads the hex text: a colour sets it; anything else puts the hex of the colour back.</summary>
    public bool Commit()
    {
        if (TryParseHex(Hex.Text, HasAlpha, out ColorF parsed))
        {
            return Set(parsed);
        }

        ShowHex();
        return false;
    }

    // Before each render: the sliders move the colour without the state knowing, so the hex follows here.
    internal void SyncHex()
    {
        if (Color != _hexFor)
        {
            ShowHex();
        }
    }

    internal void ShowHex()
    {
        _hexFor = Color;
        Span<char> text = stackalloc char[9];
        int length = WriteHex(Color, HasAlpha, text);
        if (!Hex.Text.SequenceEqual(text[..length]))
        {
            Hex.SetText(text[..length]);
        }
    }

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

    /// <summary>A colour from hue (degrees), saturation and brightness (0 to 1).</summary>
    public static ColorF FromHsv(float hue, float saturation, float brightness, float alpha = 1)
    {
        float sector = ((hue % 360) + 360) % 360 / 60;
        float chroma = brightness * saturation;
        float middle = chroma * (1 - MathF.Abs((sector % 2) - 1));
        float minimum = brightness - chroma;
        (float red, float green, float blue) = (int)sector switch
        {
            0 => (chroma, middle, 0f),
            1 => (middle, chroma, 0f),
            2 => (0f, chroma, middle),
            3 => (0f, middle, chroma),
            4 => (middle, 0f, chroma),
            _ => (chroma, 0f, middle),
        };
        return new ColorF(red + minimum, green + minimum, blue + minimum, alpha);
    }
}
