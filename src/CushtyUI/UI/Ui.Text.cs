using System.Runtime.CompilerServices;

namespace CushtyUI;

// Text into the render's arena: formatted with no string made, paragraphs, and runs styled span by span.
public sealed partial class Ui<TMsg> where TMsg : struct
{
    /// <summary>
    /// Formats an interpolated string into this render's text, as
    /// <c>Text</c>
    /// does, for a call that takes <see cref="ReadOnlySpan{T}"/> of char:
    /// <c>ui.MenuItem(add, ui.Format($"Add “{word}”"))</c>
    /// allocates nothing where <c>$"..."</c> alone makes a string every render. The span holds until the next render,
    /// so a helper can return it: <c>ReadOnlySpan&lt;char&gt; Activity() =&gt; Format($"{shells} shells");</c>
    /// </summary>
    public ReadOnlySpan<char> Format([InterpolatedStringHandlerArgument("")] scoped ref UiTextHandler<TMsg> text)
        => Chars.AsSpan(text.Start, TextEnd(text.Start) - text.Start);

    /// <summary>
    /// Formats an interpolated string straight into the arena: <c>ui.Text($"{count} items")</c> allocates nothing.
    /// </summary>
    private Element<TMsg> TextCore(
        [InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> text, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return NewText(text.Start);
    }

    /// <summary>
    /// <c>Text</c> with numbers and dates formatted for a culture
    /// of the app's own: <c>ui.Text(culture, $"{date:dddd d MMMM}")</c>, where <c>{date.ToString(format, culture)}</c>
    /// in a hole makes a string every render.
    /// </summary>
    private Element<TMsg> TextCore(
        IFormatProvider? provider, [InterpolatedStringHandlerArgument("", "provider")] ref UiTextHandler<TMsg> text,
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return NewText(text.Start);
    }

    /// <summary>
    /// Writes a phrase of the app's (<c>Strings.NewMessages(count)</c>) into this render's text in the language shown,
    /// for a call that takes <see cref="ReadOnlySpan{T}"/> of char, as <see cref="Format(ref UiTextHandler{TMsg})"/>
    /// does for <c>$"..."</c>. The span holds until the next render.
    /// </summary>
    public ReadOnlySpan<char> Format(Phrase phrase)
    {
        int start = CharCount;
        AppendPhrase(phrase);
        return Chars.AsSpan(start, CharCount - start);
    }

    internal void AppendPhrase(scoped in Phrase phrase)
    {
        int written;
        while (!phrase.TryFormat(FreeChars, out written))
        {
            GrowChars();
        }

        CharCount += written;
    }

    internal void AppendPhrase(scoped in Phrase phrase, IFormatProvider? provider)
    {
        int written;
        while (!phrase.TryFormat(FreeChars, out written, provider))
        {
            GrowChars();
        }

        CharCount += written;
    }

    // A hole of $"..." formatted into the arena. AggressiveOptimization: the box-free `is ISpanFormattable` pattern
    // relies on the optimising compiler; tier-0 JIT code would box every value type (24 bytes each). NativeAOT is
    // unaffected.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void AppendValue<T>(T value, string? format, IFormatProvider? provider)
    {
        // An enum is ISpanFormattable but boxed to be formatted through it, 24 B a hole: a named value is written
        // from its type's names, kept once. A combination of flags or a number with no name goes on as before.
        if (typeof(T).IsEnum && format == null && EnumNames<T>.Name(value) is string name)
        {
            AppendChars(name);
            return;
        }

        if (typeof(T) == typeof(double) || typeof(T) == typeof(float))
        {
            double number = typeof(T) == typeof(double) ? (double)(object)value! : (float)(object)value!;
            if (FixedDecimals.TryWrite(number, format, provider, FreeChars, out int digits))
            {
                CharCount += digits;
                return;
            }
        }

        // Value types implementing ISpanFormattable (numbers, dates, ...) format without boxing.
        if (value is ISpanFormattable)
        {
            while (true)
            {
                if (((ISpanFormattable)value).TryFormat(FreeChars, out int written, format, provider))
                {
                    if (value is DateOnly or DateTime or DateTimeOffset or TimeOnly && AppLanguage.KeepsDates)
                    {
                        AppLanguage.DateWritten(FreeChars[..written]);
                    }

                    CharCount += written;
                    return;
                }

                GrowChars();
            }
        }

        AppendChars(value is IFormattable formattable ? formattable.ToString(format, provider) : value?.ToString());
    }

    // A label: $"..." being formatted, from where it starts to where it has reached, until its element takes it; -1
    // when there is none. A call's text formatted before it ends where the label starts: in
    // Button($"Add {word}", AddCommand, label: $"Add {word} to the list") the label's words follow the button's.
    internal int LabelStart = -1;
    internal int LabelEnd = -1;

    // Where a text formatted from start ends: the arena's end, or a label's start that came after it.
    private int TextEnd(int start) => LabelStart >= start && LabelEnd > LabelStart ? LabelStart : CharCount;

    /// <summary>A phrase of the app's in the language shown, <c>Text(Strings.NewMessages(count))</c>: 0 B.</summary>
    private Element<TMsg> TextCore(
        Phrase text, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        int start = CharCount;
        AppendPhrase(text);
        return NewText(start);
    }

    /// <summary><see cref="Format(ref UiTextHandler{TMsg})"/> for a culture of the app's own.</summary>
    public ReadOnlySpan<char> Format(
        IFormatProvider? provider,
        [InterpolatedStringHandlerArgument("", "provider")] scoped ref UiTextHandler<TMsg> text)
        => Chars.AsSpan(text.Start, TextEnd(text.Start) - text.Start);

    /// <summary>
    /// A paragraph of styled runs, open as it's made: describe its text in its <c>using</c> as
    /// <c>Span</c>s.
    /// The spans are shaped, ordered and broken into lines as one text, with their baselines lined up; each is its own
    /// element, so its colour animates and, with <c>OnClick</c>, it is an inline link. Spans start with the paragraph's
    /// font, size and colour.
    /// </summary>
    /// <example>
    /// <code>
    /// using (ui.Paragraph().Wrap())
    /// {
    ///     ui.Span("Read the ");
    ///     ui.Span("release notes").Underline().TextColor(link).OnClick(Msg.OpenNotes);
    ///     ui.Span(" before you ");
    ///     ui.Span("upgrade").Bold();
    /// }
    /// </code>
    /// </example>
    private Element<TMsg> ParagraphCore(
        [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = NewText(CharCount);
        Spans.Of(ref Items[element.Index].Span, ref Items[element.Index].Parts).IsParagraph = true;
        return element;
    }

    /// <summary>
    /// A paragraph of a <see cref="StyledText"/>, its runs drawn with <paramref name="looks"/>: highlighted code, a
    /// log. It isn't opened; its spans are the text's. Given the same text and looks as the last render, it keeps the
    /// spans it has, so a render costs nothing for them however many there are; a new text, a look changed or the
    /// theme changing takes them again.
    /// </summary>
    /// <param name="text">The text and its runs, made when the text or its highlighting changes.</param>
    /// <param name="looks">How each run looks, by its <see cref="StyledRun.Look"/>, read from the theme.</param>
    private Element<TMsg> ParagraphCore(
        StyledText text, ReadOnlySpan<SpanLook> looks, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        Source(callerFile, callerLine, callerMember);
        Element<TMsg> element = NewText(CharCount);
        Spans.Of(ref Items[element.Index].Span, ref Items[element.Index].Parts).IsParagraph = true;
        return element;
    }

    // A styled paragraph's spans start from its settings, including those chained after the call
    // (.Font(FontId.Monospace)), so they're made once the chain is done: when the next element comes, a container
    // closes or the render ends (FlushStyledSpans). Their characters go in now, as the call's own: by the time the
    // spans are made, the next element may have started writing its text. None are made where the paragraph keeps
    // the ones it has.
    private Element<TMsg> StyledSpans(Element<TMsg> paragraph, StyledText text, ReadOnlySpan<SpanLook> looks)
    {
        FlushStyledSpans();
        long version = StyledVersion(text, looks);
        bool kept = ReferenceEquals(Theme, KeptSpansTheme) && KeptSpanVersions.Contains(version);
        Spans.Of(ref Items[paragraph.Index].Span, ref Items[paragraph.Index].Parts).SpansVersion = version;
        Spans.Of(ref Items[paragraph.Index].Span, ref Items[paragraph.Index].Parts).SpansKept = kept;
        if (kept)
        {
            return paragraph;
        }

        if (_pendingLooks.Length < looks.Length)
        {
            _pendingLooks = new SpanLook[Math.Max(looks.Length, _pendingLooks.Length * 2)];
        }

        looks.CopyTo(_pendingLooks);
        _pendingLookCount = looks.Length;
        _pendingText = text;
        _pendingTextStart = CharCount;
        AppendChars(text.Text);
        _pendingParagraph = paragraph.Index;
        return paragraph;
    }

    private int _pendingParagraph = -1;
    private int _pendingTextStart;
    private StyledText? _pendingText;
    private SpanLook[] _pendingLooks = new SpanLook[8];

    // TextColors(): the colours of this pass's fields' runs, each field's a stretch of them.
    internal ColorF[] Inks = new ColorF[16];
    internal int InkCount;

    internal void AddInks(ReadOnlySpan<ColorF> colors)
    {
        if (InkCount + colors.Length > Inks.Length)
        {
            Array.Resize(ref Inks, Math.Max(InkCount + colors.Length, Inks.Length * 2));
        }

        colors.CopyTo(Inks.AsSpan(InkCount));
        InkCount += colors.Length;
    }
    private int _pendingLookCount;

    // Makes the spans of the styled paragraph described last, now its settings are all chained.
    internal void FlushStyledSpans()
    {
        // Asked at every element, and there's hardly ever one: the work is apart so that the question costs no call.
        if (_pendingParagraph >= 0)
        {
            MakeStyledSpans();
        }
    }

    private void MakeStyledSpans()
    {
        int paragraph = _pendingParagraph;
        StyledText text = _pendingText!;
        ReadOnlySpan<SpanLook> looks = _pendingLooks.AsSpan(0, _pendingLookCount);
        int textStart = _pendingTextStart;
        _pendingParagraph = -1;
        _pendingText = null;
        // The line set for the element coming next is its own: the spans take none.
        string? sourceFile = _sourceFile;
        _sourceFile = null;
        Push(paragraph);
        int length = text.Text.Length;
        int at = 0;
        int key = 0;
        foreach (StyledRun run in text.Runs)
        {
            if (run.Start > at)
            {
                SpanOver(textStart + at, run.Start - at, key++);
            }

            Element<TMsg> span = SpanOver(textStart + run.Start, run.Length, key++);
            if ((uint)run.Look < (uint)looks.Length)
            {
                Restyle(span, looks[run.Look]);
            }

            at = run.Start + run.Length;
        }

        if (at < length)
        {
            SpanOver(textStart + at, length - at, key);
        }

        Pop();
        _sourceFile = sourceFile;
    }

    // A span of characters already in the arena.
    private Element<TMsg> SpanOver(int start, int length, int key)
    {
        Element<TMsg> span = NewSpan(start).Id(key);
        Items[span.Index].TextLength = length;
        return span;
    }

    private static void Restyle(Element<TMsg> span, SpanLook look)
    {
        if (look.TextColor is { } color)
        {
            span.TextColor(color);
        }

        if (look.Bold)
        {
            span.Bold();
        }

        if (look.Italic)
        {
            span.Italic();
        }

        if (look.Underline)
        {
            span.Underline();
        }

        if (look.Strikethrough)
        {
            span.Strikethrough();
        }
    }

    // The text and its looks as one number, never 0: the same text with the same looks is the same spans.
    private static long StyledVersion(StyledText text, ReadOnlySpan<SpanLook> looks)
    {
        const ulong Prime = 1099511628211;
        ulong hash = (14695981039346656037 ^ (ulong)text.Id) * Prime;
        foreach (SpanLook look in looks)
        {
            ColorF color = look.TextColor ?? default;
            uint flags = (look.TextColor.HasValue ? 1u : 0)
                | (look.Bold ? 2u : 0)
                | (look.Italic ? 4u : 0)
                | (look.Underline ? 8u : 0)
                | (look.Strikethrough ? 16u : 0);
            hash = (hash ^ BitConverter.SingleToUInt32Bits(color.R)) * Prime;
            hash = (hash ^ BitConverter.SingleToUInt32Bits(color.G)) * Prime;
            hash = (hash ^ BitConverter.SingleToUInt32Bits(color.B)) * Prime;
            hash = (hash ^ BitConverter.SingleToUInt32Bits(color.A)) * Prime;
            hash = (hash ^ flags) * Prime;
        }

        return hash == 0 ? 1 : (long)hash;
    }

    /// <summary>A styled run of the enclosing <see cref="Paragraph"/>.</summary>
    private Element<TMsg> SpanCore(
        string text, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return Span(text.AsSpan());
    }

    /// <summary>A styled run of the enclosing <see cref="Paragraph"/>.</summary>
    private Element<TMsg> SpanCore(
        ReadOnlySpan<char> text, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        int start = CharCount;
        AppendChars(text);
        return NewSpan(start);
    }

    /// <summary>A phrase of the app's in the language shown, straight into the paragraph's text.</summary>
    private Element<TMsg> SpanCore(
        Phrase text, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0,
        [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        int start = CharCount;
        AppendPhrase(text);
        return NewSpan(start);
    }

    /// <summary>Formats an interpolated string straight into the paragraph's text.</summary>
    private Element<TMsg> SpanCore(
        [InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> text, [CallerFilePath] string callerFile = "",
        [CallerLineNumber] int callerLine = 0, [CallerMemberName] string callerMember = "")
    {
        Source(callerFile, callerLine, callerMember);
        return NewSpan(text.Start);
    }

    private Element<TMsg> NewSpan(int start)
    {
        int parent = _stack[_depth - 1];
        if (!Spans[Items[parent].Span].IsParagraph)
        {
            throw new InvalidOperationException("Span() is only allowed directly inside a Paragraph().");
        }

        var element = new Element<TMsg>(this, AddChild());
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        ref ElementDesc<TMsg> parentDesc = ref Items[parent];
        desc.HasText = true;
        Spans.Of(ref desc.Span, ref desc.Parts).IsSpan = true;
        desc.TextStart = start;
        desc.TextLength = TextEnd(start) - start;
        desc.Text = parentDesc.Text;
        desc.Decoration = parentDesc.Decoration;
        desc.Paint.TextColor = parentDesc.Paint.TextColor;
        return element;
    }

    // Which way a text runs that doesn't say: the theme's, right to left where the language shown is written so.
    private CushtyUI.Text.TextDirection TextDirectionNow =>
        Theme.TextDirection == CushtyUI.Text.TextDirection.LeftToRight && AppLanguage.IsRightToLeft
            ? CushtyUI.Text.TextDirection.RightToLeft
            : Theme.TextDirection;

    private Element<TMsg> NewText(int start)
    {
        var element = new Element<TMsg>(this, AddChild());
        ref ElementDesc<TMsg> desc = ref Items[element.Index];
        desc.HasText = true;
        desc.TextStart = start;
        desc.TextLength = TextEnd(start) - start;
        desc.Text.Size = Theme.FontSize * TextScale;
        if (!desc.DirectionSet && desc.Text.Direction == CushtyUI.Text.TextDirection.Auto)
        {
            desc.Text.Direction = TextDirectionNow;
        }

        desc.Paint.TextColor = Theme.Text;
        return element;
    }

    internal Span<char> FreeChars => Chars.AsSpan(CharCount);

    internal void EnsureChars(int extra)
    {
        if (CharCount + extra <= Chars.Length)
        {
            return;
        }

        int size = Chars.Length * 2;
        while (size < CharCount + extra)
        {
            size *= 2;
        }

        Array.Resize(ref Chars, size);
    }

    internal void GrowChars() => EnsureChars(Chars.Length);

    internal void AppendChars(ReadOnlySpan<char> text)
    {
        EnsureChars(text.Length);
        text.CopyTo(Chars.AsSpan(CharCount));
        CharCount += text.Length;
    }
}
