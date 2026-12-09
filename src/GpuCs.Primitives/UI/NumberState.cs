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

    /// <param name="value">The starting value (clamped and rounded).</param>
    /// <param name="min">The least value.</param>
    /// <param name="max">The greatest value.</param>
    /// <param name="step">What Up, Down and the steppers add or take away (Page Up and Page Down: ten of them).</param>
    /// <param name="decimals">Digits after the point that the value keeps and shows.</param>
    public NumberState(double value = 0, double min = 0, double max = 100, double step = 1, int decimals = 0)
    {
        if (!(max >= min))
        {
            throw new ArgumentException("max must not be less than min.", nameof(max));
        }

        if (!(step > 0))
        {
            throw new ArgumentException("step must be positive.", nameof(step));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 10);
        Min = min;
        Max = max;
        Step = step;
        Decimals = decimals;
        _format = "F" + decimals.ToString(CultureInfo.InvariantCulture);
        Editor = new TextEditor(24) { Filter = TextFilter.Number, MaxLength = 32 };
        Value = Fit(value);
        Show();
    }

    public double Min { get; }
    public double Max { get; }
    public double Step { get; }
    public int Decimals { get; }

    /// <summary>The value: within [Min, Max], rounded to <see cref="Decimals"/>.</summary>
    public double Value { get; private set; }

    /// <summary>The text being edited. Typing takes digits, a sign and a decimal point only.</summary>
    public TextEditor Editor { get; }

    /// <summary>Sets the value (clamped and rounded) and shows it; true if it changed.</summary>
    public bool Set(double value) => SetFitted(Fit(value));

    private bool SetFitted(double fitted)
    {
        bool changed = fitted != Value;
        Value = fitted;
        Show();
        return changed;
    }

    /// <summary>
    /// Adds <paramref name="steps"/> steps to what is typed (or to the value, if that isn't a number).
    /// </summary>
    public bool StepBy(int steps) => SetFitted(StepValue(StepStart(), steps));

    /// <summary>Whether stepping would change the number being edited, accounting for rounding and limits.</summary>
    public bool CanStep(int steps)
    {
        double from = StepStart();
        return StepValue(from, steps) != from;
    }

    private double StepStart() => TryRead(out double typed) ? typed : Value;

    private double StepValue(double from, int steps) => Fit(from + (steps * Step));

    /// <summary>
    /// Reads the text: a number becomes the value (clamped and rounded); anything else puts the value back.
    /// </summary>
    public bool Commit() => TryRead(out double typed) ? Set(typed) : Set(Value);

    private bool TryRead(out double value)
    {
        ReadOnlySpan<char> text = Editor.Text.Trim();
        Span<char> plain = stackalloc char[Math.Min(64, text.Length)];
        if (text.Length > plain.Length)
        {
            value = 0;
            return false;
        }

        int length = 0;
        foreach (char character in text)
        {
            plain[length++] = character switch { ',' => '.', '−' => '-', _ => character };
        }

        return double.TryParse(plain[..length], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    private double Fit(double value)
    {
        if (double.IsNaN(value))
        {
            value = Min;
        }

        value = Math.Round(value, Decimals, MidpointRounding.AwayFromZero);

        // Held within the values of Decimals digits between Min and Max, which the field can show: a Max of 1.25 with
        // one decimal is 1.2, as 1.25 would show as a number it isn't and change when the field is left.
        double unit = Math.Pow(10, -Decimals);
        double least = Math.Round(Min, Decimals, MidpointRounding.AwayFromZero);
        if (least < Min)
        {
            least = Math.Round(least + unit, Decimals);
        }

        double most = Math.Round(Max, Decimals, MidpointRounding.AwayFromZero);
        if (most > Max)
        {
            most = Math.Round(most - unit, Decimals);
        }

        // A range too narrow to hold one such value keeps its own ends.
        return least <= most ? Math.Clamp(value, least, most) : Math.Clamp(value, Min, Max);
    }

    private void Show()
    {
        Span<char> text = stackalloc char[40];
        if (!Value.TryFormat(text, out int length, _format, CultureInfo.InvariantCulture))
        {
            length = 0;
        }

        if (!Editor.Text.SequenceEqual(text[..length]))
        {
            Editor.SetText(text[..length]);
        }
    }
}
