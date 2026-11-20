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
        _focused >= 0 && _nodes[_focused].Alive && !_nodes[_focused].Disabled && _nodes[_focused].Part == ControlPart.RichText
            ? _controls[_focused] as RichTextState : null;

    /// <summary>A text field or rich-text editor has the focus: text input runs and plain keys type.</summary>
    public bool TextFocused => FocusedEditor != null || FocusedRich != null || TextHandler() >= 0;

    // The focused element or the nearest around it with OnText, or -1.
    private int TextHandler()
    {
        for (int n = _focused; n >= 0 && n < _highWater && _nodes[n].Alive; n = _nodes[n].Parent)
        {
            if (_nodes[n].Disabled)
                return -1;
            if (_nodes[n].HasInput && _inputs[n].Text != null)
                return n;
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
            return false;
        int n = TextHandler();
        if (n < 0)
            return false;
        _inputs[n].Text!.Set(text);
        message = _inputs[n].TextMessage;
        return true;
    }

    private RichTextState Rich(int root) => (RichTextState)_controls[root]!;

    private void ReconcileRich(int n, ref ElementDesc<TMsg> desc)
    {
        _richShapes[n] = desc.RichShape;
        _richLinks[n] = desc.RichLink;
        _nodes[n].HasRichLink = desc.HasRichLink;
    }

    private int RichRootAbove(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
            if (_nodes[n].Part == ControlPart.RichText) return _nodes[n].Disabled ? -1 : n;
        return -1;
    }

    // Whether root's blocks on screen were described from the document as it is now (a key handled before the
    // re-render that follows an edit sees the old ones).
    private bool RichCurrent(int root) => _controls[root] is RichTextState s && _richShapes[root] == s.ShapeVersion;

    // The paragraph node of each block (-1 where there is none).
    private void MapRich(int root)
    {
        if (_richMapRoot == root && _richMapGeneration == _richGeneration) return;
        RichTextState s = Rich(root);
        int count = s.BlockCount;
        if (_richMap.Length < count) _richMap = new int[Math.Max(count, _richMap.Length * 2)];
        _richMap.AsSpan(0, count).Fill(-1);
        for (int n = NextInSubtree(root, root); n >= 0; n = NextInSubtree(n, root))
        {
            ref Node node = ref _nodes[n];
            if (node.Part == ControlPart.RichBlock && (uint)node.OptionIndex < (uint)count) _richMap[node.OptionIndex] = n;
        }
        _richMapRoot = root;
        _richMapCount = count;
        _richMapGeneration = _richGeneration;
    }

    /// <summary>
    /// Scrolls the rich text editor with this key (or the scroller around it) so block <paramref name="block"/> sits at
    /// the top, as far as the scroll goes: for an outline that jumps to a heading. False if there is no such block shown.
    /// </summary>
    public bool ScrollRichToBlock(string key, int block, double now)
    {
        int root = NodeOfKey(ElementKeys.Of(key));
        if (root < 0 || _nodes[root].Part != ControlPart.RichText) return false;
        MapRich(root);
        if ((uint)block >= (uint)_richMapCount || _richMap[block] < 0) return false;
        RectF r = _nodes[_richMap[block]].Rect;
        for (int sc = root; sc >= 0; sc = _nodes[sc].Parent)
        {
            if (_nodes[sc].Layout.Scroll == ScrollMode.None) continue;
            float y = r.Y - _nodes[sc].Rect.Y - _nodes[sc].Layout.Padding.Top;
            Send(CompositorCommand.ScrollTo(sc + 1, float.NaN, Math.Max(0, y), ScrollToMode.Animate, now));
            return true;
        }
        return false;
    }

    private int RichParagraph(int root, int b)
    {
        MapRich(root);
        if ((uint)b >= (uint)_richMapCount) return -1;
        int p = _richMap[b];
        return p >= 0 && _nodes[p].HasSentText && _texts[p] != null ? p : -1;
    }

    // A document index in block b as an index in its paragraph's text (the composition sits at the caret).
    private static int RichToDisplay(RichTextState s, int b, int index)
    {
        int local = index - s.BlockStart(b);
        if (!s.Preedit.IsEmpty && index > s.Caret && s.BlockOf(s.Caret) == b) local += s.Preedit.Length;
        return local;
    }

    private int RichFromDisplay(RichTextState s, int b, int p, int d)
    {
        int start = s.BlockStart(b);
        if (_nodes[p].ShowsPlaceholder) return start;
        int pre = !s.Preedit.IsEmpty && s.BlockOf(s.Caret) == b ? s.Preedit.Length : 0;
        int c = s.Caret - start;
        if (pre == 0 || d <= c) return Math.Min(start + d, s.BlockEnd(b));
        return d <= c + pre ? s.Caret : Math.Min(start + d - pre, s.BlockEnd(b));
    }

    private int RichDisplayCaret(RichTextState s, int b, int p) =>
        _nodes[p].ShowsPlaceholder ? 0 : s.Caret - s.BlockStart(b) + (s.Preedit.IsEmpty ? 0 : s.PreeditCursor);

    /// <summary>
    /// Gives each block its part of the selection and, while focused, puts the caret (and the composition's underline)
    /// on the caret's block and keeps it in view. Sends nothing that hasn't changed.
    /// </summary>
    private void SyncRich(int root)
    {
        if (Shaper == null || !_nodes[root].Alive || !RichCurrent(root)) return;
        RichTextState s = Rich(root);
        MapRich(root);
        bool focused = root == _focused;
        int ss = s.SelectionStart, se = s.SelectionEnd;
        bool selecting = focused && se > ss && s.Preedit.IsEmpty;
        for (int b = 0; b < _richMapCount; b++)
        {
            int p = _richMap[b];
            if (p < 0) continue;
            int start = s.BlockStart(b), end = s.BlockEnd(b);
            if (selecting && ss <= end && se > start)
            {
                int a = Math.Max(ss, start) - start, e = Math.Min(se, end) - start;
                bool more = se > end; // runs on into the next block: a sliver past this one's end
                if (a == e && !more) SetNodeSelection(p, 0, 0, false);
                else SetNodeSelection(p, a, e, more);
            }
            else SetNodeSelection(p, 0, 0, false);
        }
        if (!focused) return;

        int cb = s.BlockOf(s.Caret);
        int cp = RichParagraph(root, cb);
        if (cp < 0) return;
        ref Node para = ref _nodes[cp];
        TextLayout layout = _texts[cp]!;
        Vector4 box = para.SentTextBox;
        int caret = RichDisplayCaret(s, cb, cp);
        int line = layout.LineOf(caret);
        float cx = layout.CaretX(caret, line) + layout.AlignOffset(line, box.Z);
        float dy = layout.PlaceOffsetY(box.W);
        float lineTop = 0, lh = layout.LineHeight;
        if (line < layout.LineCount) { lineTop = layout.Lines[line].Top; lh = layout.Lines[line].Height; }
        var caretRect = new Vector3(box.X + cx, box.Y + dy + lineTop, lh);
        ref Node node = ref _nodes[root];
        if (node.HasSentCaret && _richCaretNode == cp && node.SentEditVersion == s.Version && node.SentEditTextVersion == para.TextVersion
            && node.SentCaret == caretRect && node.SentEditBox == box) return;

        Send(CompositorCommand.Caret(cp + 1, caretRect.X, caretRect.Y, caretRect.Z, _now)); // also restarts the blink
        Send(CompositorCommand.ClearDecorations(cp + 1, _now));
        if (!s.Preedit.IsEmpty)
        {
            int at = s.Caret - s.BlockStart(cb);
            AddRanges(cp, layout, at, at + s.Preedit.Length, box.X, box.Y + dy, box.Z, CommandKind.Underline);
        }
        // Keep the caret in view in the editor (it scrolls) or the scroller around it.
        if (!node.HasSentCaret || node.SentCaret != caretRect || _richCaretNode != cp)
            for (int sc = root; sc >= 0; sc = _nodes[sc].Parent)
            {
                if (_nodes[sc].Layout.Scroll == ScrollMode.None) continue;
                RectF origin = _nodes[sc].Rect;
                float x = para.SentRect.X + caretRect.X - origin.X, y = para.SentRect.Y + caretRect.Y - origin.Y;
                Send(CompositorCommand.Reveal(sc + 1, new RectF(x - 4, y - 4, 8, lh + 8), _now));
                break;
            }
        node.HasSentCaret = true;
        node.SentCaret = caretRect;
        node.SentEditVersion = s.Version;
        node.SentEditTextVersion = para.TextVersion;
        node.SentEditBox = box;
        _richCaretNode = cp;
    }

    // Focus left the editor: its caret, underline and selection go.
    // Focus went into a menu: the caret goes, the selection stays (see SetFocus).
    private void RichParked(int root)
    {
        if (_richCaretNode >= 0 && _nodes[_richCaretNode].Alive) Send(CompositorCommand.Caret(_richCaretNode + 1, 0, 0, 0, _now));
        _richCaretNode = -1;
        if (_richSelecting == root) _richSelecting = -1;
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
        if (_richSelecting == root) _richSelecting = -1;
        // Not focused any more: SyncRich clears every block's selection.
        int focused = _focused;
        _focused = -1;
        SyncRich(root);
        _focused = focused;
    }

    // Where the IME's window goes: the caret's line, across the editor.
    private bool RichInputArea(PresentationSnapshot? snapshot, out RectF area, out float caretX)
    {
        area = default;
        caretX = 0;
        int root = _focused;
        if (!_nodes[root].HasSentCaret || _richCaretNode < 0 || !_nodes[_richCaretNode].Alive) return false;
        ref Node para = ref _nodes[_richCaretNode];
        RectF rect = snapshot != null && snapshot.TryGetBounds(_richCaretNode + 1, out RectF presented) ? presented : para.SentRect;
        Vector3 c = _nodes[root].SentCaret;
        area = new RectF(rect.X, rect.Y + c.Y, rect.Width, c.Z);
        caretX = Math.Clamp(c.X, 0, rect.Width);
        return true;
    }

    // The presented offset of root's blocks from where they were laid out (scrolling, a moving window).
    private Vector2 RichShift(int root, PresentationSnapshot? snapshot)
    {
        if (snapshot == null || !snapshot.TryGetBounds(root + 1, out RectF presented)) return default;
        Vector2 shift = new(presented.X - _nodes[root].SentRect.X, presented.Y - _nodes[root].SentRect.Y);
        if (_nodes[root].Layout.Scroll != ScrollMode.None && snapshot.TryGetScrollOffset(root + 1, out Vector2 scroll)) shift -= scroll;
        return shift;
    }

    // The document index nearest a window point: the block whose paragraph is nearest it up and down, then the
    // nearest place in that block's line.
    private int RichIndexAt(int root, float x, float y, PresentationSnapshot? snapshot)
    {
        RichTextState s = Rich(root);
        if (!RichCurrent(root)) return s.Caret;
        MapRich(root);
        Vector2 shift = RichShift(root, snapshot);
        x -= shift.X;
        y -= shift.Y;
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int b = 0; b < _richMapCount; b++)
        {
            int p = _richMap[b];
            if (p < 0 || !_nodes[p].HasSentText) continue;
            RectF r = _nodes[p].SentRect;
            float d = y < r.Y ? r.Y - y : y > r.Y + r.Height ? y - r.Y - r.Height : 0;
            if (d < bestDistance) { bestDistance = d; best = b; }
            if (d == 0) break;
        }
        if (best < 0) return s.Caret;
        return RichIndexInBlock(s, best, _richMap[best], x, y);
    }

    // x and y in layout coordinates (unshifted).
    private int RichIndexInBlock(RichTextState s, int b, int p, float x, float y)
    {
        ref Node node = ref _nodes[p];
        TextLayout layout = _texts[p]!;
        Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        float lx = x - node.SentRect.X - box.X, ly = y - node.SentRect.Y - box.Y - dy;
        int line = layout.LineAt(ly);
        return RichFromDisplay(s, b, p, layout.HitTestLine(line, lx - layout.AlignOffset(line, box.Z)));
    }

    private bool RichPointerDown(int hit, float x, float y, int clicks, KeyModifiers modifiers, PresentationSnapshot? snapshot)
    {
        int root = RichRootAbove(hit);
        if (root < 0) return false;
        ClearTextSelection();
        RichTextState s = Rich(root);
        int version = s.Version;
        SetFocus(root);
        int index = RichIndexAt(root, x, y, snapshot);
        bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        if (clicks >= 3) s.SelectBlock(index);
        else if (clicks == 2) s.SelectWord(index);
        else
        {
            s.MoveTo(index, extend: (modifiers & KeyModifiers.Shift) != 0);
            _richSelecting = root;
            string? link = ctrl ? s.LinkAt(index) ?? (index > 0 && s.BlockOf(index - 1) == s.BlockOf(index) ? s.LinkAt(index - 1) : null) : null;
            if (link != null && _nodes[root].HasRichLink)
            {
                s.LinkAction = RichLinkAction.Open;
                s.LinkClicked = link;
                QueueMessage(_richLinks[root]);
                _richSelecting = -1;
            }
        }
        _stickyX = float.NaN;
        SyncRich(root);
        if (s.Version != version) QueueMessage(_clicks[root]);
        return true;
    }

    private bool RichPointerMove(float x, float y, PresentationSnapshot? snapshot)
    {
        int root = _richSelecting;
        if (!_nodes[root].Alive || _nodes[root].Part != ControlPart.RichText) { _richSelecting = -1; return false; }
        LastCommands = 0;
        RichTextState s = Rich(root);
        int version = s.Version;
        s.MoveTo(RichIndexAt(root, x, y, snapshot), extend: true);
        SyncRich(root);
        if (s.Version != version) QueueMessage(_clicks[root]);
        return true;
    }

    private EditResult RichText(in PlatformEvent ev)
    {
        RichTextState s = FocusedRich!;
        int root = _focused;
        _stickyX = float.NaN;
        int version = s.Version;
        long shape = s.ShapeVersion;
        if (ev.Kind == PlatformEventKind.TextEditing) s.SetPreedit(PlatformEvent.GetText(in ev), ev.EditCursor);
        else if (ev.Kind == PlatformEventKind.TextInput)
        {
            if (!s.Preedit.IsEmpty) s.SetPreedit(default, 0);
            s.Insert(PlatformEvent.GetText(in ev));
        }
        else return EditResult.None;
        if (s.Version != version) QueueMessage(_clicks[root]);
        if (s.ShapeVersion != shape) return EditResult.TextChanged;
        SyncRich(root);
        return EditResult.Handled;
    }

    private char[] _clipboardHtml = new char[256];

    private EditResult RichKey(in PlatformEvent ev, ITextInputHost? host)
    {
        LastCommands = 0;
        RichTextState s = FocusedRich!;
        int root = _focused;
        bool shift = (ev.Modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (ev.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        bool alt = (ev.Modifiers & KeyModifiers.Alt) != 0;
        int version = s.Version;
        long shape = s.ShapeVersion;
        bool vertical = false;
        switch (ev.Key)
        {
            case Keys.Left:
            case Keys.Right:
            {
                bool forward = ev.Key == Keys.Right;
                int p = RichCurrent(root) ? RichParagraph(root, s.BlockOf(s.Caret)) : -1;
                if (p >= 0 && _texts[p] is { LineCount: > 0 } bidi && bidi.Lines[bidi.LineOf(RichDisplayCaret(s, s.BlockOf(s.Caret), p))].Rtl) forward = !forward;
                s.Move(forward ? (ctrl ? CaretMove.WordRight : CaretMove.Right) : (ctrl ? CaretMove.WordLeft : CaretMove.Left), shift);
                break;
            }
            case Keys.Home:
            case Keys.End:
            {
                bool home = ev.Key == Keys.Home;
                int b = s.BlockOf(s.Caret);
                int p = ctrl || !RichCurrent(root) ? -1 : RichParagraph(root, b);
                if (p < 0)
                {
                    if (ctrl) s.Move(home ? CaretMove.Start : CaretMove.End, shift);
                    else s.MoveTo(home ? s.BlockStart(b) : s.BlockEnd(b), shift);
                    break;
                }
                TextLayout layout = _texts[p]!;
                TextLine line = layout.Lines[layout.LineOf(RichDisplayCaret(s, b, p))];
                int to = RichFromDisplay(s, b, p, home ? line.CharStart : line.CharEnd);
                // A line ending in a line break: End stops before it.
                if (!home && to > s.BlockStart(b) && to <= s.BlockEnd(b) && s.RawText[to - 1] == RichTextState.LineBreak && to - 1 >= RichFromDisplay(s, b, p, line.CharStart)) to--;
                s.MoveTo(to, shift);
                break;
            }
            case Keys.Up:
            case Keys.Down:
                RichVertical(root, s, ev.Key == Keys.Up, shift);
                vertical = true;
                break;
            case Keys.PageUp:
            case Keys.PageDown:
                if (ctrl) return EditResult.None; // Ctrl+PageUp and PageDown are the app's (tabs)
                RichPage(root, s, ev.Key == Keys.PageUp, shift);
                vertical = true;
                break;
            case Keys.Backspace: s.DeleteBackward(word: ctrl); break;
            case Keys.Delete: s.DeleteForward(word: ctrl); break;
            case Keys.Enter:
            case Keys.KeypadEnter:
                if (ctrl || alt) return EditResult.None; // Ctrl+Enter is the app's (send)
                if (shift) s.InsertLineBreak();
                else s.SplitBlock();
                break;
            case Keys.Escape:
                if (InDismissible(root)) return EditResult.None; // closes the dialog or popup it is in
                SetFocus(-1);
                return EditResult.Handled;
            case Keys.Tab:
            {
                if (ctrl || alt || !SelectionHasList(s)) return EditResult.None; // moves the focus
                if (shift) s.Outdent();
                else s.Indent();
                break;
            }
            case 'a' when ctrl: s.SelectAll(); break;
            case 'b' when ctrl && !shift: s.ToggleMark(RichMark.Bold); break;
            case 'i' when ctrl && !shift: s.ToggleMark(RichMark.Italic); break;
            case 'u' when ctrl && !shift: s.ToggleMark(RichMark.Underline); break;
            case 'k' when ctrl && !shift:
                if (!_nodes[root].HasRichLink) return EditResult.None;
                s.LinkAction = RichLinkAction.Edit;
                s.LinkClicked = s.LinkAt(s.Caret) ?? (s.Caret > 0 ? s.LinkAt(s.Caret - 1) : null);
                QueueMessage(_richLinks[root]);
                return EditResult.Handled;
            case 'c' when ctrl:
            case 'x' when ctrl:
                if (s.HasSelection && host != null)
                {
                    host.SetClipboard(s.SelectedText(), s.SelectedHtml());
                    if (ev.Key == 'x') s.DeleteBackward();
                }
                break;
            case 'v' when ctrl:
                if (host != null)
                {
                    int html = shift ? 0 : host.GetClipboardHtml(ref _clipboardHtml);
                    if (html > 0) s.PasteHtml(new string(_clipboardHtml, 0, html));
                    else
                    {
                        int length = host.GetClipboardText(ref _clipboard);
                        if (length > 0) s.Paste(_clipboard.AsSpan(0, length));
                    }
                }
                break;
            case 'z' when ctrl:
                if (shift) s.Redo();
                else s.Undo();
                break;
            case 'y' when ctrl: s.Redo(); break;
            default:
                if (ctrl || alt || (ev.Key & (1 << 30)) != 0) return EditResult.None;
                return EditResult.Handled;
        }
        if (!vertical) _stickyX = float.NaN;
        if (s.Version != version) QueueMessage(_clicks[root]);
        if (s.ShapeVersion != shape) return EditResult.TextChanged;
        SyncRich(root);
        return EditResult.Handled;
    }

    private static bool SelectionHasList(RichTextState s)
    {
        int b0 = s.BlockOf(s.SelectionStart), b1 = s.BlockOf(s.SelectionEnd);
        for (int b = b0; b <= b1; b++)
            if (s.Block(b).IsList) return true;
        return false;
    }

    // Up and Down: the line above or below at the same x (kept across short lines), into the next block.
    private void RichVertical(int root, RichTextState s, bool up, bool extend)
    {
        int b = s.BlockOf(s.Caret);
        int p = RichCurrent(root) ? RichParagraph(root, b) : -1;
        if (p < 0)
        {
            s.MoveTo(up ? (b == 0 ? 0 : s.BlockStart(b - 1)) : (b == s.BlockCount - 1 ? s.Length : s.BlockStart(b + 1)), extend);
            return;
        }
        TextLayout layout = _texts[p]!;
        Vector4 box = _nodes[p].SentTextBox;
        int caret = RichDisplayCaret(s, b, p), line = layout.LineOf(caret);
        if (float.IsNaN(_stickyX)) _stickyX = _nodes[p].SentRect.X + box.X + layout.CaretX(caret, line) + layout.AlignOffset(line, box.Z);
        int target = line + (up ? -1 : 1);
        if (target >= 0 && target < layout.LineCount)
        {
            s.MoveTo(RichFromDisplay(s, b, p, layout.HitTestLine(target, _stickyX - _nodes[p].SentRect.X - box.X - layout.AlignOffset(target, box.Z))), extend);
            return;
        }
        int nb = b + (up ? -1 : 1);
        if (nb < 0) { s.MoveTo(0, extend); return; }
        if (nb >= s.BlockCount) { s.MoveTo(s.Length, extend); return; }
        int np = RichParagraph(root, nb);
        if (np < 0) { s.MoveTo(s.BlockStart(nb), extend); return; }
        TextLayout next = _texts[np]!;
        Vector4 nbox = _nodes[np].SentTextBox;
        int nl = up ? next.LineCount - 1 : 0;
        s.MoveTo(RichFromDisplay(s, nb, np, next.HitTestLine(nl, _stickyX - _nodes[np].SentRect.X - nbox.X - next.AlignOffset(nl, nbox.Z))), extend);
    }

    // Page Up and Down: a viewport's height up or down, at the same x.
    private void RichPage(int root, RichTextState s, bool up, bool extend)
    {
        int b = s.BlockOf(s.Caret);
        int p = RichCurrent(root) ? RichParagraph(root, b) : -1;
        if (p < 0) { s.MoveTo(up ? 0 : s.Length, extend); return; }
        float page = MathF.Max(40, _nodes[root].Rect.Height - 40);
        Vector3 c = _nodes[root].HasSentCaret ? _nodes[root].SentCaret : default;
        float x = _nodes[p].SentRect.X + c.X, y = _nodes[p].SentRect.Y + c.Y + c.Z / 2 + (up ? -page : page);
        if (float.IsNaN(_stickyX)) _stickyX = x;
        int index = RichIndexAt(root, _stickyX, y, null);
        s.MoveTo(index == s.Caret ? (up ? 0 : s.Length) : index, extend);
    }

    // Accessibility ---------------------------------------------------------------------------------------

    /// <summary>The state of a live rich-text editor, or null.</summary>
    public RichTextState? RichOf(int visualId)
    {
        int n = NodeOf(visualId);
        return n >= 0 && _nodes[n].Alive && !_nodes[n].Disabled && _nodes[n].Part == ControlPart.RichText ? _controls[n] as RichTextState : null;
    }

    /// <summary>After an assistive technology changed a rich editor's text or selection: tell the app, move the caret.</summary>
    public void RichEdited(int visualId, bool changed)
    {
        int n = NodeOf(visualId);
        if (n < 0 || _nodes[n].Part != ControlPart.RichText) return;
        if (changed) QueueMessage(_clicks[n]);
        if (_focused == n) SyncRich(n);
    }

    // What a screen reader reads: the text, a line break as a new line (one character, so offsets are the same).
    private static string RichValue(RichTextState s) => s.Text.ToString().Replace(RichTextState.LineBreak, '\n');

    // The runs that have marks, in order.
    private static List<TextAttributeRun> RichRuns(RichTextState s)
    {
        var runs = new List<TextAttributeRun>();
        int i = 0, length = s.Length;
        while (i < length)
        {
            RichMark marks = s.MarksAt(i);
            int j = i + 1;
            while (j < length && s.MarksAt(j) == marks) j++;
            if (marks != RichMark.None) runs.Add(new TextAttributeRun(i, j, marks));
            i = j;
        }
        return runs;
    }

    // Each link as a link under the editor, named by its text and carrying its address; its visual is the span
    // that starts it.
    private void DescribeRichLinks(int root, int self, int depth, List<SemanticNode> list, System.Text.StringBuilder name)
    {
        RichTextState s = Rich(root);
        MapRich(root);
        for (int i = 0, length = s.Length; i < length; i++)
        {
            if (RichTextState.LinkId(s.AttrAt(i)) == 0) continue;
            (int start, int end) = s.LinkRange(i);
            int span = RichSpanAt(root, s, start);
            if (span >= 0)
                list.Add(SemanticOf(span, self, depth, Role.Link, name, list) with
                {
                    Name = s.Text[start..end].ToString().Replace(RichTextState.LineBreak, ' '),
                    LinkStart = start,
                    LinkEnd = end,
                    Uri = s.LinkAt(start),
                });
            i = Math.Max(i, end - 1);
        }
    }

    private int RichSpanAt(int root, RichTextState s, int index)
    {
        int b = s.BlockOf(index);
        if ((uint)b >= (uint)_richMapCount || _richMap[b] is var p && p < 0) return -1;
        int d = RichToDisplay(s, b, index);
        for (int c = _nodes[p].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            if (_nodes[c].IsSpan && d >= _nodes[c].SpanStart && d < _nodes[c].SpanEnd) return c;
        return -1;
    }

    /// <summary>A screen reader's "jump" on a link in a rich editor: as Ctrl+click on it.</summary>
    private bool TryActivateRichLink(int n, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int root = RichRootAbove(n);
        if (root < 0 || !_nodes[n].IsSpan) return false;
        RichTextState s = Rich(root);
        MapRich(root);
        for (int b = 0; b < _richMapCount; b++)
        {
            if (_richMap[b] != _nodes[n].Parent) continue;
            int index = RichFromDisplay(s, b, _richMap[b], _nodes[n].SpanStart);
            if (s.LinkAt(index) is not { } link) return false;
            s.LinkAction = RichLinkAction.Open;
            s.LinkClicked = link;
            deliver = _nodes[root].HasRichLink;
            message = _richLinks[root];
            return true;
        }
        return false;
    }
}
