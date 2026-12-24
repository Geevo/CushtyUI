using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CushtyUI;

/// <summary>
/// A sentence of the app's with values in it, in the language the app shows: what a key of <c>Strings/en.txt</c> with
/// holes gives, <c>Strings.RemoveNote(name)</c>. Pass it where a text goes, <c>Text(Strings.NewMessages(count))</c>,
/// and it is written into the render's own text with nothing allocated, as <c>Text($"...")</c> is. A ref struct, so it
/// lives for the call it is made for; <see cref="ToString"/> makes a string of it to keep (a toast's message).
/// </summary>
public readonly ref struct Phrase
{
    /// <summary>The most holes a key takes.</summary>
    public const int MaxHoles = 4;

    private readonly StringBook _book;
    private readonly int _key;
    private readonly int _count;
    private readonly PhraseArg _first;
    private readonly PhraseArg _second;
    private readonly PhraseArg _third;
    private readonly PhraseArg _fourth;

    /// <summary>A key with one hole (written by the generator).</summary>
    public Phrase(StringBook book, int key, PhraseArg first)
    {
        _book = book;
        _key = key;
        _count = 1;
        _first = first;
    }

    /// <summary>A key with two holes (written by the generator).</summary>
    public Phrase(StringBook book, int key, PhraseArg first, PhraseArg second)
        : this(book, key, first)
    {
        _count = 2;
        _second = second;
    }

    /// <summary>A key with three holes (written by the generator).</summary>
    public Phrase(StringBook book, int key, PhraseArg first, PhraseArg second, PhraseArg third)
        : this(book, key, first, second)
    {
        _count = 3;
        _third = third;
    }

    /// <summary>A key with four holes (written by the generator).</summary>
    public Phrase(StringBook book, int key, PhraseArg first, PhraseArg second, PhraseArg third, PhraseArg fourth)
        : this(book, key, first, second, third)
    {
        _count = 4;
        _fourth = fourth;
    }

    private PhraseArg Hole(int index) => index switch
    {
        0 => _first,
        1 => _second,
        2 => _third,
        _ => _fourth,
    };

    /// <summary>
    /// Writes the phrase in the app's language into <paramref name="destination"/>: false, with nothing promised of
    /// what it holds, when it doesn't fit.
    /// </summary>
    public bool TryFormat(Span<char> destination, out int written, IFormatProvider? provider = null)
    {
        written = 0;
        if (_book == null)
        {
            return true;
        }

        int picks = _book.PluralHole(_key);
        PluralNumber count = picks >= 0 && picks < _count ? Hole(picks).Count : default;
        int choice = picks >= 0 && picks < _count ? Hole(picks).Choice : -1;
        ReadOnlySpan<char> template = _book.Template(_key, count, choice);

        // Its numbers and dates as they're written among words in its language (AppLanguage.CultureFor).
        provider ??= _book.Culture;
        int at = 0;
        while (at < template.Length)
        {
            char letter = template[at];
            int close = letter == '{' ? template[at..].IndexOf('}') : -1;
            if (close > 0 && template[at + 1] != '{')
            {
                ReadOnlySpan<char> hole = template[(at + 1)..(at + close)];
                int colon = hole.IndexOf(':');
                ReadOnlySpan<char> format = colon < 0 ? default : hole[(colon + 1)..];
                int index = hole[0] - '0';
                // A hole past the values given (a translation the generator didn't check) is left out.
                if (index < _count)
                {
                    if (!Hole(index).TryFormat(destination[written..], out int holeLength, format, provider))
                    {
                        return false;
                    }

                    written += holeLength;
                }

                at += close + 1;
                continue;
            }

            // "{{" and "}}" are a brace written as itself.
            bool doubled = (letter == '{' || letter == '}') && at + 1 < template.Length && template[at + 1] == letter;
            if (written >= destination.Length)
            {
                return false;
            }

            destination[written++] = letter;
            at += doubled ? 2 : 1;
        }

        return true;
    }

    /// <summary>The phrase in the app's language as a string, made now: for a value kept past the render.</summary>
    public override string ToString()
    {
        Span<char> room = stackalloc char[256];
        if (TryFormat(room, out int written))
        {
            return new string(room[..written]);
        }

        char[] grown = new char[4096];
        while (!TryFormat(grown, out written))
        {
            grown = new char[grown.Length * 2];
        }

        return new string(grown, 0, written);
    }
}

/// <summary>
/// A value in a <see cref="Phrase"/>'s hole, kept as its own type (a number, a date, a text) and formatted as the
/// phrase is written, never boxed. Each type's conversion brings its own formatting, so an app links in only the
/// formatting of the types its keys take.
/// </summary>
public readonly unsafe ref struct PhraseArg
{
    private readonly ReadOnlySpan<char> _text;
    private readonly PhraseValue _value;
    private readonly delegate*<in PhraseValue, Span<char>, out int, ReadOnlySpan<char>, IFormatProvider?, bool> _format;

    private PhraseArg(
        PhraseValue value,
        delegate*<in PhraseValue, Span<char>, out int, ReadOnlySpan<char>, IFormatProvider?, bool> format,
        PluralNumber count)
    {
        _value = value;
        _format = format;
        Count = count;
    }

    private PhraseArg(ReadOnlySpan<char> text) => _text = text;

    private PhraseArg(ReadOnlySpan<char> text, int choice)
    {
        _text = text;
        Choice = choice;
    }

    // An enum's member, by its place among the enum's names: the line of a select key it picks; -1 for none.
    internal int Choice { get; } = -1;

    /// <summary>
    /// An enum hole's value (written by the generator): the member's place among the enum's names, and its name,
    /// written where the hole is.
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static PhraseArg Choose(int member, string name) => new(name.AsSpan(), member);

    // The number a plural form is chosen by: its whole part and the fraction digits it has (CLDR's i, v and f).
    internal PluralNumber Count { get; }

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(string? text) => new(text.AsSpan());

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(ReadOnlySpan<char> text) => new(text);

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(int value) =>
        new(new PhraseValue { Integer = value }, &FormatInt32, new PluralNumber(value));

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(long value) =>
        new(new PhraseValue { Integer = value }, &FormatInt64, new PluralNumber(value));

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(uint value) =>
        new(new PhraseValue { Integer = value }, &FormatInt64, new PluralNumber(value));

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(ulong value) =>
        new(new PhraseValue { Unsigned = value }, &FormatUInt64,
            new PluralNumber(value > long.MaxValue ? long.MaxValue : (long)value));

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(float value) =>
        new(new PhraseValue { Single = value }, &FormatSingle, PluralNumber.Of(value));

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(double value) =>
        new(new PhraseValue { Real = value }, &FormatDouble, PluralNumber.Of(value));

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(decimal value) =>
        new(new PhraseValue { Decimal = value }, &FormatDecimal, new PluralNumber(value));

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(DateTime value) =>
        new(new PhraseValue { DateTime = value }, &FormatDateTime, default);

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(DateTimeOffset value) =>
        new(new PhraseValue { DateTime = value.DateTime, Offset = value.Offset }, &FormatDateTimeOffset, default);

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(DateOnly value) =>
        new(new PhraseValue { DateTime = value.ToDateTime(TimeOnly.MinValue) }, &FormatDateOnly, default);

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(TimeOnly value) =>
        new(new PhraseValue { Span = value.ToTimeSpan() }, &FormatTimeOnly, default);

    /// <summary>A value for a phrase's hole, written as the app's language writes it.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static implicit operator PhraseArg(TimeSpan value) =>
        new(new PhraseValue { Span = value }, &FormatTimeSpan, default);

    internal bool TryFormat(Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        if (_format == null)
        {
            written = _text.Length;
            return _text.TryCopyTo(into);
        }

        return _format(in _value, into, out written, format, provider ?? CultureInfo.InvariantCulture);
    }

    private static bool FormatInt32(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        ((int)value.Integer).TryFormat(into, out written, format, provider);

    private static bool FormatInt64(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        value.Integer.TryFormat(into, out written, format, provider);

    private static bool FormatUInt64(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        value.Unsigned.TryFormat(into, out written, format, provider);

    private static bool FormatSingle(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        value.Single.TryFormat(into, out written, format, provider);

    private static bool FormatDouble(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        value.Real.TryFormat(into, out written, format, provider);

    private static bool FormatDecimal(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        value.Decimal.TryFormat(into, out written, format, provider);

    private static bool FormatDateTime(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        value.DateTime.TryFormat(into, out written, format, provider);

    private static bool FormatDateTimeOffset(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        new DateTimeOffset(value.DateTime, value.Offset).TryFormat(into, out written, format, provider);

    private static bool FormatDateOnly(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        DateOnly.FromDateTime(value.DateTime).TryFormat(into, out written, format, provider);

    private static bool FormatTimeOnly(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        TimeOnly.FromTimeSpan(value.Span).TryFormat(into, out written, format, provider);

    private static bool FormatTimeSpan(
        in PhraseValue value, Span<char> into, out int written, ReadOnlySpan<char> format, IFormatProvider? provider) =>
        value.Span.TryFormat(into, out written, format, provider);
}

// A hole's value, whichever type it is, in the room of the largest (a decimal).
[StructLayout(LayoutKind.Explicit)]
internal struct PhraseValue
{
    [FieldOffset(0)]
    public long Integer;

    [FieldOffset(0)]
    public ulong Unsigned;

    [FieldOffset(0)]
    public float Single;

    [FieldOffset(0)]
    public double Real;

    [FieldOffset(0)]
    public decimal Decimal;

    [FieldOffset(0)]
    public DateTime DateTime;

    [FieldOffset(0)]
    public TimeSpan Span;

    [FieldOffset(8)]
    public TimeSpan Offset;
}
