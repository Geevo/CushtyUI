using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Platform;
using GpuCs.Text;

namespace GpuCs.UI;

// The rich-text editor: its blocks are paragraphs the app's description laid out, one per block,
// so the caret, selection and pointer work across them. The caret and the composition's underline go on the caret
// block's paragraph; each block shows its own part of the selection. Messages go out through the field queue.
public sealed partial class ElementTree<TMsg>
{
    private long[] _richShapes = new long[256];   // a rich root: the ShapeVersion its blocks were described from
    private TMsg[] _richLinks = new TMsg[256];    // and its link message
    private int[] _richMap = new int[64];         // block -> paragraph node, for _richMapRoot
    private int _richMapRoot = -1, _richMapCount;
    private int _richGeneration, _richMapGeneration = -1;
    private int _richSelecting = -1;              // rich root whose selection a held pointer is extending
    private int _richCaretNode = -1;              // the paragraph holding the caret

    /// <summary>The focused rich-text editor's state, or null.</summary>
    public RichTextState? FocusedRich =>
        _focused >= 0
        && _nodes[_focused].Alive
        && !_nodes[_focused].Disabled
        && _nodes[_focused].Part == ControlPart.RichText
            ? _controls[_focused] as RichTextState
            : null;

    /// <summary>A text field or rich-text editor has the focus: text input runs and plain keys type.</summary>
    public bool TextFocused => FocusedEditor != null || FocusedRich != null || TextHandler() >= 0;

    /// <summary>
    /// Text input should run: a field has the focus, or a table with type-ahead, which takes letters but leaves plain
    /// keys (Delete, a letter shortcut) to the window.
    /// </summary>
    public bool WantsTextInput => TextFocused || TypeAheadList() >= 0;

    // The focused element or the nearest around it with OnText, or -1.
    private int TextHandler()
    {
        for (int node = _focused; node >= 0 && node < _highWater && _nodes[node].Alive; node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return -1;
            }

            if (_nodes[node].HasInput && _inputs[node].Text != null)
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>
    /// Committed text that no field took, for the focused element's <c>OnText</c> or the nearest one around it: the
    /// message to deliver, its <see cref="TextState"/> filled in. False when nothing focused takes text.
    /// </summary>
    public bool TryFocusedText(ReadOnlySpan<char> text, out TMsg message)
    {
        message = default;
        if (FocusedEditor != null || FocusedRich != null || text.IsEmpty)
        {
            return false;
        }

        int node = TextHandler();
        if (node < 0)
        {
            return false;
        }

        _inputs[node].Text!.Set(text);
        message = _inputs[node].TextMessage;
        return true;
    }

    private RichTextState Rich(int root) => (RichTextState)_controls[root]!;

    private void ReconcileRich(int node, ref ElementDesc<TMsg> desc)
    {
        _richShapes[node] = desc.RichShape;
        _richLinks[node] = desc.RichLink;
        _nodes[node].HasRichLink = desc.HasRichLink;
    }

    private int RichRootAbove(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Part == ControlPart.RichText)
            {
                return _nodes[node].Disabled ? -1 : node;
            }
        }

        return -1;
    }

    // Whether root's blocks on screen were described from the document as it is now (a key handled before the
    // re-render that follows an edit sees the old ones).
    private bool RichCurrent(int root) =>
        _controls[root] is RichTextState rich && _richShapes[root] == rich.ShapeVersion;

    // The paragraph node of each block (-1 where there is none).
    private void MapRich(int root)
    {
        if (_richMapRoot == root && _richMapGeneration == _richGeneration)
        {
            return;
        }

        RichTextState rich = Rich(root);
        int count = rich.BlockCount;
        if (_richMap.Length < count)
        {
            _richMap = new int[Math.Max(count, _richMap.Length * 2)];
        }

        _richMap.AsSpan(0, count).Fill(-1);
        for (int index = NextInSubtree(root, root); index >= 0; index = NextInSubtree(index, root))
        {
            ref Node node = ref _nodes[index];
            if (node.Part == ControlPart.RichBlock && (uint)node.OptionIndex < (uint)count)
            {
                _richMap[node.OptionIndex] = index;
            }
        }

        _richMapRoot = root;
        _richMapCount = count;
        _richMapGeneration = _richGeneration;
    }

    /// <summary>
    /// Scrolls the rich text editor with this key (or the scroller around it) so block <paramref name="block"/> sits at
    /// the top, as far as the scroll goes: for an outline that jumps to a heading. False if there is no such block
    /// shown.
    /// </summary>
    public bool ScrollRichToBlock(string key, int block, double now)
    {
        int root = NodeOfKey(ElementKeys.Of(key));
        if (root < 0 || _nodes[root].Part != ControlPart.RichText)
        {
            return false;
        }

        MapRich(root);
        if ((uint)block >= (uint)_richMapCount || _richMap[block] < 0)
        {
            return false;
        }

        RectF bounds = _nodes[_richMap[block]].Rect;
        for (int scroller = root; scroller >= 0; scroller = _nodes[scroller].Parent)
        {
            if (_nodes[scroller].Layout.Scroll == ScrollMode.None)
            {
                continue;
            }

            float y = bounds.Y - _nodes[scroller].Rect.Y - _nodes[scroller].Layout.Padding.Top;
            Send(CompositorCommand.ScrollTo(scroller + 1, float.NaN, Math.Max(0, y), ScrollToMode.Animate, now));
            return true;
        }

        return false;
    }

    private int RichParagraph(int root, int block)
    {
        MapRich(root);
        if ((uint)block >= (uint)_richMapCount)
        {
            return -1;
        }

        int paragraph = _richMap[block];
        return paragraph >= 0 && _nodes[paragraph].HasSentText && _texts[paragraph] != null ? paragraph : -1;
    }

    // A document index in block b as an index in its paragraph's text (the composition sits at the caret).
    private static int RichToDisplay(RichTextState rich, int block, int index)
    {
        int local = index - rich.BlockStart(block);
        if (!rich.Preedit.IsEmpty && index > rich.Caret && rich.BlockOf(rich.Caret) == block)
        {
            local += rich.Preedit.Length;
        }

        return local;
    }

    private int RichFromDisplay(RichTextState rich, int block, int paragraph, int display)
    {
        int start = rich.BlockStart(block);
        if (_nodes[paragraph].ShowsPlaceholder)
        {
            return start;
        }

        int pre = !rich.Preedit.IsEmpty && rich.BlockOf(rich.Caret) == block ? rich.Preedit.Length : 0;
        int caret = rich.Caret - start;
        if (pre == 0 || display <= caret)
        {
            return Math.Min(start + display, rich.BlockEnd(block));
        }

        return display <= caret + pre ? rich.Caret : Math.Min(start + display - pre, rich.BlockEnd(block));
    }

    private int RichDisplayCaret(RichTextState rich, int block, int paragraph)
    {
        if (_nodes[paragraph].ShowsPlaceholder)
        {
            return 0;
        }

        int intoComposition = rich.Preedit.IsEmpty ? 0 : rich.PreeditCursor;
        return rich.Caret - rich.BlockStart(block) + intoComposition;
    }

    /// <summary>
    /// Gives each block its part of the selection and, while focused, puts the caret (and the composition's underline)
    /// on the caret's block and keeps it in view. Sends nothing that hasn't changed.
    /// </summary>
    private void SyncRich(int root)
    {
        if (Shaper == null || !_nodes[root].Alive || !RichCurrent(root))
        {
            return;
        }

        RichTextState rich = Rich(root);
        MapRich(root);
        bool focused = root == _focused;
        int selectionStart = rich.SelectionStart;
        int selectionEnd = rich.SelectionEnd;
        bool selecting = focused && selectionEnd > selectionStart && rich.Preedit.IsEmpty;
        for (int block = 0; block < _richMapCount; block++)
        {
            int paragraph = _richMap[block];
            if (paragraph < 0)
            {
                continue;
            }

            int start = rich.BlockStart(block);
            int end = rich.BlockEnd(block);
            if (selecting && selectionStart <= end && selectionEnd > start)
            {
                int from = Math.Max(selectionStart, start) - start;
                int to = Math.Min(selectionEnd, end) - start;
                bool more = selectionEnd > end; // runs on into the next block: a sliver past this one's end
                if (from == to && !more)
                {
                    SetNodeSelection(paragraph, 0, 0, false);
                }
                else
                {
                    SetNodeSelection(paragraph, from, to, more);
                }
            }
            else
            {
                SetNodeSelection(paragraph, 0, 0, false);
            }
        }

        if (!focused)
        {
            return;
        }

        int caretBlock = rich.BlockOf(rich.Caret);
        int caretParagraph = RichParagraph(root, caretBlock);
        if (caretParagraph < 0)
        {
            return;
        }

        ref Node para = ref _nodes[caretParagraph];
        TextLayout layout = _texts[caretParagraph]!;
        Vector4 box = para.SentTextBox;
        int caret = RichDisplayCaret(rich, caretBlock, caretParagraph);
        int line = layout.LineOf(caret);
        float caretX = layout.CaretX(caret, line) + layout.AlignOffset(line, box.Z);
        float offsetY = layout.PlaceOffsetY(box.W);
        float lineTop = 0;
        float lineHeight = layout.LineHeight;
        if (line < layout.LineCount)
        {
            lineTop = layout.Lines[line].Top;
            lineHeight = layout.Lines[line].Height;
        }

        var caretRect = new Vector3(box.X + caretX, box.Y + offsetY + lineTop, lineHeight);
        ref Node node = ref _nodes[root];
        if (node.HasSentCaret
            && _richCaretNode == caretParagraph
            && node.SentEditVersion == rich.Version
            && node.SentEditTextVersion == para.TextVersion
            && node.SentCaret == caretRect
            && node.SentEditBox == box)
        {
            return;
        }

        // Also restarts the blink.
        Send(CompositorCommand.Caret(caretParagraph + 1, caretRect.X, caretRect.Y, caretRect.Z, _now));
        Send(CompositorCommand.ClearDecorations(caretParagraph + 1, _now));
        if (!rich.Preedit.IsEmpty)
        {
            int at = rich.Caret - rich.BlockStart(caretBlock);
            AddRanges(
                caretParagraph,
                layout,
                at,
                at + rich.Preedit.Length,
                box.X,
                box.Y + offsetY,
                box.Z,
                CommandKind.Underline);
        }
        // Keep the caret in view in the editor (it scrolls) or the scroller around it.
        if (!node.HasSentCaret || node.SentCaret != caretRect || _richCaretNode != caretParagraph)
        {
            for (int scroller = root; scroller >= 0; scroller = _nodes[scroller].Parent)
            {
                if (_nodes[scroller].Layout.Scroll == ScrollMode.None)
                {
                    continue;
                }

                RectF origin = _nodes[scroller].Rect;
                float x = para.SentRect.X + caretRect.X - origin.X;
                float y = para.SentRect.Y + caretRect.Y - origin.Y;
                Send(CompositorCommand.Reveal(scroller + 1, new RectF(x - 4, y - 4, 8, lineHeight + 8), _now));
                break;
            }
        }

        node.HasSentCaret = true;
        node.SentCaret = caretRect;
        node.SentInputAnchor = caretRect;
        if (!rich.Preedit.IsEmpty)
        {
            int start = rich.Caret - rich.BlockStart(caretBlock);
            node.SentInputAnchor = CaretPlace(layout, start, box.X, box.Y + offsetY, box.Z);
        }

        node.SentEditVersion = rich.Version;
        node.SentEditTextVersion = para.TextVersion;
        node.SentEditBox = box;
        _richCaretNode = caretParagraph;
    }

    // Focus left the editor: its caret, underline and selection go.
    // Focus went into a menu: the caret goes, the selection stays (see SetFocus).
    private void RichParked(int root)
    {
        if (_richCaretNode >= 0 && _nodes[_richCaretNode].Alive)
        {
            Send(CompositorCommand.Caret(_richCaretNode + 1, 0, 0, 0, _now));
        }

        _richCaretNode = -1;
        if (_richSelecting == root)
        {
            _richSelecting = -1;
        }
    }

    private void RichBlurred(int root)
    {
        if (_richCaretNode >= 0 && _nodes[_richCaretNode].Alive)
        {
            Send(CompositorCommand.Caret(_richCaretNode + 1, 0, 0, 0, _now));
            Send(CompositorCommand.ClearDecorations(_richCaretNode + 1, _now));
        }

        _richCaretNode = -1;
        _nodes[root].HasSentCaret = false;
        if (_richSelecting == root)
        {
            _richSelecting = -1;
        }
        // Not focused any more: SyncRich clears every block's selection.
        int focused = _focused;
        _focused = -1;
        SyncRich(root);
        _focused = focused;
    }

    // Where the IME's window goes: the composition's start, else the caret, its line across the editor.
    private bool RichInputArea(PresentationSnapshot? snapshot, out RectF area, out float caretX)
    {
        area = default;
        caretX = 0;
        int root = _focused;
        if (!_nodes[root].HasSentCaret || _richCaretNode < 0 || !_nodes[_richCaretNode].Alive)
        {
            return false;
        }

        ref Node para = ref _nodes[_richCaretNode];
        RectF rect = snapshot != null && snapshot.TryGetBounds(_richCaretNode + 1, out RectF presented)
            ? presented
            : para.SentRect;
        Vector3 anchor = _nodes[root].SentInputAnchor;
        area = new RectF(rect.X, rect.Y + anchor.Y, rect.Width, anchor.Z);
        caretX = Math.Clamp(anchor.X, 0, rect.Width);
        return true;
    }

    // The presented offset of root's blocks from where they were laid out (scrolling, a moving window).
    private Vector2 RichShift(int root, PresentationSnapshot? snapshot)
    {
        if (snapshot == null || !snapshot.TryGetBounds(root + 1, out RectF presented))
        {
            return default;
        }

        Vector2 shift = new(presented.X - _nodes[root].SentRect.X, presented.Y - _nodes[root].SentRect.Y);
        if (_nodes[root].Layout.Scroll != ScrollMode.None && snapshot.TryGetScrollOffset(root + 1, out Vector2 scroll))
        {
            shift -= scroll;
        }

        return shift;
    }

    // The document index nearest a window point: the block whose paragraph is nearest it up and down, then the
    // nearest place in that block's line.
    private int RichIndexAt(int root, float x, float y, PresentationSnapshot? snapshot)
    {
        RichTextState rich = Rich(root);
        if (!RichCurrent(root))
        {
            return rich.Caret;
        }

        MapRich(root);
        Vector2 shift = RichShift(root, snapshot);
        x -= shift.X;
        y -= shift.Y;
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int block = 0; block < _richMapCount; block++)
        {
            int paragraph = _richMap[block];
            if (paragraph < 0 || !_nodes[paragraph].HasSentText)
            {
                continue;
            }

            RectF bounds = _nodes[paragraph].SentRect;
            // How far above or below the paragraph y is; 0 within it.
            float distance = 0;
            if (y < bounds.Y)
            {
                distance = bounds.Y - y;
            }
            else if (y > bounds.Y + bounds.Height)
            {
                distance = y - bounds.Y - bounds.Height;
            }

            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = block;
            }

            if (distance == 0)
            {
                break;
            }
        }

        if (best < 0)
        {
            return rich.Caret;
        }

        return RichIndexInBlock(rich, best, _richMap[best], x, y);
    }

    // x and y in layout coordinates (unshifted).
    private int RichIndexInBlock(RichTextState rich, int block, int paragraph, float x, float y)
    {
        ref Node node = ref _nodes[paragraph];
        TextLayout layout = _texts[paragraph]!;
        Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        float localX = x - node.SentRect.X - box.X;
        float localY = y - node.SentRect.Y - box.Y - dy;
        int line = layout.LineAt(localY);
        int display = layout.HitTestLine(line, localX - layout.AlignOffset(line, box.Z));
        return RichFromDisplay(rich, block, paragraph, display);
    }

    private bool RichPointerDown(
        int hit,
        float x,
        float y,
        int clicks,
        KeyModifiers modifiers,
        PresentationSnapshot? snapshot)
    {
        int root = RichRootAbove(hit);
        if (root < 0)
        {
            return false;
        }

        ClearTextSelection();
        RichTextState rich = Rich(root);
        int version = rich.Version;
        SetFocus(root);
        int index = RichIndexAt(root, x, y, snapshot);
        bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        if (clicks >= 3)
        {
            rich.SelectBlock(index);
        }
        else if (clicks == 2)
        {
            rich.SelectWord(index);
        }
        else
        {
            rich.MoveTo(index, extend: (modifiers & KeyModifiers.Shift) != 0);
            _richSelecting = root;
            string? link = null;
            if (ctrl)
            {
                // The link at the index, or else one ending there in the same block.
                link = rich.LinkAt(index);
                if (link == null && index > 0 && rich.BlockOf(index - 1) == rich.BlockOf(index))
                {
                    link = rich.LinkAt(index - 1);
                }
            }

            if (link != null && _nodes[root].HasRichLink)
            {
                rich.LinkAction = RichLinkAction.Open;
                rich.LinkClicked = link;
                QueueMessage(_richLinks[root]);
                _richSelecting = -1;
            }
        }

        _stickyX = float.NaN;
        SyncRich(root);
        if (rich.Version != version)
        {
            QueueMessage(_clicks[root]);
        }

        return true;
    }

    private bool RichPointerMove(float x, float y, PresentationSnapshot? snapshot)
    {
        int root = _richSelecting;
        if (!_nodes[root].Alive || _nodes[root].Part != ControlPart.RichText)
        {
            _richSelecting = -1;
            return false;
        }

        LastCommands = 0;
        RichTextState rich = Rich(root);
        int version = rich.Version;
        rich.MoveTo(RichIndexAt(root, x, y, snapshot), extend: true);
        SyncRich(root);
        if (rich.Version != version)
        {
            QueueMessage(_clicks[root]);
        }

        return true;
    }

    private EditResult RichText(in PlatformEvent input)
    {
        RichTextState rich = FocusedRich!;
        int root = _focused;
        _stickyX = float.NaN;
        int version = rich.Version;
        long shape = rich.ShapeVersion;
        if (input.Kind == PlatformEventKind.TextEditing)
        {
            rich.SetPreedit(PlatformEvent.GetText(in input), input.EditCursor);
        }
        else if (input.Kind == PlatformEventKind.TextInput)
        {
            if (!rich.Preedit.IsEmpty)
            {
                rich.SetPreedit(default, 0);
            }

            rich.Insert(PlatformEvent.GetText(in input));
        }
        else
        {
            return EditResult.None;
        }

        if (rich.Version != version)
        {
            QueueMessage(_clicks[root]);
        }

        if (rich.ShapeVersion != shape)
        {
            return EditResult.TextChanged;
        }

        SyncRich(root);
        return EditResult.Handled;
    }

    private char[] _clipboardHtml = new char[256];

    private EditResult RichKey(in PlatformEvent input, ITextInputHost? host)
    {
        LastCommands = 0;
        RichTextState rich = FocusedRich!;
        int root = _focused;
        bool shift = (input.Modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (input.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        bool alt = (input.Modifiers & KeyModifiers.Alt) != 0;
        int version = rich.Version;
        long shape = rich.ShapeVersion;
        bool vertical = false;
        switch (input.Key)
        {
            case Keys.Left:
            case Keys.Right:
                {
                    bool forward = input.Key == Keys.Right;
                    int paragraph = RichCurrent(root) ? RichParagraph(root, rich.BlockOf(rich.Caret)) : -1;
                    if (paragraph >= 0
                        && _texts[paragraph] is { LineCount: > 0 } bidi
                        && bidi.Lines[bidi.LineOf(RichDisplayCaret(rich, rich.BlockOf(rich.Caret), paragraph))].Rtl)
                    {
                        forward = !forward;
                    }

                    CaretMove move = (forward, ctrl) switch
                    {
                        (true, true) => CaretMove.WordRight,
                        (true, false) => CaretMove.Right,
                        (false, true) => CaretMove.WordLeft,
                        (false, false) => CaretMove.Left,
                    };
                    rich.Move(move, shift);
                    break;
                }
            case Keys.Home:
            case Keys.End:
                {
                    bool home = input.Key == Keys.Home;
                    int block = rich.BlockOf(rich.Caret);
                    int paragraph = ctrl || !RichCurrent(root) ? -1 : RichParagraph(root, block);
                    if (paragraph < 0)
                    {
                        if (ctrl)
                        {
                            rich.Move(home ? CaretMove.Start : CaretMove.End, shift);
                        }
                        else
                        {
                            rich.MoveTo(home ? rich.BlockStart(block) : rich.BlockEnd(block), shift);
                        }

                        break;
                    }

                    TextLayout layout = _texts[paragraph]!;
                    TextLine line = layout.Lines[layout.LineOf(RichDisplayCaret(rich, block, paragraph))];
                    int to = RichFromDisplay(rich, block, paragraph, home ? line.CharStart : line.CharEnd);
                    // A line ending in a line break: End stops before it.
                    if (!home
                        && to > rich.BlockStart(block)
                        && to <= rich.BlockEnd(block)
                        && rich.RawText[to - 1] == RichTextState.LineBreak
                        && to - 1 >= RichFromDisplay(rich, block, paragraph, line.CharStart))
                    {
                        to--;
                    }

                    rich.MoveTo(to, shift);
                    break;
                }
            case Keys.Up:
            case Keys.Down:
                RichVertical(root, rich, input.Key == Keys.Up, shift);
                vertical = true;
                break;
            case Keys.PageUp:
            case Keys.PageDown:
                if (ctrl)
                {
                    return EditResult.None; // Ctrl+PageUp and PageDown are the app's (tabs)
                }

                RichPage(root, rich, input.Key == Keys.PageUp, shift);
                vertical = true;
                break;
            case Keys.Backspace:
                rich.DeleteBackward(word: ctrl);
                break;
            case Keys.Delete:
                rich.DeleteForward(word: ctrl);
                break;
            case Keys.Enter:
            case Keys.KeypadEnter:
                if (ctrl || alt)
                {
                    return EditResult.None; // Ctrl+Enter is the app's (send)
                }

                if (shift)
                {
                    rich.InsertLineBreak();
                }
                else
                {
                    rich.SplitBlock();
                }

                break;
            case Keys.Escape:
                if (InDismissible(root))
                {
                    return EditResult.None; // closes the dialog or popup it is in
                }

                SetFocus(-1);
                return EditResult.Handled;
            case Keys.Tab:
                {
                    if (ctrl || alt || !SelectionHasList(rich))
                    {
                        return EditResult.None; // moves the focus
                    }

                    if (shift)
                    {
                        rich.Outdent();
                    }
                    else
                    {
                        rich.Indent();
                    }

                    break;
                }
            case 'a' when ctrl:
                rich.SelectAll();
                break;
            case 'b' when ctrl && !shift:
                rich.ToggleMark(RichMark.Bold);
                break;
            case 'i' when ctrl && !shift:
                rich.ToggleMark(RichMark.Italic);
                break;
            case 'u' when ctrl && !shift:
                rich.ToggleMark(RichMark.Underline);
                break;
            case 'k' when ctrl && !shift:
                if (!_nodes[root].HasRichLink)
                {
                    return EditResult.None;
                }

                rich.LinkAction = RichLinkAction.Edit;
                rich.LinkClicked = rich.LinkAt(rich.Caret) ?? (rich.Caret > 0 ? rich.LinkAt(rich.Caret - 1) : null);
                QueueMessage(_richLinks[root]);
                return EditResult.Handled;
            case 'c' when ctrl:
            case 'x' when ctrl:
                if (rich.HasSelection && host != null)
                {
                    host.SetClipboard(rich.SelectedText(), rich.SelectedHtml());
                    if (input.Key == 'x')
                    {
                        rich.DeleteBackward();
                    }
                }

                break;
            case 'v' when ctrl:
                if (host != null)
                {
                    int html = shift ? 0 : host.GetClipboardHtml(ref _clipboardHtml);
                    if (html > 0)
                    {
                        rich.PasteHtml(new string(_clipboardHtml, 0, html));
                    }
                    else
                    {
                        int length = host.GetClipboardText(ref _clipboard);
                        if (length > 0)
                        {
                            rich.Paste(_clipboard.AsSpan(0, length));
                        }
                    }
                }

                break;
            case 'z' when ctrl:
                if (shift)
                {
                    rich.Redo();
                }
                else
                {
                    rich.Undo();
                }

                break;
            case 'y' when ctrl:
                rich.Redo();
                break;
            default:
                if (ctrl || alt || (input.Key & (1 << 30)) != 0)
                {
                    return EditResult.None;
                }

                return EditResult.Handled;
        }

        if (!vertical)
        {
            _stickyX = float.NaN;
        }

        if (rich.Version != version)
        {
            QueueMessage(_clicks[root]);
        }

        if (rich.ShapeVersion != shape)
        {
            return EditResult.TextChanged;
        }

        SyncRich(root);
        return EditResult.Handled;
    }

    private static bool SelectionHasList(RichTextState rich)
    {
        int firstBlock = rich.BlockOf(rich.SelectionStart);
        int lastBlock = rich.BlockOf(rich.SelectionEnd);
        for (int block = firstBlock; block <= lastBlock; block++)
        {
            if (rich.Block(block).IsList)
            {
                return true;
            }
        }

        return false;
    }

    // Up and Down: the line above or below at the same x (kept across short lines), into the next block.
    private void RichVertical(int root, RichTextState rich, bool up, bool extend)
    {
        int block = rich.BlockOf(rich.Caret);
        int paragraph = RichCurrent(root) ? RichParagraph(root, block) : -1;
        if (paragraph < 0)
        {
            // The start of the block above or below, or the start or end of the text from the first or last.
            int to;
            if (up)
            {
                to = block == 0 ? 0 : rich.BlockStart(block - 1);
            }
            else
            {
                to = block == rich.BlockCount - 1 ? rich.Length : rich.BlockStart(block + 1);
            }

            rich.MoveTo(to, extend);
            return;
        }

        TextLayout layout = _texts[paragraph]!;
        Vector4 box = _nodes[paragraph].SentTextBox;
        int caret = RichDisplayCaret(rich, block, paragraph);
        int line = layout.LineOf(caret);
        if (float.IsNaN(_stickyX))
        {
            float left = _nodes[paragraph].SentRect.X + box.X;
            _stickyX = left + layout.CaretX(caret, line) + layout.AlignOffset(line, box.Z);
        }

        int target = line + (up ? -1 : 1);
        if (target >= 0 && target < layout.LineCount)
        {
            float targetX = _stickyX - _nodes[paragraph].SentRect.X - box.X - layout.AlignOffset(target, box.Z);
            rich.MoveTo(RichFromDisplay(rich, block, paragraph, layout.HitTestLine(target, targetX)), extend);
            return;
        }

        int nextBlock = block + (up ? -1 : 1);
        if (nextBlock < 0)
        {
            rich.MoveTo(0, extend);
            return;
        }

        if (nextBlock >= rich.BlockCount)
        {
            rich.MoveTo(rich.Length, extend);
            return;
        }

        int nextParagraph = RichParagraph(root, nextBlock);
        if (nextParagraph < 0)
        {
            rich.MoveTo(rich.BlockStart(nextBlock), extend);
            return;
        }

        TextLayout next = _texts[nextParagraph]!;
        Vector4 nextBox = _nodes[nextParagraph].SentTextBox;
        int nextLine = up ? next.LineCount - 1 : 0;
        float nextX = _stickyX - _nodes[nextParagraph].SentRect.X - nextBox.X - next.AlignOffset(nextLine, nextBox.Z);
        int display = next.HitTestLine(nextLine, nextX);
        rich.MoveTo(RichFromDisplay(rich, nextBlock, nextParagraph, display), extend);
    }

    // Page Up and Down: a viewport's height up or down, at the same x.
    private void RichPage(int root, RichTextState rich, bool up, bool extend)
    {
        int block = rich.BlockOf(rich.Caret);
        int paragraph = RichCurrent(root) ? RichParagraph(root, block) : -1;
        if (paragraph < 0)
        {
            rich.MoveTo(up ? 0 : rich.Length, extend);
            return;
        }

        float page = MathF.Max(40, _nodes[root].Rect.Height - 40);
        Vector3 caret = _nodes[root].HasSentCaret ? _nodes[root].SentCaret : default;
        float x = _nodes[paragraph].SentRect.X + caret.X;
        float y = _nodes[paragraph].SentRect.Y + caret.Y + (caret.Z / 2) + (up ? -page : page);
        if (float.IsNaN(_stickyX))
        {
            _stickyX = x;
        }

        int index = RichIndexAt(root, _stickyX, y, null);
        // A page that moves nothing goes to the start or end of the text.
        if (index == rich.Caret)
        {
            index = up ? 0 : rich.Length;
        }

        rich.MoveTo(index, extend);
    }

    // Accessibility ---------------------------------------------------------------------------------------

    /// <summary>The state of a live rich-text editor, or null.</summary>
    public RichTextState? RichOf(int visualId)
    {
        int node = NodeOf(visualId);
        bool isRich = node >= 0
            && _nodes[node].Alive
            && !_nodes[node].Disabled
            && _nodes[node].Part == ControlPart.RichText;
        return isRich ? _controls[node] as RichTextState : null;
    }

    /// <summary>
    /// After an assistive technology changed a rich editor's text or selection: tell the app, move the caret.
    /// </summary>
    public void RichEdited(int visualId, bool changed)
    {
        int node = NodeOf(visualId);
        if (node < 0 || _nodes[node].Part != ControlPart.RichText)
        {
            return;
        }

        if (changed)
        {
            QueueMessage(_clicks[node]);
        }

        if (_focused == node)
        {
            SyncRich(node);
        }
    }

    // What a screen reader reads: the text, a line break as a new line (one character, so offsets are the same).
    private static string RichValue(RichTextState rich) => rich.Text.ToString().Replace(RichTextState.LineBreak, '\n');

    // The runs that have marks, in order.
    private static List<TextAttributeRun> RichRuns(RichTextState rich)
    {
        var runs = new List<TextAttributeRun>();
        int start = 0;
        int length = rich.Length;
        while (start < length)
        {
            RichMark marks = rich.MarksAt(start);
            int end = start + 1;
            while (end < length && rich.MarksAt(end) == marks)
            {
                end++;
            }

            if (marks != RichMark.None)
            {
                runs.Add(new TextAttributeRun(start, end, marks));
            }

            start = end;
        }

        return runs;
    }

    // Each link as a link under the editor, named by its text and carrying its address; its visual is the span
    // that starts it.
    private void DescribeRichLinks(
        int root,
        int self,
        int depth,
        List<SemanticNode> list,
        System.Text.StringBuilder name)
    {
        RichTextState rich = Rich(root);
        MapRich(root);
        for (int i = 0, length = rich.Length; i < length; i++)
        {
            if (RichTextState.LinkId(rich.AttrAt(i)) == 0)
            {
                continue;
            }

            (int start, int end) = rich.LinkRange(i);
            int span = RichSpanAt(root, rich, start);
            if (span >= 0)
            {
                list.Add(SemanticOf(span, self, depth, Role.Link, name, list) with
                {
                    Name = rich.Text[start..end].ToString().Replace(RichTextState.LineBreak, ' '),
                    LinkStart = start,
                    LinkEnd = end,
                    Uri = rich.LinkAt(start),
                });
            }

            i = Math.Max(i, end - 1);
        }
    }

    private int RichSpanAt(int root, RichTextState rich, int index)
    {
        int block = rich.BlockOf(index);
        if ((uint)block >= (uint)_richMapCount || _richMap[block] is var paragraph && paragraph < 0)
        {
            return -1;
        }

        int display = RichToDisplay(rich, block, index);
        for (int child = _nodes[paragraph].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].IsSpan && display >= _nodes[child].SpanStart && display < _nodes[child].SpanEnd)
            {
                return child;
            }
        }

        return -1;
    }

    /// <summary>A screen reader's "jump" on a link in a rich editor: as Ctrl+click on it.</summary>
    private bool TryActivateRichLink(int node, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int root = RichRootAbove(node);
        if (root < 0 || !_nodes[node].IsSpan)
        {
            return false;
        }

        RichTextState rich = Rich(root);
        MapRich(root);
        for (int block = 0; block < _richMapCount; block++)
        {
            if (_richMap[block] != _nodes[node].Parent)
            {
                continue;
            }

            int index = RichFromDisplay(rich, block, _richMap[block], _nodes[node].SpanStart);
            if (rich.LinkAt(index) is not { } link)
            {
                return false;
            }

            rich.LinkAction = RichLinkAction.Open;
            rich.LinkClicked = link;
            deliver = _nodes[root].HasRichLink;
            message = _richLinks[root];
            return true;
        }

        return false;
    }
}
