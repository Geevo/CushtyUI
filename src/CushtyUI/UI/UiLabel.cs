using System.ComponentModel;
using System.Runtime.CompilerServices;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// An element's accessible name given in its call: a string the app keeps, <c>label: "Close"</c>, or one with values
/// in it formatted into the render's text as <c>Text($"...")</c> is, <c>label: $"Remove {name}"</c>, which allocates
/// nothing. A sentence of the app's in the language shown is one too, <c>label: Strings.RemoveNote(name)</c>. The same
/// as chaining <see cref="Element{TMsg}.Label(string)"/> after the call.
/// </summary>
[InterpolatedStringHandler]
public readonly ref struct UiLabel<TMsg> where TMsg : struct
{
    // The Ui it is formatted into from _start, the string given, or where a phrase is from _start; null for none.
    // One field, so a call given no label passes 16 bytes of zeros.
    private readonly object? _source;
    private readonly int _start;

    /// <summary>Called by the compiler for a <c>$"..."</c> given as a label.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public UiLabel(int literalLength, int formattedCount, Ui<TMsg> ui)
    {
        _source = ui;
        _start = ui.CharCount;
        ui.EnsureChars(literalLength + (formattedCount * 8));
        ui.LabelStart = _start;
        ui.LabelEnd = _start;
    }

    /// <summary>Called by the compiler for a <c>$"..."</c> given as a label.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public UiLabel(int literalLength, int formattedCount, IUiHost<TMsg> host)
        : this(literalLength, formattedCount, host.CurrentUi)
    {
    }

    private UiLabel(string? text) => _source = text;

    private UiLabel(PhraseLabels phrases, int start)
    {
        _source = phrases;
        _start = start;
    }

    /// <summary>A label the app keeps: a literal, a field, or null for none.</summary>
    public static implicit operator UiLabel<TMsg>(string? text) => new(text);

    /// <summary>A sentence of the app's with values in it, <c>label: Strings.RemoveNote(name)</c>.</summary>
    public static implicit operator UiLabel<TMsg>(Phrase phrase)
    {
        PhraseLabels phrases = PhraseLabels.Current;
        return new UiLabel<TMsg>(phrases, phrases.Write(phrase));
    }

    /// <summary>Whether a label was given: false for <c>default</c> and null.</summary>
    public bool HasValue => _source != null;

    private Ui<TMsg> Target => Unsafe.As<Ui<TMsg>>(_source!);

    /// <summary>Called by the compiler for the words between holes.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendLiteral(string value)
    {
        Continue();
        Target.AppendChars(value);
        Reached();
    }

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(string? value)
    {
        Continue();
        Target.AppendChars(value);
        Reached();
    }

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(ReadOnlySpan<char> value)
    {
        Continue();
        Target.AppendChars(value);
        Reached();
    }

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted(Phrase value)
    {
        Continue();
        Target.AppendPhrase(value, AppLanguage.Culture);
        Reached();
    }

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted<T>(T value)
    {
        Continue();
        Target.AppendValue(value, null, AppLanguage.Culture);
        Reached();
    }

    /// <summary>Called by the compiler for a hole.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void AppendFormatted<T>(T value, string? format)
    {
        Continue();
        Target.AppendValue(value, format, AppLanguage.Culture);
        Reached();
    }

    /// <summary>Names <paramref name="element"/> with this label; nothing when none was given.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void ApplyTo(Element<TMsg> element)
    {
        if (_source is Ui<TMsg> ui)
        {
            int end = ui.LabelStart == _start ? ui.LabelEnd : ui.CharCount;
            ui.LabelStart = -1;
            ui.LabelEnd = -1;
            element.LabelAt(_start, end - _start);
        }
        else if (_source is string text)
        {
            element.Label(text);
        }
        else if (_source is PhraseLabels phrases)
        {
            element.Label(phrases.Read(_start));
        }
    }

    // Back to where the label's words reach: a hole that formats a text of its own leaves it in the arena after them.
    private void Continue() => Target.CharCount = Target.LabelEnd;

    // The label's words reach the arena's end: a text formatted before it in the same call ends where it starts.
    private void Reached() => Target.LabelEnd = Target.CharCount;
}
