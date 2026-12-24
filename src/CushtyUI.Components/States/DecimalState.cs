using System.Globalization;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// App-owned state of a <c>DecimalField</c>: keep one instance per field and pass it on every render.
/// <see cref="Value"/> is a <see cref="decimal"/>, exact to its last place, and follows the typing: each amount
/// typed that the field takes is the value at once and delivers the field's message, so a total beside it keeps up.
/// The amount is written as the app's language writes one, thousands parted (<c>1,234.50</c>, in German
/// <c>1.234,50</c>), once Enter is pressed or the focus leaves; the marks step aside while it's typed in.
/// </summary>
public sealed class DecimalState : StepperState, IValueSource
{
    private const decimal Largest = 1_000_000_000_000_000_000m; // room to step from either end
    private const int LongestTyped = 48;

    // What CurrencyPositivePattern says of a sign: 0 "$n", 1 "n$", 2 "$ n", 3 "n $".
    private const int SignAfter = 1;
    private const int SignAfterApart = 3;

    private readonly decimal _least;
    private readonly decimal _most;
    private readonly string _format;
    private CultureInfo _shownIn = CultureInfo.InvariantCulture;
    private decimal _settled; // what an amount that can't be read goes back to
    private bool _parted; // the thousands' marks in the text are the field's own

    /// <summary>A decimal field with a starting amount and the least and most it takes.</summary>
    /// <param name="value">The starting amount (clamped and rounded).</param>
    /// <param name="min">The least amount; below 0 for one that may be owed.</param>
    /// <param name="max">The greatest amount.</param>
    /// <param name="step">What Up, Down and the steppers add or take away (Page Up and Page Down: ten of them).</param>
    /// <param name="decimals">Digits after the point that it keeps and shows: 0 for yen.</param>
    /// <param name="currency">
    /// The sign shown in the field, <c>"£"</c>, on the side the app's language puts one; null for none.
    /// </param>
    public DecimalState(
        decimal value = 0,
        decimal min = 0,
        decimal max = 999_999_999.99m,
        decimal step = 1,
        int decimals = 2,
        string? currency = null)
        : base(new TextEditor(LongestTyped) { Filter = TextFilter.Number, MaxLength = LongestTyped })
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, min);
        ArgumentOutOfRangeException.ThrowIfLessThan(min, -Largest);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(max, Largest);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(step);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(step, Largest);
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 10);
        Min = min;
        Max = max;
        Step = step;
        Decimals = decimals;
        Currency = currency;
        _format = "N" + decimals.ToString(CultureInfo.InvariantCulture);
        (_least, _most) = EndsShown(min, max, decimals);
        Value = _settled = Fit(value);
        Show();
    }

    /// <summary>The least it can be.</summary>
    public decimal Min { get; }

    /// <summary>The most it can be.</summary>
    public decimal Max { get; }

    /// <summary>How far Up, Down and the steppers move it.</summary>
    public decimal Step { get; }

    /// <summary>How many decimal places it shows and keeps.</summary>
    public int Decimals { get; }

    /// <summary>The sign shown in the field, or null.</summary>
    public string? Currency { get; }

    /// <summary>
    /// The amount: within [Min, Max], rounded to <see cref="Decimals"/>. While something is typed that isn't an amount
    /// the field takes, it's the last one that was.
    /// </summary>
    public decimal Value { get; private set; }

    /// <summary>Sets the amount (clamped and rounded) and shows it; true if it changed.</summary>
    public bool Set(decimal value)
    {
        decimal fitted = Fit(value);
        bool changed = fitted != Value;
        Value = _settled = fitted;
        Show();
        return changed;
    }

    /// <summary>
    /// Adds <paramref name="steps"/> steps to what is typed (or to the value, if that isn't an amount).
    /// </summary>
    public override bool StepBy(int steps) => Set(StepFrom(StepStart(), steps));

    /// <summary>Whether stepping would change the amount being edited, accounting for rounding and limits.</summary>
    public override bool CanStep(int steps)
    {
        decimal from = StepStart();
        return Fit(StepFrom(from, steps)) != from;
    }

    /// <summary>
    /// Reads the text: an amount becomes the value (clamped and rounded); anything else puts back the one the field had
    /// before the typing.
    /// </summary>
    public override bool Commit() => Set(TryRead(out decimal typed) ? typed : _settled);

    double IValueSource.Value => (double)Value;

    double IValueSource.Minimum => (double)Min;

    double IValueSource.Maximum => (double)Max;

    double IValueSource.Step => (double)Step;

    string? IValueSource.ValueText
    {
        get
        {
            string amount = Value.ToString(_format, AppLanguage.Culture);
            string apart = SignIsApart ? "\u00a0" : "";
            return (Currency, SignIsAfter) switch
            {
                (null, _) => amount,
                (_, true) => amount + apart + Currency,
                _ => Currency + apart + amount,
            };
        }
    }

    internal static bool SignIsAfter =>
        AppLanguage.Culture.NumberFormat.CurrencyPositivePattern is SignAfter or SignAfterApart;

    private static bool SignIsApart => AppLanguage.Culture.NumberFormat.CurrencyPositivePattern > SignAfter;

    private protected override bool StepPage(int direction) => StepBy(direction * 10);

    /// <inheritdoc/>
    protected override bool OnSetValue(double value)
    {
        if (double.IsNaN(value))
        {
            return false;
        }

        Tell(Set((decimal)Math.Clamp(value, (double)-Largest, (double)Largest)));
        return true;
    }

    // An edit is to the amount with no marks in it: with them, a digit put into 1,234 would leave 1,2934.
    /// <inheritdoc/>
    protected override bool OnTyping(ReadOnlySpan<char> text)
    {
        TakeMarksOut();
        return base.OnTyping(text);
    }

    /// <inheritdoc/>
    protected override bool OnKey(int key, KeyModifiers modifiers)
    {
        if (key is Keys.Backspace or Keys.Delete)
        {
            TakeMarksOut();
        }

        return base.OnKey(key, modifiers);
    }

    /// <inheritdoc/>
    protected override void OnEdited()
    {
        TakeMarksOut(); // cut from a menu, say
        bool changed = false;
        if (TryRead(out decimal typed) && typed >= Min && typed <= Max)
        {
            decimal fitted = Fit(typed);
            changed = fitted != Value;
            Value = fitted;
        }

        Tell(changed);
    }

    // The text again when the language changed, unless it's being typed.
    internal void FollowLanguage()
    {
        if (!Focused && !ReferenceEquals(_shownIn, AppLanguage.Culture))
        {
            Show();
        }
    }

    private decimal StepStart() => TryRead(out decimal typed) ? typed : Value;

    private decimal StepFrom(decimal from, int steps) => Math.Clamp(from, Min, Max) + (steps * Step);

    private bool TryRead(out decimal value) => NumberText.TryRead(Editor.Text, AppLanguage.Culture, out value);

    private decimal Fit(decimal value) =>
        Math.Clamp(Math.Round(value, Decimals, MidpointRounding.AwayFromZero), _least, _most);

    // The least and the most of the amounts with that many places, which the field can show; a range too narrow to
    // hold one keeps its own ends.
    private static (decimal Least, decimal Most) EndsShown(decimal min, decimal max, int decimals)
    {
        decimal least = Math.Round(min, decimals, MidpointRounding.ToPositiveInfinity);
        decimal most = Math.Round(max, decimals, MidpointRounding.ToNegativeInfinity);
        return least <= most ? (least, most) : (min, max);
    }

    // The caret and the selection stay between the same digits.
    private void TakeMarksOut()
    {
        if (!_parted)
        {
            return;
        }

        _parted = false;
        ReadOnlySpan<char> text = Editor.Text;
        ReadOnlySpan<char> mark = _shownIn.NumberFormat.NumberGroupSeparator;
        Span<char> plain = stackalloc char[text.Length];
        int length = 0;
        int anchor = Editor.Anchor;
        int caret = Editor.Caret;
        for (int i = 0; i < text.Length; i++)
        {
            if (!mark.Contains(text[i]))
            {
                plain[length++] = text[i];
                continue;
            }

            anchor -= i < Editor.Anchor ? 1 : 0;
            caret -= i < Editor.Caret ? 1 : 0;
        }

        if (length == text.Length)
        {
            return;
        }

        Editor.SetText(plain[..length]);
        Editor.Select(anchor, caret);
        Redraw();
    }

    private void Show()
    {
        _shownIn = AppLanguage.Culture;
        Span<char> text = stackalloc char[64];
        if (!Value.TryFormat(text, out int length, _format, _shownIn))
        {
            length = 0;
        }

        _parted = true;
        if (!Editor.Text.SequenceEqual(text[..length]))
        {
            Editor.SetText(text[..length]);
        }
    }
}
