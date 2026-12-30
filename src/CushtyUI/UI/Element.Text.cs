using CushtyUI.Text;

namespace CushtyUI;

// How an element's text is set: its font, size, weight, colour, spacing, alignment, wrapping and decoration,
// and whether it can be selected.
public readonly partial struct Element<TMsg> where TMsg : struct
{
    /// <summary>Sets underline or strikethrough text decoration on a text or span element.</summary>
    public Element<TMsg> Decoration(TextDecoration decoration)
    {
        Desc.Decoration = decoration;
        return this;
    }

    /// <summary>The text's size in logical px, times the OS's text size (<see cref="Ui{TMsg}.TextScale"/>).</summary>
    public Element<TMsg> FontSize(float size)
    {
        TextDesc.Text.Size = size * _ui.TextScale;
        return this;
    }

    /// <summary>
    /// The font its text is in; on a container, that of the text in it that names no other (<c>.Bold()</c> there keeps
    /// the family).
    /// </summary>
    public Element<TMsg> Font(FontId font)
    {
        TextDesc.Text.Font = font;
        return this;
    }

    /// <summary>
    /// The font its text is in, by the name of a family installed on the system (<c>"Georgia"</c>) or by a file of the
    /// app's own (<c>"Fonts/Lora.ttf"</c>), whatever the app's font is; on a container, that of the text in it that
    /// names no other. Bold and italic text takes the family's own faces, a file's from those beside it
    /// (<c>Lora-Bold.ttf</c>). A font that isn't there, or null, leaves the text as it is: only fonts the app ships are
    /// sure to be on every machine.
    /// </summary>
    public Element<TMsg> Font(string? font)
    {
        if (!string.IsNullOrEmpty(font) && _ui.Shaper?.FindFont(font) is { } found)
        {
            ref ElementDesc<TMsg> desc = ref TextDesc;
            desc.Text.Font = found.WithStyleOf(desc.Text.Font);
        }

        return this;
    }

    // Where a text setting goes: the element, or the label of an icon button, a row with no text of its own.
    private ref ElementDesc<TMsg> TextDesc
    {
        get
        {
            int to = _ui.Scopes[Desc.Scope].TextTo;
            return ref to != 0 ? ref _ui.Items[to - 1] : ref Desc;
        }
    }

    /// <summary>Bold text; <c>Bold(false)</c> leaves it as it is, for text that is bold only sometimes.</summary>
    public Element<TMsg> Bold(bool on = true)
    {
        if (on)
        {
            ref ElementDesc<TMsg> desc = ref TextDesc;
            desc.Text.Font = desc.Text.Font.WithBold();
        }

        return this;
    }

    /// <summary>The italic face of the element's font (bold italic if it is bold).</summary>
    public Element<TMsg> Italic()
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        desc.Text.Font = desc.Text.Font.WithItalic();
        return this;
    }

    /// <summary>Underlines a <c>ui.Span</c>'s text, in its colour, at the font's underline position and thickness. Only
    /// spans draw it so far: on a <c>ui.Text</c> it does nothing yet, so put the words in a <c>ui.Paragraph</c> with a
    /// <c>ui.Span</c>.</summary>
    public Element<TMsg> Underline(bool on = true)
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        desc.Decoration = on ? desc.Decoration | TextDecoration.Underline : desc.Decoration & ~TextDecoration.Underline;
        return this;
    }

    /// <summary>Strikes the text through, in its colour, at the font's strikeout position and thickness.</summary>
    public Element<TMsg> Strikethrough(bool on = true)
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        desc.Decoration = on
            ? desc.Decoration | TextDecoration.Strikethrough
            : desc.Decoration & ~TextDecoration.Strikethrough;
        return this;
    }

    /// <summary>
    /// A span set as a superscript, as HTML's <c>sup</c>: three quarters of its size, lifted a third of it off the
    /// line, as a footnote's number or a power sits. The line makes room for it.
    /// </summary>
    public Element<TMsg> Superscript()
    {
        SpanPart.Script = 1;
        return this;
    }

    /// <summary>
    /// A span set as a subscript, as HTML's <c>sub</c>: three quarters of its size, lowered a fifth of it, as the 2
    /// in H₂O sits. The line makes room for it.
    /// </summary>
    public Element<TMsg> Subscript()
    {
        SpanPart.Script = -1;
        return this;
    }

    /// <summary>
    /// Makes the text inside this element selectable: drag, double-click a word, triple-click a paragraph, Shift+click
    /// and Shift+arrows; Ctrl+A selects all of it and Ctrl+C copies. One selection can run across its labels and
    /// paragraphs. <see cref="OnSelectAll"/> and <see cref="OnCopy"/> give those two keys to the app instead.
    /// </summary>
    public Element<TMsg> Selectable(bool on = true)
    {
        Desc.Selectable = on;
        return this;
    }

    /// <summary>
    /// Makes this paragraph one text with the paragraph straight before it. For a long log or code of the app's own
    /// that keeps growing, drawn as several paragraphs so that only the last is laid out again: a triple click selects
    /// the whole text, it's copied as one paragraph and a screen reader reads it as one. Markdown does this for its
    /// own code blocks, and paragraphs that are texts of their own don't take it. Leave the line break between two
    /// pieces out of both. Put <see cref="Selectable"/> on what holds them, and a label on the first. It does nothing
    /// where the element before it isn't a paragraph, or where either takes clicks or keys or has a role of its own.
    /// </summary>
    /// <example>
    /// <code>
    /// using (ui.Column().Selectable())
    /// {
    ///     ui.Paragraph(firstLines, looks, id: 0);
    ///     ui.Paragraph(moreLines, looks, id: 1).ContinuesText();
    /// }
    /// </code>
    /// </example>
    public Element<TMsg> ContinuesText(bool on = true)
    {
        SpanPart.ContinuesText = on;
        return this;
    }

    /// <summary>
    /// Sends <paramref name="message"/> for Ctrl+A (Cmd+A) in this <see cref="Selectable"/> element's text, in place
    /// of selecting all the text it shows: for a document that shows only the part on screen (a virtual list of
    /// lines), whose all is more than the tree has. The selection is left as it was.
    /// </summary>
    public Element<TMsg> OnSelectAll(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.SelectAll = message;
        handlers.HasSelectAll = true;
        return this;
    }

    /// <summary>
    /// Sends <paramref name="message"/> for Ctrl+C (Cmd+C) in this <see cref="Selectable"/> element's text, in place
    /// of copying the selection, whether or not any of its text is selected: the app copies what it holds selected,
    /// which may be more than is on screen. <c>ElementTree.GetSelectedText</c> has the part the tree selected.
    /// </summary>
    public Element<TMsg> OnCopy(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.Copy = message;
        handlers.HasCopy = true;
        return this;
    }

    /// <summary>
    /// A box around a text field and what goes with it (a search icon, a hint, a clear button): when the field directly
    /// inside it has focus, the box draws the focus ring instead of the field. Give the field no border of its own.
    /// </summary>
    public Element<TMsg> RingsFocus(bool on = true)
    {
        FocusPart.RingsFocus = on;
        return this;
    }

    /// <summary>
    /// Shows the focus ring of the list's row it is in (<see cref="RowsState"/>) in the row's place, as the cell chosen
    /// in a table does.
    /// </summary>
    public Element<TMsg> RingsForParent(bool on = true)
    {
        FocusPart.RingsForParent = on;
        return this;
    }

    /// <summary>
    /// With false, the element draws no focus ring when it has the focus, as CSS's <c>outline-none</c>: a text field
    /// set in a larger box, a chat app's message box, whose caret already shows where typing goes. Keep the ring on
    /// anything without a caret, or a keyboard user can't tell where the focus is.
    /// </summary>
    public Element<TMsg> FocusRing(bool shown = true)
    {
        FocusPart.NoFocusRing = !shown;
        return this;
    }

    /// <summary>
    /// The colour of its text; on a control, of its label and its icon. A container's isn't passed on to the text in
    /// it: that is set on each. Take it from the theme: <c>Colors.TextMuted</c>.
    /// </summary>
    public Element<TMsg> TextColor(ColorF color)
    {
        Desc.Paint.TextColor = color;
        if (_ui.Scopes[Desc.Scope].TextTo != 0)
        {
            _ui.Items[_ui.Scopes[Desc.Scope].TextTo - 1].Paint.TextColor = color;
        }

        if (_ui.Scopes[Desc.Scope].IconTo != 0)
        {
            _ui.Items[_ui.Scopes[Desc.Scope].IconTo - 1].Paint.TextColor = color;
        }

        // A checkbox, radio button or switch is a row of its mark and its label: the colour is the label's. Set as the
        // control is made, its label, when it has one, is the last of its four elements.
        Role role = _ui.Semantics[Desc.Semantics].Role;
        bool toggle = role is CushtyUI.Role.Checkbox or CushtyUI.Role.RadioButton or CushtyUI.Role.Switch;
        if (toggle && _ui.Count == Index + 4)
        {
            _ui.Items[Index + 3].Paint.TextColor = color;
        }

        return this;
    }

    /// <summary>Which side its lines of text sit at.</summary>
    public Element<TMsg> TextAlign(TextAlign align)
    {
        TextDesc.Text.Align = align;
        return this;
    }

    /// <summary>
    /// Text wraps at spaces to the element's width or max width. On a row or column, which has no text of its own, its
    /// items wrap onto more lines, as <see cref="WrapItems"/>: <c>ui.Row().Gap(8).Wrap()</c> is a row of chips that
    /// wraps. A multiline text field wraps by default; <c>Wrap(false)</c> scrolls its long lines across instead, its
    /// width not widened by them, the caret kept in view and line numbers kept at its left.
    /// </summary>
    public Element<TMsg> Wrap(bool wrap = true)
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        if (_ui.Fields[desc.Field].Editor is { Multiline: true })
        {
            desc.Text.Wrap = wrap;
            desc.Layout.Scroll = wrap ? ScrollMode.Vertical : ScrollMode.Both;
            if (!wrap)
            {
                desc.Layout.MinWidth = 0;
                desc.Layout.MinWidthGiven = true;
            }
        }
        else if (desc.HasText || _ui.Spans[desc.Span].IsParagraph)
        {
            desc.Text.Wrap = wrap;
        }
        else
        {
            desc.Layout.Wrap = wrap;
        }

        return this;
    }

    /// <summary>Truncates lines that don't fit the arranged width with "…".</summary>
    public Element<TMsg> Ellipsis(bool ellipsis = true)
    {
        TextDesc.Text.Ellipsis = ellipsis;
        return this;
    }

    /// <summary>
    /// Truncates lines that don't fit with "…" at <paramref name="at"/>: a path keeps its end with
    /// <see cref="EllipsisAt.Start"/>, as CSS's <c>direction: rtl</c> with <c>text-overflow: ellipsis</c>.
    /// </summary>
    public Element<TMsg> Ellipsis(EllipsisAt at)
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        desc.Text.Ellipsis = true;
        desc.Text.EllipsisAt = at;
        return this;
    }

    /// <summary>
    /// How many spaces apart a tab's stops are, as CSS's <c>tab-size</c> (8 unless set): code and a text viewer often
    /// want 4.
    /// </summary>
    public Element<TMsg> TabSize(int spaces)
    {
        TextDesc.Text.TabSize = (byte)Math.Clamp(spaces, 1, 255);
        return this;
    }

    /// <summary>
    /// Which way the text's paragraphs run, as CSS's <c>direction</c>: the theme's (<c>Theme.TextDirection</c>, left
    /// to right unless set) unless set here. Text that may be in any language, a message's body, sets
    /// <see cref="CushtyUI.Text.TextDirection.Auto"/> to take each paragraph's way from its first strong letter, as
    /// HTML's <c>dir="auto"</c>. An address, a code or a number reads left to right in every language:
    /// <see cref="CushtyUI.Text.TextDirection.LeftToRight"/>. On a container it is that of the text in it.
    /// </summary>
    public Element<TMsg> TextDirection(TextDirection direction)
    {
        ref ElementDesc<TMsg> desc = ref TextDesc;
        (bool wasSet, TextDirection was) = (desc.DirectionSet, desc.Text.Direction);
        desc.Text.Direction = direction;
        desc.DirectionSet = true;
        // Text drawn before this was asked, a Markdown's or what's above in the same using, runs as it says too.
        for (int child = desc.FirstChild; child >= 0; child = _ui.Items[child].NextSibling)
        {
            TurnText(child, wasSet, was, direction);
        }

        return this;
    }

    // What says its own way, a code block's text, keeps it.
    private void TurnText(int index, bool wasSet, TextDirection was, TextDirection direction)
    {
        ref ElementDesc<TMsg> desc = ref _ui.Items[index];
        if (desc.DirectionSet != wasSet || (wasSet && desc.Text.Direction != was))
        {
            return;
        }

        desc.Text.Direction = direction;
        desc.DirectionSet = true;
        for (int child = desc.FirstChild; child >= 0; child = _ui.Items[child].NextSibling)
        {
            TurnText(child, wasSet, was, direction);
        }
    }

    /// <summary>Line height as a multiple of the font size (0 = the font's own).</summary>
    public Element<TMsg> LineHeight(float multiple)
    {
        TextDesc.Text.LineHeight = multiple;
        return this;
    }

    /// <summary>Logical px added after each character, as CSS's <c>letter-spacing</c> (negative tightens).</summary>
    public Element<TMsg> LetterSpacing(float px)
    {
        TextDesc.Text.LetterSpacing = px;
        return this;
    }
}
