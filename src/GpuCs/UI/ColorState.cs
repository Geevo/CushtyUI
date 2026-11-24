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
        if (float.IsNaN(color.R) || float.IsNaN(color.G) || float.IsNaN(color.B) || float.IsNaN(color.A)) return false;
        ColorF before = Color;
        float r = Math.Clamp(color.R, 0, 1), g = Math.Clamp(color.G, 0, 1), b = Math.Clamp(color.B, 0, 1);
        float max = MathF.Max(r, MathF.Max(g, b)), min = MathF.Min(r, MathF.Min(g, b)), d = max - min;
        if (d > 0)
        {
            float h = max == r ? (g - b) / d : max == g ? 2 + (b - r) / d : 4 + (r - g) / d;
            h *= 60;
            if (h < 0) h += 360;
            HueSlider.Value = h;
        }
        Saturation = max > 0 ? d / max : 0;
        Brightness = max;
        AlphaSlider.Value = HasAlpha ? color.A : 1;
        ShowHex();
        return Color != before;
    }

    // The saturation and brightness square.
    internal bool SetSv(float saturation, float brightness)
    {
        if (float.IsNaN(saturation) || float.IsNaN(brightness)) return false;
        saturation = Math.Clamp(saturation, 0, 1);
        brightness = Math.Clamp(brightness, 0, 1);
        if (saturation == Saturation && brightness == Brightness) return false;
        Saturation = saturation;
        Brightness = brightness;
        ShowHex();
        return true;
    }

    /// <summary>Reads the hex text: a colour sets it; anything else puts the hex of the colour back.</summary>
    public bool Commit()
    {
        if (TryParseHex(Hex.Text, HasAlpha, out ColorF c)) return Set(c);
        ShowHex();
        return false;
    }

    // Before each render: the sliders move the colour without the state knowing, so the hex follows here.
    internal void SyncHex()
    {
        if (Color != _hexFor) ShowHex();
    }

    internal void ShowHex()
    {
        _hexFor = Color;
        Span<char> text = stackalloc char[9];
        int n = WriteHex(Color, HasAlpha, text);
        if (!Hex.Text.SequenceEqual(text[..n])) Hex.SetText(text[..n]);
    }

    /// <summary>Writes #RRGGBB (or #RRGGBBAA) into <paramref name="dest"/> (9 chars at most); returns the length.</summary>
    public static int WriteHex(ColorF c, bool alpha, Span<char> dest)
    {
        const string Digits = "0123456789ABCDEF";
        dest[0] = '#';
        int n = 1;
        Span<float> parts = [c.R, c.G, c.B, c.A];
        for (int i = 0; i < (alpha ? 4 : 3); i++)
        {
            int v = (int)MathF.Round(Math.Clamp(parts[i], 0, 1) * 255);
            dest[n++] = Digits[v >> 4];
            dest[n++] = Digits[v & 15];
        }
        return n;
    }

    /// <summary>Reads #RGB, #RRGGBB or (with <paramref name="alpha"/>) #RRGGBBAA, with or without the #.</summary>
    public static bool TryParseHex(ReadOnlySpan<char> text, bool alpha, out ColorF color)
    {
        color = default;
        text = text.Trim();
        if (text.StartsWith("#")) text = text[1..];
        Span<int> v = stackalloc int[4];
        v[3] = 255;
        if (text.Length == 3)
        {
            for (int i = 0; i < 3; i++)
            {
                int d = HexDigit(text[i]);
                if (d < 0) return false;
                v[i] = d * 17;
            }
        }
        else if (text.Length == 6 || (alpha && text.Length == 8))
        {
            for (int i = 0; i < text.Length / 2; i++)
            {
                int hi = HexDigit(text[2 * i]), lo = HexDigit(text[2 * i + 1]);
                if (hi < 0 || lo < 0) return false;
                v[i] = hi * 16 + lo;
            }
        }
        else return false;
        color = new ColorF(v[0] / 255f, v[1] / 255f, v[2] / 255f, v[3] / 255f);
        return true;
    }

    private static int HexDigit(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };

    /// <summary>A colour from hue (degrees), saturation and brightness (0 to 1).</summary>
    public static ColorF FromHsv(float hue, float saturation, float brightness, float alpha = 1)
    {
        float h = (hue % 360 + 360) % 360 / 60;
        float c = brightness * saturation;
        float x = c * (1 - MathF.Abs(h % 2 - 1));
        float m = brightness - c;
        (float r, float g, float b) = (int)h switch
        {
            0 => (c, x, 0f),
            1 => (x, c, 0f),
            2 => (0f, c, x),
            3 => (0f, x, c),
            4 => (x, 0f, c),
            _ => (c, 0f, x),
        };
        return new ColorF(r + m, g + m, b + m, alpha);
    }
}
