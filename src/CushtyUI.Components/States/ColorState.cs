using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// App-owned state of a <c>ColorField</c>: keep one instance per field and pass it on every render.
/// The colour is kept as hue, saturation and brightness (so the hue stays put while the colour is grey) and alpha.
/// The field opens and closes the picker itself and delivers the field's message whenever the colour changes.
/// </summary>
public sealed class ColorState : ControlState, IValueSource
{
    internal const int FieldPart = 1;
    internal const int SquarePart = 2;
    internal const int HexPart = 3;

    /// <summary>A colour picker, closed, on a starting colour.</summary>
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

    /// <summary>Slider state controlling the hue channel (0..360).</summary>
    public SliderState HueSliderState => HueSlider;

    /// <summary>Slider state controlling the alpha channel (0..1).</summary>
    public SliderState AlphaSliderState => AlphaSlider;
    private bool _openedByKey;
    private bool _hexFocused;

    /// <summary>The saturation and brightness square: what is dragged in it, and its value.</summary>
    internal ColorSquare Square => field ??= new ColorSquare(this);

    private ColorF _hexFor;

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

            HueSlider.Place(hue);
        }

        Saturation = max > 0 ? chroma / max : 0;
        Brightness = max;
        AlphaSlider.Place(HasAlpha ? color.A : 1);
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

    double IValueSource.Value => double.NaN;

    double IValueSource.Minimum => 0;

    double IValueSource.Maximum => 0;

    double IValueSource.Step => 0;

    string IValueSource.ValueText => Hex.Text.ToString();

    // The closed field: Space, Enter, Alt+Down and Alt+Up open it. The picker: the arrows move in the square, and Enter
    // reads the hex.
    /// <inheritdoc/>
    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        bool plain = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
        if (!IsOpen)
        {
            bool opens = plain
                ? key is Keys.Enter or Keys.KeypadEnter or Keys.Space
                : (modifiers & KeyModifiers.Alt) != 0 && key is Keys.Up or Keys.Down;
            if (opens && FocusedPart == FieldPart)
            {
                Open(byKey: true);
                return true;
            }

            return false;
        }

        switch (FocusedPart)
        {
            case SquarePart:
                return SquareKey(key, modifiers);
            case HexPart when plain && key is Keys.Enter or Keys.KeypadEnter:
                Tell(Commit());
                return true;
            case FieldPart:
            case null when !Focused:
                // Opened with the pointer, nothing in it has the focus: the keys that move go to the square.
                if (plain && IsMove(key))
                {
                    FocusPart(SquarePart);
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    private static bool IsMove(int key) =>
        key is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End;

    // Left and Right move the saturation, Up and Down the brightness, by 1% (Shift: 10%).
    private bool SquareKey(int key, KeyModifiers modifiers)
    {
        float by = (modifiers & KeyModifiers.Shift) != 0 ? 0.1f : 0.01f;
        float saturation = Saturation;
        float brightness = Brightness;
        switch (key)
        {
            case Keys.Right:
                saturation += by;
                break;
            case Keys.Left:
                saturation -= by;
                break;
            case Keys.Up:
                brightness += by;
                break;
            case Keys.Down:
                brightness -= by;
                break;
            case Keys.PageUp:
                brightness += 0.1f;
                break;
            case Keys.PageDown:
                brightness -= 0.1f;
                break;
            case Keys.Home:
                saturation = 0;
                break;
            case Keys.End:
                saturation = 1;
                break;
            default:
                return false;
        }

        if (SetSv(saturation, brightness))
        {
            Send();
        }

        return true;
    }

    // The hex is read as the focus leaves it.
    /// <inheritdoc/>
    protected override void OnFocus()
    {
        bool left = _hexFocused && FocusedPart != HexPart;
        _hexFocused = FocusedPart == HexPart;
        if (left)
        {
            Tell(Commit());
        }
    }

    /// <inheritdoc/>
    protected override void OnClick(int part)
    {
        if (part != FieldPart)
        {
            return;
        }

        if (IsOpen)
        {
            OnDismiss();
        }
        else
        {
            Open(ClickedByKey);
        }
    }

    /// <inheritdoc/>
    protected override void OnOpened()
    {
        if (_openedByKey)
        {
            FocusPart(SquarePart);
        }
    }

    /// <inheritdoc/>
    protected override void OnDismiss()
    {
        IsOpen = false;
        Redraw();
    }

    // The square's value is its saturation.
    /// <inheritdoc/>
    protected override bool OnSetValue(double value)
    {
        if (SetSv((float)value, Brightness))
        {
            Send();
        }

        return true;
    }

    private void Open(bool byKey)
    {
        ShowHex();
        IsOpen = true;
        _openedByKey = byKey;
        Redraw();
    }

    private void Tell(bool changed)
    {
        Redraw();
        if (changed)
        {
            Send();
        }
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
    /// <summary>Syncs the hex editor text to the current colour when the editor is not focused.</summary>
    public void SyncHex()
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
    public static int WriteHex(ColorF color, bool alpha, Span<char> dest) => ColorF.WriteHex(color, alpha, dest);

    /// <summary>Reads #RGB, #RRGGBB or (with <paramref name="alpha"/>) #RRGGBBAA, with or without the #.</summary>
    public static bool TryParseHex(ReadOnlySpan<char> text, bool alpha, out ColorF color) =>
        ColorF.TryParseHex(text, alpha, out color);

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

// The picker's square follows the pointer held on it: saturation across, brightness up.
internal sealed class ColorSquare(ColorState color) : PointerDrag, IValueSource
{
    public double Value => color.Saturation;

    public double Minimum => 0;

    public double Maximum => 1;

    public double Step => 0.01f;

    protected override bool OnDrag() =>
        Phase != DragPhase.Up
        && Size.X > 0
        && Size.Y > 0
        && color.SetSv(Point.X / Size.X, 1 - (Point.Y / Size.Y));
}
