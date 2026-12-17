namespace GpuCs.UI;

// What an element does when used: clicks, changes, a context menu, dismissing, scrolling, and whether it is hit.
public readonly partial struct Element<TMsg> where TMsg : struct
{
    /// <summary>Excludes this element and its subtree from hit-testing, focus and the semantic tree.</summary>
    public Element<TMsg> Inert(bool inert = true)
    {
        Desc.Inert = inert;
        return this;
    }

    /// <summary>
    /// Whether the pointer finds this element and what's in it (true by default). <c>HitTest(false)</c> lets a
    /// click, a hover and the wheel through to what's under it, as a shade, a badge or a glow drawn over a control
    /// should: the element is still drawn and still read by a screen reader, and a key still reaches it.
    /// </summary>
    public Element<TMsg> HitTest(bool hit = true)
    {
        Desc.NoHit = !hit;
        return this;
    }

    /// <summary>
    /// Message delivered to the app's Update when this element is clicked (pressed and released over it).
    /// </summary>
    public Element<TMsg> OnClick(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.Click = message;
        handlers.HasClick = true;
        return this;
    }

    /// <summary>
    /// Can be clicked, and takes the focus as a button does, with no message: the control round it hears which
    /// <see cref="ClickPart"/> it was and says whether to send its own.
    /// </summary>
    public Element<TMsg> OnClick()
    {
        HandlersPart.HasClick = true;
        InputPart.ClickIsQuiet = true;
        return this;
    }

    // The text field this element is the box of (its MainPart); for any other element, itself.
    private int FieldText
    {
        get
        {
            for (int child = Desc.FirstChild; child >= 0; child = _ui.Items[child].NextSibling)
            {
                ref readonly ElementDesc<TMsg> part = ref _ui.Items[child];
                if (_ui.Controls[part.Control].MainPart && _ui.Fields[part.Field].Editor != null)
                {
                    return child;
                }
            }

            return Index;
        }
    }

    /// <summary>For a <c>TextField</c>: delivered after each edit the user makes to its text (typing, deleting,
    /// pasting, undo), not when the app sets the text. A search box reads the new text here to filter as it is
    /// typed.</summary>
    public Element<TMsg> OnChange(TMsg message)
    {
        // A box round its text (MainPart): the text is what is edited, so it takes the message.
        ref ElementDesc<TMsg> text = ref _ui.Items[FieldText];
        ref HandlerDesc<TMsg> handlers = ref _ui.Handlers.Of(ref text.Handlers, ref text.Parts);
        handlers.Change = message;
        handlers.HasChange = true;
        return this;
    }

    /// <summary>
    /// For a <see cref="Ui{TMsg}.Popup"/>: message delivered when the user presses outside it or presses Escape.
    /// </summary>
    public Element<TMsg> OnDismiss(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.Dismiss = message;
        handlers.HasDismiss = true;
        return this;
    }

    /// <summary>
    /// The button Enter presses in its <c>Dialog</c>, wherever the focus is (unless on another button). It has the
    /// focus when the dialog opens. Outside a dialog, Enter presses it while no dialog or popup is open: the OK of a
    /// window used as a dialog.
    /// </summary>
    public Element<TMsg> Default(bool isDefault = true)
    {
        FocusPart.IsDefault = isDefault;
        return this;
    }

    /// <summary>
    /// Marks a field's value as wrong: its border turns <see cref="Theme.Error"/>, and its focus ring too while it has
    /// the focus, a screen reader hears it as invalid
    /// with <paramref name="message"/> as its description, and <c>check</c> and <c>find</c> say invalid. Null clears
    /// it.
    /// <see cref="Ui{TMsg}.Field"/> does this and shows the message under the field.
    /// </summary>
    public Element<TMsg> Error(string? message)
    {
        ref ElementDesc<TMsg> desc = ref Desc;
        ref SemanticsDesc semantics = ref _ui.Semantics.Of(ref desc.Semantics, ref desc.Parts);
        semantics.Invalid = message != null;
        if (message == null)
        {
            return this;
        }

        desc.Paint.BorderColor = _ui.Theme.Error;
        desc.Paint.BorderWidth = MathF.Max(1, desc.Paint.BorderWidth);
        if (message.Length > 0)
        {
            semantics.Description = message;
        }

        // The box draws the border round its text, which is what a screen reader meets: the text says it.
        if (FieldText != Index)
        {
            string? description = semantics.Description;
            ref ElementDesc<TMsg> text = ref _ui.Items[FieldText];
            ref SemanticsDesc textSemantics = ref _ui.Semantics.Of(ref text.Semantics, ref text.Parts);
            textSemantics.Invalid = true;
            textSemantics.Description = description;
        }

        return this;
    }

    /// <summary>
    /// Message delivered for a right-button press on this element (or anything in it that has no menu of its own),
    /// and for the Menu key or Shift+F10 while it or something in it has keyboard focus. Open a
    /// <see cref="Ui{TMsg}.ContextMenu"/> in response: <see cref="Ui{TMsg}.ContextPoint"/> is set first.
    /// </summary>
    public Element<TMsg> OnContextMenu(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.ContextMenu = message;
        handlers.HasContextMenu = true;
        return this;
    }

    /// <summary>
    /// Message delivered for a press of the middle button on this element (or anything in it that has none of its own):
    /// a tab closed, a row opened in the background. Over a text field with none, the press pastes the primary
    /// selection as it would.
    /// </summary>
    public Element<TMsg> OnMiddleClick(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.MiddleClick = message;
        handlers.HasMiddleClick = true;
        return this;
    }

    /// <summary>
    /// Message delivered when this scroller's offset changes, however it moved: the wheel, its bar, keys, a scroll to
    /// the end following new content. Once a presented frame at most; read where it is with <c>ScrollOffsetOf</c>
    /// and how far it goes with <c>ScrollRangeOf</c>, to show a "jump to latest" button once it's left the end.
    /// </summary>
    public Element<TMsg> OnScroll(TMsg message)
    {
        ref HandlerDesc<TMsg> handlers = ref HandlersPart;
        handlers.Scrolled = message;
        handlers.HasScrolled = true;
        return this;
    }
}
