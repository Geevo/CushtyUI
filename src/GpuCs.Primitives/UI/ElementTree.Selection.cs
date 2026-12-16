using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Platform;

namespace GpuCs.UI;

// The selection of a page's own text (PageSelection) as presses, keys and the elements round it have it: what a press
// focuses, what OnCopy and OnSelectAll take in its place, and the boxes a drag past their edge scrolls.
public sealed partial class ElementTree<TMsg>
{
    private readonly PageSelection _pageSelection;
    private char[] _copyChars = new char[256];

    /// <summary>A non-empty selection of selectable text.</summary>
    public bool HasTextSelection => _pageSelection.HasText;

    /// <summary>A selection of text is being dragged out with the pointer.</summary>
    public bool SelectionDragging => _pageSelection.Dragging;

    /// <summary>
    /// The selected text (labels and paragraphs on separate lines) into <paramref name="buffer"/>; returns its length.
    /// </summary>
    public int GetSelectedText(ref char[] buffer) => _pageSelection.Copy(ref buffer);

    /// <summary>
    /// The selection as HTML: a paragraph per label or paragraph, with bold and italic from the four default fonts
    /// and underline and strikethrough from spans' decorations. "" when nothing is selected.
    /// </summary>
    public string GetSelectedHtml() => _pageSelection.Html();

    /// <summary>
    /// The selection as (anchor visual, index, focus visual, index); visual ids are 0 when there is none (tests).
    /// </summary>
    public (int AnchorVisual, int Anchor, int FocusVisual, int Focus) TextSelection
    {
        get
        {
            (int anchorNode, int anchor) = _pageSelection.Anchor;
            (int focusNode, int focus) = _pageSelection.Focus;
            return _pageSelection.Root < 0 ? default : (anchorNode + 1, anchor, focusNode + 1, focus);
        }
    }

    /// <summary>The selected range of one text element's characters, empty if none (tests).</summary>
    public (int Start, int End) SelectionOf(int visualId)
    {
        int node = _nodes.OfVisual(visualId);
        return node < 0 ? default : _marks.SelectionOf(node);
    }

    // Before Reconcile removes a child (at index position of the old children from start to end): where it stood to
    // the children kept, for a selection's end inside it.
    private void NoteGoneSide(int child, int position, int start, int end)
    {
        _pageSelection.GoneSide = EndSide.Unknown;
        if (!_pageSelection.HasEndIn(child))
        {
            return;
        }

        if (AnyKept(position + 1, end))
        {
            _pageSelection.GoneSide = EndSide.Before;
        }
        else if (AnyKept(start, position))
        {
            _pageSelection.GoneSide = EndSide.After;
        }
    }

    // Whether any of the old children from start up to end was met again.
    private bool AnyKept(int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            ref Node old = ref _nodes[_scratch[i]];
            if (old.Alive && old.Generation == _generation)
            {
                return true;
            }
        }

        return false;
    }

    // Inside a popup that isn't modal: a menu, a context menu, a dropdown's list.
    private bool InNonModalOverlay(int node)
    {
        for (int ancestor = node; ancestor >= 0; ancestor = _nodes[ancestor].Parent)
        {
            if (_nodes[ancestor].Overlay)
            {
                return !_nodes[ancestor].Modal;
            }
        }

        return false;
    }

    private bool SelectionPointerDown(
        int hitVisualId,
        float x,
        float y,
        int clicks,
        KeyModifiers modifiers,
        PresentationSnapshot? snapshot)
    {
        int hit = _nodes.OfVisual(hitVisualId);
        int root = hit >= 0 ? _pageSelection.RootOf(hit) : -1;
        // A press on anything that takes a click outside the text, or anywhere in a menu, leaves the selection as it
        // is, as a browser's does, so a menu's Copy or a toolbar's button can read it; anywhere else outside the text
        // clears it, and so does a link in the text.
        if (root < 0 && hit >= 0 && (FindUp(hit, pressable: true) >= 0 || InNonModalOverlay(hit)))
        {
            return false;
        }

        if (root < 0 || FindUp(hit, pressable: true) >= 0 || _nodes[root].Disabled)
        {
            _pageSelection.Clear();
            return false;
        }

        bool extend = (modifiers & KeyModifiers.Shift) != 0;
        if (!_pageSelection.Press(root, x, y, clicks, extend, snapshot))
        {
            return false;
        }

        // As in a browser, the press focuses the nearest element around the text that takes focus (a Focusable()
        // view whose keys move through it), with no ring, or leaves nothing focused.
        int holder = hit;
        while (holder >= 0 && !FocusesOnPress(holder))
        {
            holder = _nodes[holder].Parent;
        }

        if (holder >= 0)
        {
            QuietFocus(holder);
        }
        else if (_focused >= 0)
        {
            SetFocus(-1);
        }

        return true;
    }

    // A selection dragged past the edge of what it scrolls in scrolls it as AppKit's autoscroll does: 10 px a second
    // for each px the pointer is past the edge, counted from a px inside it, at least 8 px' worth, so a window flush
    // with the screen's edge, which stops the pointer there, still scrolls, and at most 4,000 px a second.
    private const float SelectionScrollRate = 10;
    private const float SelectionScrollLeast = 8;
    private const float SelectionScrollMax = 4000;
    private const float SelectionScrollAt = 1;

    /// <summary>
    /// While a selection is dragged past an edge of the box its text scrolls in, above or below it or to either side,
    /// scrolls that box a step of <paramref name="dt"/> seconds, faster the further past its edge the pointer is, and
    /// first extends the selection to what the last step brought under the pointer. Each way goes by the nearest box
    /// around the text that scrolls that way, so text in a box scrolling sideways inside a page scrolling down
    /// scrolls both. A <c>Scroll()</c> box moves itself; a box that scrolls itself is sent its <c>OnWheel</c> message
    /// with the step as the wheel's delta, in <paramref name="message"/>, both ways in one when it scrolls both, and
    /// only the one going up or down when two such boxes would each want one. False when the pointer is within the
    /// box or it can't go further that way: nothing to repeat.
    /// </summary>
    public bool SelectionAutoScroll(float dt, double now, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int root = _pageSelection.Root;
        if (!_pageSelection.Dragging || root < 0 || !_nodes[root].Alive || Snapshot == null)
        {
            return false;
        }

        Now = now;
        Vector2 pointer = _pageSelection.Pointer;
        _pageSelection.Drag(pointer.X, pointer.Y, Snapshot);
        int down = SelectionScroller(ScrollMode.Vertical);
        int across = SelectionScroller(ScrollMode.Horizontal);
        float stepY = SelectionScrollStep(down, ScrollMode.Vertical, dt);
        float stepX = SelectionScrollStep(across, ScrollMode.Horizontal, dt);
        bool moved = false;
        int wheeled = -1;
        Vector2 wheelDelta = Vector2.Zero;
        bool oneBox = down == across;
        if (stepY != 0)
        {
            // One box scrolling both ways the same way takes both steps at once.
            bool sameKind = ScrollsNatively(down, ScrollMode.Vertical)
                == ScrollsNatively(across, ScrollMode.Horizontal);
            bool both = oneBox && sameKind;
            float alongX = both ? stepX : 0;
            if (both)
            {
                stepX = 0;
            }

            if (ScrollsNatively(down, ScrollMode.Vertical))
            {
                Send(CompositorCommand.ScrollWithin(down + 1, alongX, stepY, now));
                moved = true;
            }
            else
            {
                wheeled = down;
                wheelDelta = new Vector2(alongX, stepY);
            }
        }

        if (stepX != 0)
        {
            if (ScrollsNatively(across, ScrollMode.Horizontal))
            {
                Send(CompositorCommand.ScrollWithin(across + 1, stepX, 0, now));
                moved = true;
            }
            else if (wheeled < 0)
            {
                wheeled = across;
                wheelDelta = new Vector2(stepX, 0);
            }
        }

        if (wheeled < 0)
        {
            return moved;
        }

        int handler = HandlerAbove(wheeled, InputKind.Wheel);
        if (handler < 0)
        {
            return moved;
        }

        WheelState wheel = _inputs[handler].Wheel!;
        wheel.Delta = wheelDelta;
        wheel.Point = LocalPoint(handler, PresentedRect(handler), pointer.X, pointer.Y);
        wheel.Modifiers = KeyModifiers.None;
        if (!wheel.Fire())
        {
            return moved;
        }

        deliver = true;
        message = _inputs[handler].WheelMessage;
        return true;
    }

    // The nearest box around the selection's text, or the text's own, that scrolls along axis, natively or itself.
    private int SelectionScroller(ScrollMode axis)
    {
        int scroller = _pageSelection.Root;
        while (scroller >= 0 && ((_nodes[scroller].Layout.Scroll | _nodes[scroller].Layout.ScrollsItself) & axis) == 0)
        {
            scroller = _nodes[scroller].Parent;
        }

        return scroller;
    }

    // Whether scroller is a Scroll() box along axis, which the compositor moves, rather than one that scrolls itself.
    private bool ScrollsNatively(int scroller, ScrollMode axis) =>
        scroller >= 0 && (_nodes[scroller].Layout.Scroll & axis) != 0;

    // The px scroller goes along axis this step with the pointer where it is: back (negative), on, or none when the
    // pointer is within it that way or a Scroll() box is at its end.
    private float SelectionScrollStep(int scroller, ScrollMode axis, float dt)
    {
        if (scroller < 0 || !Snapshot!.TryGetBounds(scroller + 1, out RectF bounds))
        {
            return 0;
        }

        Vector2 pointer = _pageSelection.Pointer;
        Snapshot.TryMapToLocal(scroller + 1, pointer.X, pointer.Y, out Vector2 point);
        bool vertical = axis == ScrollMode.Vertical;
        float at = vertical ? point.Y : point.X;
        float start = (vertical ? bounds.Y : bounds.X) + SelectionScrollAt;
        float end = (vertical ? bounds.Bottom : bounds.Right) - SelectionScrollAt;
        // How far past the edge the pointer is, from a px inside it, back (negative) or on.
        float past = 0;
        if (at < start)
        {
            past = -(start - at);
        }
        else if (at > end)
        {
            past = at - end;
        }

        if (past == 0)
        {
            return 0;
        }

        float counted = MathF.Max(MathF.Abs(past), SelectionScrollLeast);
        float speed = MathF.Min(SelectionScrollRate * counted, SelectionScrollMax);
        float step = MathF.CopySign(speed, past) * dt;
        if (!ScrollsNatively(scroller, axis))
        {
            return step;
        }

        Snapshot.TryGetScrollOffset(scroller + 1, out Vector2 offset);
        float scrolled = vertical ? offset.Y : offset.X;
        float max = 0;
        if (_nodes[scroller].HasSentExtent)
        {
            max = vertical
                ? _nodes[scroller].SentExtent.Y - _nodes[scroller].Rect.Height
                : _nodes[scroller].SentExtent.X - _nodes[scroller].Rect.Width;
        }

        bool atEnd = step < 0 ? scrolled <= 0.5f : scrolled >= max - 0.5f;
        return atEnd ? 0 : step;
    }

    /// <summary>Selects all the text inside the first element keyed <paramref name="key"/>, which must be (or be
    /// inside) a <c>Selectable()</c> element: a menu's Select all. False when there is no such text.</summary>
    public bool SelectAllById(string key)
    {
        int node = _nodes.WithKey(ElementIds.Of(key));
        if (node < 0 || !_nodes[node].Alive)
        {
            return false;
        }

        // A text field or a document, keyed itself or by the field around it: its own text.
        int edited = EditorIn(node);
        if (edited >= 0)
        {
            if (_fields.At(edited) is { } editor)
            {
                editor.SelectAll();
                SyncEditor(edited);
            }
            else
            {
                _documents.At(edited)!.SelectAll();
                _renderRequested = true;
            }

            return true;
        }

        int root = _pageSelection.RootOf(node);
        return root >= 0 && _pageSelection.SelectAll(root);
    }

    // The text field or document at node or the first inside it, or -1.
    private int EditorIn(int node)
    {
        if (_fields.At(node) != null || _documents.At(node) != null)
        {
            return node;
        }

        for (int child = _nodes[node].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            int found = EditorIn(child);
            if (found >= 0)
            {
                return found;
            }
        }

        return -1;
    }

    /// <summary>
    /// The message the last key sent for a <c>Selectable()</c> element's <c>OnSelectAll</c> or <c>OnCopy</c>, taken
    /// once: <see cref="EditorKey"/> returns Handled for it.
    /// </summary>
    public bool TryTakeSelectionMessage(out TMsg message)
    {
        message = _selectionMessage;
        bool had = _hasSelectionMessage;
        _hasSelectionMessage = false;
        return had;
    }

    private TMsg _selectionMessage;
    private bool _hasSelectionMessage;

    // The Selectable() element Ctrl+A and Ctrl+C act in: the selection's, or the focused element's; -1 for none.
    private int SelectionKeyRoot()
    {
        if (_pageSelection.Root >= 0)
        {
            return _pageSelection.Root;
        }

        return _focused >= 0 && _nodes[_focused].Alive ? _pageSelection.RootOf(_focused) : -1;
    }

    // The Selectable() element at or around root with an OnCopy (or OnSelectAll), short of a text field; -1 for none.
    private int SelectionHandler(int root, bool copy)
    {
        for (int node = root; node >= 0; node = _nodes[node].Parent)
        {
            if (_fields.At(node) != null || _nodes[node].Part == DocumentPart.Document)
            {
                return -1;
            }

            bool handles = copy ? _nodes[node].HasCopy : _nodes[node].HasSelectAll;
            if (handles && _nodes[node].Selectable)
            {
                return node;
            }
        }

        return -1;
    }

    // Ctrl+C and Ctrl+A for selectable text, and Shift with the arrows, Home and End to extend it.
    private EditResult SelectionKey(in PlatformEvent input, ITextInputHost? host)
    {
        bool shift = (input.Modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (input.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        bool alt = (input.Modifiers & KeyModifiers.Alt) != 0;
        bool done = (ctrl, shift, input.Key) switch
        {
            (true, false, 'c') => CopySelection(host),
            (true, false, 'a') => SelectAllByKey(),
            (_, true, _) => !alt && _pageSelection.Extend(input.Key, byWord: ctrl),
            _ => false,
        };
        return done ? EditResult.Handled : EditResult.None;
    }

    // Ctrl+C: the app's OnCopy, or the selection to the clipboard. False with neither.
    private bool CopySelection(ITextInputHost? host)
    {
        int copier = SelectionHandler(SelectionKeyRoot(), copy: true);
        if (copier >= 0)
        {
            _selectionMessage = _copies[copier];
            _hasSelectionMessage = true;
            return true;
        }

        if (!HasTextSelection)
        {
            return false;
        }

        int length = GetSelectedText(ref _copyChars);
        host?.SetClipboard(_copyChars.AsSpan(0, length), GetSelectedHtml());
        return true;
    }

    // Ctrl+A: the app's OnSelectAll, or all the text there. False with neither.
    private bool SelectAllByKey()
    {
        int root = SelectionKeyRoot();
        int selector = SelectionHandler(root, copy: false);
        if (selector >= 0)
        {
            _selectionMessage = _selectAlls[selector];
            _hasSelectionMessage = true;
            return true;
        }

        return root >= 0 && _pageSelection.SelectAll(root);
    }
}
