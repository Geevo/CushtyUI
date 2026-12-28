using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>A text field's own state, on its element. <see cref="Fields"/> alone makes and changes it.</summary>
internal sealed class Field
{
    public TextEditor Editor = null!;
    public bool Masked;       // a password's: shown as dots, not copied
    public bool EscapeClears; // Escape empties it before it leaves it
    public float ScrollX;     // how far a one-line field is scrolled across, keeping the caret in view
    public SentCaret Sent;
}

/// <summary>
/// Text fields: the caret, selection, presses and keys of the text each edits, which is the app's
/// <see cref="TextEditor"/>. The caret, and the selection of the one with the focus, are decorations on the field's own
/// visual. It is told which field has the focus, and says what came of a press or a key for the tree to act on.
/// </summary>
internal sealed class Fields(Nodes nodes, Sender sender, Marks marks, Scrollers scrollers)
{
    private readonly Stack<Field> _spare = new();
    private float _stickyX = float.NaN;      // Up and Down keep the caret's first x across short lines
    private bool _draggingLines;             // a triple click's drag takes whole lines,
    private (int Start, int End) _firstLine; // from the line it began on
    private int _dropCaret = -1;             // the field showing where a drop lands, with the window's caret

    /// <summary>The field whose selection a held pointer is extending, or -1.</summary>
    public int Dragged { get; private set; } = -1;

    /// <summary>The editor of field <paramref name="index"/>, or null if it's none.</summary>
    public TextEditor? At(int index) => nodes[index].Field?.Editor;

    /// <summary>Whether element <paramref name="index"/> is a field that shows its text as dots.</summary>
    public bool IsMasked(int index) => nodes[index].Field is { Masked: true };

    /// <summary>
    /// The field <paramref name="node"/> is or is in, or -1. What a popup holds isn't in the field it opens from.
    /// </summary>
    public int Above(int node)
    {
        for (; node >= 0; node = nodes[node].Parent)
        {
            if (nodes[node].Field != null)
            {
                return nodes[node].Disabled ? -1 : node;
            }

            if (nodes[node].Overlay)
            {
                break;
            }
        }

        return -1;
    }

    /// <summary>Element <paramref name="index"/> is a field as described, or none with no editor.</summary>
    public void Take(int index, in FieldDesc described, bool readOnly)
    {
        if (described.Editor is not { } editor)
        {
            Drop(index);
            return;
        }

        Field field = nodes[index].Field ??= _spare.Count > 0 ? _spare.Pop() : new Field();
        field.Editor = editor;
        field.Masked = described.Masked;
        field.EscapeClears = described.EscapeClears;
        editor.ReadOnly = readOnly;
    }

    /// <summary>Element <paramref name="index"/> is no field any more, or is going.</summary>
    public void Drop(int index)
    {
        if (nodes[index].Field is not { } field)
        {
            return;
        }

        nodes[index].Field = null;
        field.Editor = null!;
        field.ScrollX = 0;
        field.Sent = default;
        _spare.Push(field);
        if (Dragged == index)
        {
            Dragged = -1;
        }
    }

    /// <summary>Gives back what is kept for the next fields, after a page that had more of them than most do.</summary>
    public void Trim()
    {
        _spare.Clear();
        _spare.TrimExcess();
    }

    // What it marks ----------------------------------------------------------------------------------------

    /// <summary>
    /// The app's marks on field <paramref name="index"/>, a wavy line under each in its kind's colour, as an editor
    /// marks what a compiler found, and its find matches. True if they changed.
    /// </summary>
    public bool Mark(int index, in FieldDesc field, Theme theme)
    {
        if (field.Editor is { } editor && !field.Masked)
        {
            for (int mark = 0; mark < (field.TextMarks?.Count ?? 0); mark++)
            {
                TextMark marked = field.TextMarks![mark];
                AddMark(editor, marked.Start, marked.Length, MarkLook.Squiggle, MarkInk(marked.Kind, theme));
            }

            for (int match = 0; match < (field.TextMatches?.Count ?? 0); match++)
            {
                TextMatch found = field.TextMatches![match];
                MarkLook look = match == field.CurrentMatch ? MarkLook.CurrentMatch : MarkLook.Match;
                AddMark(editor, found.Start, found.Length, look);
            }
        }

        return marks.Set(index, MarkSource.Field);
    }

    /// <summary>
    /// The selection of field <paramref name="index"/> is kept showing, paler, while <paramref name="inactive"/>:
    /// another element has the focus, as a find box beside it. With the focus it is the caret's decoration. True if
    /// what is marked changed.
    /// </summary>
    public bool MarkSelection(int index, bool inactive)
    {
        if (inactive
            && nodes[index].Field is { Masked: false, Editor: { HasSelection: true } editor }
            && !nodes[index].ShowsPlaceholder)
        {
            int length = editor.SelectionEnd - editor.SelectionStart;
            AddMark(editor, editor.SelectionStart, length, MarkLook.InactiveSelection);
        }

        return marks.Set(index, MarkSource.InactiveSelection);
    }

    // A stretch of a field's text, where it's shown: after the caret, past what an input method composes.
    private void AddMark(TextEditor editor, int start, int length, MarkLook look, int ink = -1)
    {
        int end = start + Math.Max(0, length);
        int composing = editor.Preedit.Length;
        int shownStart = start >= editor.Caret ? start + composing : start;
        int shownEnd = end >= editor.Caret ? end + composing : end;
        marks.Add(new MarkRange(shownStart, shownEnd, look, ink));
    }

    private static int MarkInk(NoticeKind kind, Theme theme) => Marks.Ink(kind switch
    {
        NoticeKind.Warning => theme.Warning,
        NoticeKind.Info => theme.Accent,
        NoticeKind.Success => theme.Success,
        NoticeKind.Neutral => theme.MutedText,
        _ => theme.Error,
    });

    // The caret --------------------------------------------------------------------------------------------

    // What is shown is text[..caret] + composition + text[caret..]: an index of the text as one of what is shown,
    private static int ToDisplay(TextEditor editor, int index) =>
        editor.Preedit.IsEmpty || index <= editor.Caret ? index : index + editor.Preedit.Length;

    // and back.
    private static int FromDisplay(TextEditor editor, int index)
    {
        int composing = editor.Preedit.Length;
        if (composing == 0 || index <= editor.Caret)
        {
            return index;
        }

        return index <= editor.Caret + composing ? editor.Caret : index - composing;
    }

    /// <summary>Where the caret of field <paramref name="index"/> is in the text it shows.</summary>
    public int DisplayCaret(int index)
    {
        if (nodes[index].ShowsPlaceholder)
        {
            return 0;
        }

        TextEditor editor = nodes[index].Field!.Editor;
        return editor.Caret + (editor.Preedit.IsEmpty ? 0 : editor.PreeditCursor);
    }

    /// <summary>
    /// How far down the text of field <paramref name="index"/> the line holding <paramref name="offset"/> starts, or
    /// null when what's laid out isn't the text the field has now.
    /// </summary>
    public float? LineTop(int index, int offset)
    {
        ref Node node = ref nodes[index];
        if (node.Field is not { } field || node.TextLayout is not { LineCount: > 0 } layout)
        {
            return null;
        }

        if (node.ShowsPlaceholder)
        {
            return field.Editor.Length == 0 ? 0 : null;
        }

        if (!Shows(layout.Text, field))
        {
            return null;
        }

        int shownAt = ToDisplay(field.Editor, Math.Clamp(offset, 0, field.Editor.Length));
        return layout.Lines[layout.LineOf(shownAt)].Top;
    }

    // Whether a text laid out is the one a field has now, with what an input method composes at its caret.
    private static bool Shows(ReadOnlySpan<char> laidOut, Field field)
    {
        TextEditor editor = field.Editor;
        ReadOnlySpan<char> composing = editor.Preedit;
        if (laidOut.Length != editor.Length + composing.Length)
        {
            return false;
        }

        if (field.Masked)
        {
            return true; // dots, one a character
        }

        int caret = composing.IsEmpty ? 0 : editor.Caret;
        return laidOut[..caret].SequenceEqual(editor.Text[..caret])
            && laidOut.Slice(caret, composing.Length).SequenceEqual(composing)
            && laidOut[(caret + composing.Length)..].SequenceEqual(editor.Text[caret..]);
    }

    // The room a field has for its text.
    private static Vector2 Room(in Node node)
    {
        Edges padding = node.Layout.Padding;
        return new Vector2(
            MathF.Max(0, node.Rect.Width - padding.Horizontal),
            MathF.Max(0, node.Rect.Height - padding.Vertical));
    }

    // Where its text starts, from its visual.
    private static Vector2 TextOrigin(in Node node, Field field, TextLayout layout, Vector2 room)
    {
        Edges padding = node.Layout.Padding;
        return new Vector2(
            node.Rect.X + padding.LeftOnScreen(node.Mirrors) - node.SentRect.X - field.ScrollX,
            node.Rect.Y + padding.Top - node.SentRect.Y + layout.PlaceOffsetY(room.Y));
    }

    /// <summary>
    /// Scrolls one-line field <paramref name="index"/> across as far as it takes to have its caret in view, at
    /// <paramref name="pixelScale"/> pixels to a unit. Its text is sent after this, where it is now.
    /// </summary>
    public void FollowCaret(int index, float pixelScale)
    {
        ref Node node = ref nodes[index];
        Field field = node.Field!;
        if (field.Editor.Multiline)
        {
            field.ScrollX = 0;
            return;
        }

        TextLayout layout = node.TextLayout!;
        float room = Room(in node).X;
        int caret = DisplayCaret(index);
        int line = layout.LineOf(caret);
        float caretX = layout.CaretX(caret, line) + layout.AlignOffset(line, room);
        float caretWidth = 1 / pixelScale;
        float scroll = field.ScrollX;
        if (caretX - scroll > room - caretWidth)
        {
            scroll = caretX - room + caretWidth;
        }

        if (caretX < scroll)
        {
            scroll = caretX;
        }

        // trailing spaces count
        scroll = Math.Clamp(scroll, 0, MathF.Max(0, MathF.Max(layout.Width, caretX) + caretWidth - room));
        field.ScrollX = PixelSnap.Round(scroll * pixelScale) / pixelScale;
    }

    /// <summary>
    /// Sends the caret, selection and composition's underline of field <paramref name="index"/>, which has the focus,
    /// if its text, its caret or its box changed, and with <paramref name="reveal"/> scrolls to the caret where it
    /// moved.
    /// </summary>
    public void ShowCaret(int index, bool reveal)
    {
        ref Node node = ref nodes[index];
        Field field = node.Field!;
        TextEditor editor = field.Editor;
        TextLayout layout = node.TextLayout!;
        Vector2 room = Room(in node);
        Vector2 origin = TextOrigin(in node, field, layout, room);
        var box = new Vector4(origin, room.X, room.Y);
        ref SentCaret sent = ref field.Sent;
        // Scrolled on, a long field sent other lines: the selection is drawn on those.
        (int First, int End) lines = (node.FirstSentLine, node.EndSentLine);
        if (sent.Shown
            && (sent.Lines == lines || !editor.HasSelection)
            && sent.Version == editor.Version
            && sent.TextVersion == node.TextVersion
            && sent.Box == box
            && sent.Hidden == node.ReadOnly)
        {
            return;
        }

        Vector3 caret = Marks.CaretPlace(layout, DisplayCaret(index), origin.X, origin.Y, room.X);
        // Also restarts the blink. A read-only field draws none, as nothing typed goes there: its caret still moves
        // with the keys, scrolling what's shown and ending a Shift selection, as in a browser's read-only field.
        float drawnHeight = node.ReadOnly ? 0 : caret.Z;
        sender.Send(CompositorCommand.Caret(index + 1, caret.X, caret.Y, drawnHeight, sender.Now));
        sender.Send(CompositorCommand.ClearDecorations(index + 1, sender.Now));
        if (!editor.Preedit.IsEmpty)
        {
            int start = editor.Caret;
            int end = start + editor.Preedit.Length;
            marks.Decorate(index, layout, start, end, origin.X, origin.Y, room.X, CommandKind.Underline);
        }
        else if (editor.HasSelection && !node.ShowsPlaceholder)
        {
            (int start, int end) = (editor.SelectionStart, editor.SelectionEnd);
            marks.Decorate(index, layout, start, end, origin.X, origin.Y, room.X, CommandKind.Highlight);
        }

        if (editor.Multiline && reveal && (!sent.Shown || sent.Place != caret))
        {
            Reveal(index, caret);
        }

        sent.Shown = true;
        sent.Place = caret;
        sent.Hidden = node.ReadOnly;
        sent.InputAnchor = editor.Preedit.IsEmpty
            ? caret
            : Marks.CaretPlace(layout, editor.Caret, origin.X, origin.Y, room.X);
        sent.Version = editor.Version;
        sent.TextVersion = node.TextVersion;
        sent.Box = box;
        sent.Lines = lines;
    }

    // Keeps the caret visible: in the field itself once its height is bounded, else in a scroll container round it.
    private void Reveal(int index, Vector3 caret)
    {
        ref Node node = ref nodes[index];
        float x = node.SentRect.X + caret.X;
        float y = node.SentRect.Y + caret.Y;
        var area = new RectF(x - 4, y - 4, 8, caret.Z + 8);
        if (node.Layout.Scroll != ScrollMode.None)
        {
            // In the field itself, with its padding round it: not under its line numbers or a bar, and its first line
            // shown is scrolled to the top.
            Edges padding = node.Layout.Padding;
            float left = padding.LeftOnScreen(node.Mirrors);
            area = new RectF(x - left, y - padding.Top, padding.Horizontal, caret.Z + padding.Vertical);
        }

        scrollers.Show(index, area);
    }

    /// <summary>The focus left <paramref name="index"/> for a menu: its caret goes, its selection stays.</summary>
    public void Parked(int index) => HideCaret(index, decorations: false);

    /// <summary>The focus left <paramref name="index"/>: its caret and what is drawn with it go.</summary>
    public void Blurred(int index) => HideCaret(index, decorations: true);

    // All of it is sent again if the focus comes back.
    private void HideCaret(int index, bool decorations)
    {
        _stickyX = float.NaN;
        if (nodes[index].Field is not { Sent.Shown: true } field)
        {
            return;
        }

        sender.Send(CompositorCommand.Caret(index + 1, 0, 0, 0, sender.Now));
        if (decorations)
        {
            sender.Send(CompositorCommand.ClearDecorations(index + 1, sender.Now));
        }

        field.Sent.Shown = false;
    }

    /// <summary>
    /// While a drag is over field <paramref name="index"/>, which takes its drop, the window's caret shows where in the
    /// text it would land, <paramref name="at"/>, as a native editor's does; -1 for no field. The caret of the one with
    /// the focus, <paramref name="focused"/>, comes back once the drag leaves.
    /// </summary>
    public void ShowDrop(int index, int at, int focused)
    {
        if (_dropCaret >= 0 && _dropCaret != index)
        {
            int left = _dropCaret;
            _dropCaret = -1;
            if (focused >= 0 && nodes[focused].Field is { Sent.Shown: true } field)
            {
                // As last sent: its selection was never taken, and nothing scrolls back to it.
                Vector3 caret = field.Sent.Place;
                sender.Send(CompositorCommand.Caret(focused + 1, caret.X, caret.Y, caret.Z, sender.Now));
            }
            else if (left < nodes.HighWater && nodes[left].Alive)
            {
                sender.Send(CompositorCommand.Caret(left + 1, 0, 0, 0, sender.Now));
            }
        }

        if (index < 0 || nodes[index].TextLayout is not { } layout || !nodes[index].HasRect)
        {
            return;
        }

        ref Node node = ref nodes[index];
        Field over = node.Field!;
        Vector2 room = Room(in node);
        Vector2 origin = TextOrigin(in node, over, layout, room);
        int shownAt = node.ShowsPlaceholder ? 0 : ToDisplay(over.Editor, at);
        Vector3 place = Marks.CaretPlace(layout, shownAt, origin.X, origin.Y, room.X);
        sender.Send(CompositorCommand.Caret(index + 1, place.X, place.Y, place.Z, sender.Now));
        _dropCaret = index;
    }

    /// <summary>
    /// Where the input method's window goes for field <paramref name="index"/>, which has the focus, where it's shown
    /// now. False before its caret is sent.
    /// </summary>
    public bool InputArea(int index, PresentationSnapshot? snapshot, out RectF area, out float caretX)
    {
        area = default;
        caretX = 0;
        if (nodes[index].Field is not { Sent.Shown: true } field)
        {
            return false;
        }

        (area, caretX) = field.Sent.InputArea(ShownAt(index, snapshot));
        return true;
    }

    /// <summary>
    /// The line of the caret of field <paramref name="index"/>, <paramref name="back"/> characters before it, where it
    /// is laid out: its own scrolling not counted, but for a one-line field's.
    /// </summary>
    public bool CaretLine(int index, int back, out RectF line)
    {
        ref Node node = ref nodes[index];
        if (node.Field is not { } field || node.TextLayout is not { } layout || !node.HasRect)
        {
            line = default;
            return false;
        }

        Vector2 room = Room(in node);
        Vector2 origin = TextOrigin(in node, field, layout, room);
        int at = node.ShowsPlaceholder ? 0 : Math.Max(0, field.Editor.Caret - back);
        Vector3 place = Marks.CaretPlace(layout, at, origin.X, origin.Y, room.X);
        line = new RectF(node.SentRect.X + place.X, node.SentRect.Y + place.Y, 0, place.Z);
        return true;
    }

    private RectF ShownAt(int index, PresentationSnapshot? snapshot) =>
        snapshot != null && snapshot.TryGetBounds(index + 1, out RectF presented) ? presented : nodes[index].SentRect;

    // The pointer ------------------------------------------------------------------------------------------

    /// <summary>The place in the text of field <paramref name="index"/> under a window point, as it's shown.</summary>
    public int IndexAt(int index, float x, float y, PresentationSnapshot? snapshot)
    {
        ref Node node = ref nodes[index];
        Field field = node.Field!;
        if (node.TextLayout is not { } layout || node.ShowsPlaceholder)
        {
            return 0;
        }

        RectF rect = ShownAt(index, snapshot);
        if (snapshot != null && snapshot.TryMapToLocal(index + 1, x, y, out Vector2 at))
        {
            (x, y) = (at.X, at.Y);
        }

        Edges padding = node.Layout.Padding;
        Vector2 room = Room(in node);
        float localX = x - rect.X - padding.LeftOnScreen(node.Mirrors) + field.ScrollX;
        float localY = y - rect.Y - padding.Top - layout.PlaceOffsetY(room.Y);
        if (node.Layout.Scroll != ScrollMode.None
            && snapshot != null
            && snapshot.TryGetScrollOffset(index + 1, out Vector2 scrolled))
        {
            localX += scrolled.X;
            localY += scrolled.Y;
        }

        int line = layout.LineAt(localY);
        return FromDisplay(field.Editor, layout.HitTestLine(line, localX - layout.AlignOffset(line, room.X)));
    }

    /// <summary>
    /// A press in field <paramref name="index"/> places the caret. Shift extends the selection, a double click selects
    /// a word, a triple click the line in a multiline field and everything in a one-line one; holding and dragging then
    /// extends the selection, by lines after a triple click.
    /// </summary>
    public void Press(int index, float x, float y, int clicks, KeyModifiers modifiers, PresentationSnapshot? snapshot)
    {
        Field field = nodes[index].Field!;
        TextEditor editor = field.Editor;
        int at = IndexAt(index, x, y, snapshot);
        _draggingLines = false;
        _stickyX = float.NaN;
        if (clicks >= 3 && editor.Multiline && !field.Masked)
        {
            // The line, through its line break, as code editors do; dragging on takes whole lines.
            _firstLine = LineAround(editor.Text, at);
            editor.Select(_firstLine.Start, _firstLine.End);
            _draggingLines = true;
            Dragged = index;
        }
        else if (clicks >= 3 || (clicks == 2 && field.Masked))
        {
            editor.SelectAll(); // a password's dots are one word
        }
        else if (clicks == 2)
        {
            editor.SelectWord(at);
        }
        else
        {
            editor.MoveTo(at, extend: (modifiers & KeyModifiers.Shift) != 0);
            Dragged = index;
        }
    }

    /// <summary>The held pointer moved: the selection of the field it went down in, if any, extends to it.</summary>
    public bool Drag(float x, float y, PresentationSnapshot? snapshot)
    {
        if (Dragged < 0)
        {
            return false;
        }

        TextEditor editor = nodes[Dragged].Field!.Editor;
        int at = IndexAt(Dragged, x, y, snapshot);
        if (!_draggingLines)
        {
            editor.MoveTo(at, extend: true);
            return true;
        }

        // Whole lines: from the first line's start down to the pointer's line's end, or up to its start.
        (int start, int end) = LineAround(editor.Text, at);
        if (start >= _firstLine.Start)
        {
            editor.Select(_firstLine.Start, end);
        }
        else
        {
            editor.Select(_firstLine.End, start);
        }

        return true;
    }

    /// <summary>The pointer was let go, or the field it was held in takes none any more.</summary>
    public void Release() => Dragged = -1;

    /// <summary>Puts the caret of field <paramref name="index"/> at a place in its text, selecting nothing.</summary>
    public void MoveCaret(int index, int at)
    {
        _stickyX = float.NaN;
        nodes[index].Field!.Editor.MoveTo(at);
    }

    // The line of text round an index: from just after the line break before it to just after the one ending it, or
    // to the text's end on the last line.
    private static (int Start, int End) LineAround(ReadOnlySpan<char> text, int index)
    {
        index = Math.Clamp(index, 0, text.Length);
        int start = index == 0 ? 0 : text[..index].LastIndexOf('\n') + 1;
        int end = text[index..].IndexOf('\n');
        return (start, end < 0 ? text.Length : index + end + 1);
    }

    // Typing -----------------------------------------------------------------------------------------------

    /// <summary>What an input method is composing in field <paramref name="index"/>.</summary>
    public EditResult Compose(int index, in PlatformEvent input)
    {
        _stickyX = float.NaN;
        TextEditor editor = nodes[index].Field!.Editor;
        int version = editor.Version;
        editor.SetPreedit(PlatformEvent.GetText(in input), input.EditCursor);
        return editor.Version != version ? EditResult.TextChanged : EditResult.Handled;
    }

    /// <summary>Text is coming to field <paramref name="index"/>: what was being composed goes.</summary>
    public void EndComposition(int index)
    {
        _stickyX = float.NaN;
        TextEditor editor = nodes[index].Field!.Editor;
        if (!editor.Preedit.IsEmpty)
        {
            editor.SetPreedit(default, 0);
        }
    }

    /// <summary>Text typed or pasted into field <paramref name="index"/>, over its selection.</summary>
    public void Insert(int index, ReadOnlySpan<char> text)
    {
        _stickyX = float.NaN;
        nodes[index].Field!.Editor.Insert(text);
    }

    /// <summary>
    /// A key for field <paramref name="index"/>, which has the focus: moves the caret, selects, deletes, copies and
    /// cuts through <paramref name="host"/>, undoes. With <paramref name="bound"/> the app has a command on the key,
    /// which comes before some of what it does here. Pasting is the tree's, as a control may take the text first.
    /// <paramref name="leaves"/> is set by Escape in a field with nothing to clear.
    /// </summary>
    public EditResult Key(int index, in PlatformEvent input, ITextInputHost? host, bool bound, out bool leaves)
    {
        Field field = nodes[index].Field!;
        TextEditor editor = field.Editor;
        bool shift = (input.Modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (input.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        bool chord = ctrl || (input.Modifiers & KeyModifiers.Alt) != 0;
        int textVersion = editor.TextVersion;
        bool vertical = false;
        leaves = false;
        if (KeyChord.MacStyle && MacKey(index, field, input.Key, input.Modifiers))
        {
            _stickyX = float.NaN;
            return editor.TextVersion != textVersion ? EditResult.TextChanged : EditResult.Handled;
        }

        switch (input.Key)
        {
            case Keys.Left:
            case Keys.Right:
                Across(index, field, forward: input.Key == Keys.Right, word: ctrl, shift);
                break;
            case Keys.Home:
            case Keys.End:
                LineEnd(index, editor, home: input.Key == Keys.Home, all: ctrl, shift);
                break;
            case Keys.Up:
            case Keys.Down:
                // A one-line field with its own OnKey sees Up and Down (a search field moving through its results);
                // one without takes the caret to the start or end.
                // So does one offering suggestions, its list moving instead of its caret.
                if ((!editor.Multiline || editor.Suggesting) && !shift && bound)
                {
                    return EditResult.None;
                }

                vertical = Vertical(index, editor, up: input.Key == Keys.Up, shift);
                break;
            case Keys.Backspace:
                editor.DeleteBackward(word: ctrl && !field.Masked);
                break;
            case Keys.Delete:
                editor.DeleteForward(word: ctrl && !field.Masked);
                break;
            case Keys.Enter:
            case Keys.KeypadEnter:
                // The app's to handle: submit, pick the suggestion, or Ctrl+Enter's shortcut.
                if (chord || !editor.Multiline || (editor.EnterSends && !shift) || editor.Suggesting)
                {
                    return EditResult.None;
                }

                editor.Insert("\n");
                break;
            case Keys.Escape:
                // A field binding Escape runs its command; a search field with text clears it, as an edit the
                // page's OnChange hears; any other leaves the field.
                if (bound)
                {
                    return EditResult.None;
                }

                if (editor.Text.Length == 0 || !field.EscapeClears)
                {
                    leaves = true;
                    return EditResult.None;
                }

                editor.SelectAll();
                editor.DeleteBackward(word: false);
                break;
            case Keys.Tab:
            case Keys.PageUp:
            case Keys.PageDown:
                return EditResult.None;
            case 'a' when ctrl:
                editor.SelectAll();
                break;
            case 'c' when ctrl:
                Copy(field, host);
                break;
            case 'x' when ctrl:
                if (Copy(field, host))
                {
                    editor.DeleteBackward();
                }

                break;
            case 'z' or 'y' when ctrl && !field.Masked && LeavesUndo(editor, in input, redo: shift || input.Key == 'y'):
                return EditResult.None; // nothing of its own to undo: the page's undo, if it has one
            case 'z' when ctrl && !shift:
                editor.Undo();
                break;
            case 'z' when ctrl:
            case 'y' when ctrl:
                editor.Redo();
                break;
            default:
                // Other shortcuts belong to the app; plain keys type (their text comes separately).
                bool alt = (input.Modifiers & KeyModifiers.Alt) != 0;
                bool types = !ctrl && !alt && (input.Key & (1 << 30)) == 0;
                return types ? EditResult.Handled : EditResult.None;
        }

        if (!vertical)
        {
            _stickyX = float.NaN;
        }

        return editor.TextVersion != textVersion ? EditResult.TextChanged : EditResult.Handled;
    }

    // Whether undo's key, or redo's, finds nothing to do in the field and is the page's. A key held down to take back
    // all that was typed stops there: the page's undo needs a press of its own.
    private static bool LeavesUndo(TextEditor editor, in PlatformEvent input, bool redo)
    {
        bool can = !editor.ReadOnly && (redo ? editor.CanRedo : editor.CanUndo);
        bool heldOver = input.Repeat && (editor.CanUndo || editor.CanRedo);
        return !can && !heldOver;
    }

    // A Mac's own text keys, where they aren't a PC's: ⌥ moves and deletes by a word, ⌘ (Ctrl as the window reports
    // it) goes to the line's ends with ← and →, everything's with ↑ and ↓, and deletes to the line's start with ⌫.
    // False for a key that is the same on both.
    private bool MacKey(int index, Field field, int key, KeyModifiers modifiers)
    {
        TextEditor editor = field.Editor;
        bool shift = (modifiers & KeyModifiers.Shift) != 0;
        bool command = (modifiers & KeyModifiers.Ctrl) != 0;
        bool option = (modifiers & KeyModifiers.Alt) != 0 && !command;
        switch (key)
        {
            case Keys.Left or Keys.Right when command:
                LineEnd(index, editor, home: key == Keys.Left, all: false, shift);
                return true;
            case Keys.Up or Keys.Down when command:
                LineEnd(index, editor, home: key == Keys.Up, all: true, shift);
                return true;
            case Keys.Left or Keys.Right when option:
                Across(index, field, forward: key == Keys.Right, word: true, shift);
                return true;
            case Keys.Backspace when command && !editor.HasSelection:
                LineEnd(index, editor, home: true, all: false, extend: true);
                editor.DeleteBackward();
                return true;
            case Keys.Backspace when option:
                editor.DeleteBackward(word: !field.Masked);
                return true;
            case Keys.Delete when option:
                editor.DeleteForward(word: !field.Masked);
                return true;
            default:
                return false;
        }
    }

    // What is selected goes to the clipboard, but a password's. False with nothing to copy, or when the clipboard
    // didn't take it: a cut would lose the text.
    private static bool Copy(Field field, ITextInputHost? host)
    {
        if (!field.Editor.HasSelection || field.Masked)
        {
            return false;
        }

        return host != null && host.SetClipboardText(field.Editor.SelectedText);
    }

    // Left and Right, by a letter or a word. In a right-to-left paragraph Left moves forward through the text.
    private void Across(int index, Field field, bool forward, bool word, bool extend)
    {
        if (nodes[index].TextLayout is { LineCount: > 0 } layout
            && layout.Lines[layout.LineOf(DisplayCaret(index))].Rtl)
        {
            forward = !forward;
        }

        CaretMove move = (forward, word) switch
        {
            (true, true) => field.Masked ? CaretMove.End : CaretMove.WordRight, // words would show through the dots
            (true, false) => CaretMove.Right,
            (false, true) => field.Masked ? CaretMove.Start : CaretMove.WordLeft,
            (false, false) => CaretMove.Left,
        };
        field.Editor.Move(move, extend);
    }

    // Home and End: of the line shown, or of everything.
    private void LineEnd(int index, TextEditor editor, bool home, bool all, bool extend)
    {
        if (all || !editor.Multiline || nodes[index].TextLayout is not { } layout)
        {
            editor.Move(home ? CaretMove.Start : CaretMove.End, extend);
            return;
        }

        TextLine line = layout.Lines[layout.LineOf(DisplayCaret(index))];
        editor.MoveTo(FromDisplay(editor, home ? line.CharStart : line.CharEnd), extend);
    }

    // Up and Down: a line in a multiline field, or to the start or end of a one-line one. False there, where the
    // caret's x isn't kept.
    private bool Vertical(int index, TextEditor editor, bool up, bool extend)
    {
        if (!editor.Multiline || nodes[index].TextLayout is not { } layout)
        {
            editor.Move(up ? CaretMove.Start : CaretMove.End, extend);
            return false;
        }

        int caret = DisplayCaret(index);
        int line = layout.LineOf(caret);
        float width = Room(in nodes[index]).X;
        if (float.IsNaN(_stickyX))
        {
            _stickyX = layout.CaretX(caret, line) + layout.AlignOffset(line, width);
        }

        int target = line + (up ? -1 : 1);
        if (target < 0)
        {
            editor.Move(CaretMove.Start, extend);
        }
        else if (target >= layout.LineCount)
        {
            editor.Move(CaretMove.End, extend);
        }
        else
        {
            float x = _stickyX - layout.AlignOffset(target, width);
            editor.MoveTo(FromDisplay(editor, layout.HitTestLine(target, x)), extend);
        }

        return true;
    }
}
