using System.Globalization;
using GpuCs.Text;

namespace GpuCs.UI;

/// <summary>A field the element tree reads back when editing ends (Enter, or focus leaving it).</summary>
internal interface ICommitField
{
    /// <summary>Reads the text into the value and shows the value again; true if the value changed.</summary>
    bool Commit();
}

/// <summary>
/// App-owned state of a <see cref="Ui{TMsg}.NumberField"/>: keep one instance per field and pass it on every render.
/// The text being typed is the field's own (<see cref="Editor"/>); the tree reads it into <see cref="Value"/> when
/// editing ends (Enter, or focus leaving the field), or when it steps, and delivers the field's message if the value
/// changed.
/// </summary>
public sealed class NumberState : ICommitField
{
    private readonly string _format;
    private double _value;

    /// <param name="value">The starting value (clamped and rounded).</param>
    /// <param name="min">The least value.</param>
    /// <param name="max">The greatest value.</param>
    /// <param name="step">What Up, Down and the steppers add or take away (Page Up and Page Down: ten of them).</param>
    /// <param name="decimals">Digits after the point that the value keeps and shows.</param>
    public NumberState(double value = 0, double min = 0, double max = 100, double step = 1, int decimals = 0)
    {
        if (!(max >= min)) throw new ArgumentException("max must not be less than min.", nameof(max));
        if (!(step > 0)) throw new ArgumentException("step must be positive.", nameof(step));
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 10);
        Min = min;
        Max = max;
        Step = step;
        Decimals = decimals;
        _format = "F" + decimals.ToString(CultureInfo.InvariantCulture);
        Editor = new TextEditor(24) { Filter = TextFilter.Number, MaxLength = 32 };
        _value = Fit(value);
        Show();
    }

    public double Min { get; }
    public double Max { get; }
    public double Step { get; }
    public int Decimals { get; }

    /// <summary>The value: within [Min, Max], rounded to <see cref="Decimals"/>.</summary>
    public double Value => _value;

    /// <summary>The text being edited. Typing takes digits, a sign and a decimal point only.</summary>
    public TextEditor Editor { get; }

    /// <summary>Sets the value (clamped and rounded) and shows it; true if it changed.</summary>
    public bool Set(double value)
    {
        double v = Fit(value);
        bool changed = v != _value;
        _value = v;
        Show();
        return changed;
    }

    /// <summary>Adds <paramref name="steps"/> steps to what is typed (or to the value, if that isn't a number).</summary>
    public bool StepBy(int steps)
    {
        double from = TryRead(out double typed) ? typed : _value;
        return Set(from + steps * Step);
    }

    /// <summary>Reads the text: a number becomes the value (clamped and rounded); anything else puts the value back.</summary>
    public bool Commit() => TryRead(out double typed) ? Set(typed) : Set(_value);

    private bool TryRead(out double value)
    {
        ReadOnlySpan<char> text = Editor.Text.Trim();
        Span<char> plain = stackalloc char[Math.Min(64, text.Length)];
        if (text.Length > plain.Length) { value = 0; return false; }
        int n = 0;
        foreach (char c in text) plain[n++] = c switch { ',' => '.', '−' => '-', _ => c };
        return double.TryParse(plain[..n], NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    private double Fit(double v)
    {
        if (double.IsNaN(v)) v = Min;
        v = Math.Round(v, Decimals, MidpointRounding.AwayFromZero);
        return Math.Clamp(v, Min, Max);
    }

    private void Show()
    {
        Span<char> text = stackalloc char[40];
        if (!_value.TryFormat(text, out int n, _format, CultureInfo.InvariantCulture)) n = 0;
        if (!Editor.Text.SequenceEqual(text[..n])) Editor.SetText(text[..n]);
    }
}
