using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Platform;
using GpuCs.Text;

namespace GpuCs.UI;

// A text of several paragraphs edited as one (DocumentState): its blocks are paragraphs the app's description laid
// out, one per block, so the caret, selection and pointer work across them. The caret and the composition's underline
// go on the caret block's paragraph; each block shows its own part of the selection. Messages go out through the field
// queue.
public sealed partial class ElementTree<TMsg>
{
    private long[] _documentShapes = new long[256];   // a document: the ShapeVersion its blocks were described from
    private TMsg[] _linkMessages = new TMsg[256];    // and its link message
    private int[] _documentMap = new int[64];         // block -> paragraph node, for _documentMapRoot
    private int _documentMapRoot = -1, _documentMapCount;
    private int _documentGeneration, _documentMapGeneration = -1;
    private int _documentSelecting = -1;              // document root whose selection a held pointer is extending
    private int _documentCaretNode = -1;              // the paragraph holding the caret

    /// <summary>The focused document's state, or null.</summary>
    public DocumentState? FocusedDocument =>
        _focused >= 0
        && _nodes[_focused].Alive
        && !_nodes[_focused].Disabled
        && _nodes[_focused].Part == DocumentPart.Document
            ? _controls[_focused] as DocumentState
            : null;

    /// <summary>A text field or document has the focus: text input runs and plain keys type.</summary>
    public bool TextFocused => FocusedEditor != null || FocusedDocument != null || TextHandler() >= 0;

    /// <summary>
    /// Text input should run: a field has the focus, or a list that finds its rows by typing, which takes letters but
    /// leaves plain keys (Delete, a letter shortcut) to the window.
    /// </summary>
    public bool WantsTextInput => TextFocused || TypingList() >= 0;

    // The focused element or the nearest around it with OnText, or -1.
    private int TextHandler()
    {
        for (int node = _focused;
            node >= 0 && node < _nodes.HighWater && _nodes[node].Alive;
            node = _nodes[node].Parent)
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
        if (FocusedEditor != null || FocusedDocument != null || text.IsEmpty)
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

    private DocumentState DocumentAt(int root) => (DocumentState)_controls[root]!;

    private void ReconcileDocument(int node, ref ElementDesc<TMsg> desc)
    {
        _documentShapes[node] = _render.Controls[desc.Control].DocumentShape;
    }

    private int DocumentAbove(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_nodes[node].Part == DocumentPart.Document)
            {
                return _nodes[node].Disabled ? -1 : node;
            }
        }

        return -1;
    }

    // Whether root's blocks on screen were described from the document as it is now (a key handled before the
    // re-render that follows an edit sees the old ones).
    private bool DocumentIsCurrent(int root) =>
        _controls[root] is DocumentState document && _documentShapes[root] == document.ShapeVersion;

    // The paragraph node of each block (-1 where there is none).
    private void MapDocument(int root)
    {
        if (_documentMapRoot == root && _documentMapGeneration == _documentGeneration)
        {
            return;
        }

        DocumentState document = DocumentAt(root);
        int count = document.BlockCount;
        if (_documentMap.Length < count)
        {
            _documentMap = new int[Math.Max(count, _documentMap.Length * 2)];
        }

        _documentMap.AsSpan(0, count).Fill(-1);
        for (int index = NextInSubtree(root, root); index >= 0; index = NextInSubtree(index, root))
        {
            ref Node node = ref _nodes[index];
            if (node.Part == DocumentPart.Block && (uint)node.OptionIndex < (uint)count)
            {
                _documentMap[node.OptionIndex] = index;
            }
        }

        _documentMapRoot = root;
        _documentMapCount = count;
        _documentMapGeneration = _documentGeneration;
    }

    /// <summary>
    /// Scrolls the document with this key (or the scroller around it) so block <paramref name="block"/> sits at
    /// the top, as far as the scroll goes: for an outline that jumps to a heading. False if there is no such block
    /// shown.
    /// </summary>
    public bool ScrollToBlock(string key, int block, double now)
    {
        int root = _nodes.WithKey(ElementIds.Of(key));
        if (root < 0 || _nodes[root].Part != DocumentPart.Document)
        {
            return false;
        }

        MapDocument(root);
        if ((uint)block >= (uint)_documentMapCount || _documentMap[block] < 0)
        {
            return false;
        }

        RectF bounds = _nodes[_documentMap[block]].Rect;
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

    private int BlockParagraph(int root, int block)
    {
        MapDocument(root);
        if ((uint)block >= (uint)_documentMapCount)
        {
            return -1;
        }

        int paragraph = _documentMap[block];
        return paragraph >= 0 && _nodes[paragraph].HasSentText && _texts[paragraph] != null ? paragraph : -1;
    }

    // A document index in block b as an index in its paragraph's text (the composition sits at the caret).
    private static int DocumentToDisplay(DocumentState document, int block, int index)
    {
        int local = index - document.BlockStart(block);
        if (!document.Preedit.IsEmpty && index > document.Caret && document.BlockOf(document.Caret) == block)
        {
            local += document.Preedit.Length;
        }

        return local;
    }

    private int DocumentFromDisplay(DocumentState document, int block, int paragraph, int display)
    {
        int start = document.BlockStart(block);
        if (_nodes[paragraph].ShowsPlaceholder)
        {
            return start;
        }

        int pre = !document.Preedit.IsEmpty && document.BlockOf(document.Caret) == block ? document.Preedit.Length : 0;
        int caret = document.Caret - start;
        if (pre == 0 || display <= caret)
        {
            return Math.Min(start + display, document.BlockEnd(block));
        }

        return display <= caret + pre ? document.Caret : Math.Min(start + display - pre, document.BlockEnd(block));
    }

    private int DocumentDisplayCaret(DocumentState document, int block, int paragraph)
    {
        if (_nodes[paragraph].ShowsPlaceholder)
        {
            return 0;
        }

        int intoComposition = document.Preedit.IsEmpty ? 0 : document.PreeditCursor;
        return document.Caret - document.BlockStart(block) + intoComposition;
    }

    /// <summary>
    /// Gives each block its part of the selection and, while focused, puts the caret (and the composition's underline)
    /// on the caret's block and keeps it in view. Sends nothing that hasn't changed.
    /// </summary>
    private void SyncDocument(int root)
    {
        if (Shaper == null || !_nodes[root].Alive || !DocumentIsCurrent(root))
        {
            return;
        }

        DocumentState document = DocumentAt(root);
        MapDocument(root);
        bool focused = root == _focused;
        int selectionStart = document.SelectionStart;
        int selectionEnd = document.SelectionEnd;
        bool selecting = focused && selectionEnd > selectionStart && document.Preedit.IsEmpty;
        for (int block = 0; block < _documentMapCount; block++)
        {
            int paragraph = _documentMap[block];
            if (paragraph < 0)
            {
                continue;
            }

            int start = document.BlockStart(block);
            int end = document.BlockEnd(block);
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

        int caretBlock = document.BlockOf(document.Caret);
        int caretParagraph = BlockParagraph(root, caretBlock);
        if (caretParagraph < 0)
        {
            return;
        }

        ref Node para = ref _nodes[caretParagraph];
        TextLayout layout = _texts[caretParagraph]!;
        Vector4 box = para.SentTextBox;
        int caret = DocumentDisplayCaret(document, caretBlock, caretParagraph);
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
            && _documentCaretNode == caretParagraph
            && node.SentEditVersion == document.Version
            && node.SentEditTextVersion == para.TextVersion
            && node.SentCaret == caretRect
            && node.SentEditBox == box)
        {
            return;
        }

        // Also restarts the blink.
        Send(CompositorCommand.Caret(caretParagraph + 1, caretRect.X, caretRect.Y, caretRect.Z, _now));
        Send(CompositorCommand.ClearDecorations(caretParagraph + 1, _now));
        if (!document.Preedit.IsEmpty)
        {
            int at = document.Caret - document.BlockStart(caretBlock);
            AddRanges(
                caretParagraph,
                layout,
                at,
                at + document.Preedit.Length,
                box.X,
                box.Y + offsetY,
                box.Z,
                CommandKind.Underline);
        }
        // Keep the caret in view in the editor (it scrolls) or the scroller around it.
        if (!node.HasSentCaret || node.SentCaret != caretRect || _documentCaretNode != caretParagraph)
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
        if (!document.Preedit.IsEmpty)
        {
            int start = document.Caret - document.BlockStart(caretBlock);
            node.SentInputAnchor = CaretPlace(layout, start, box.X, box.Y + offsetY, box.Z);
        }

        node.SentEditVersion = document.Version;
        node.SentEditTextVersion = para.TextVersion;
        node.SentEditBox = box;
        _documentCaretNode = caretParagraph;
    }

    // Focus left the editor: its caret, underline and selection go.
    // Focus went into a menu: the caret goes, the selection stays (see SetFocus).
    private void DocumentParked(int root)
    {
        if (_documentCaretNode >= 0 && _nodes[_documentCaretNode].Alive)
        {
            Send(CompositorCommand.Caret(_documentCaretNode + 1, 0, 0, 0, _now));
        }

        _documentCaretNode = -1;
        if (_documentSelecting == root)
        {
            _documentSelecting = -1;
        }
    }

    private void DocumentBlurred(int root)
    {
        if (_documentCaretNode >= 0 && _nodes[_documentCaretNode].Alive)
        {
            Send(CompositorCommand.Caret(_documentCaretNode + 1, 0, 0, 0, _now));
            Send(CompositorCommand.ClearDecorations(_documentCaretNode + 1, _now));
        }

        _documentCaretNode = -1;
        _nodes[root].HasSentCaret = false;
        if (_documentSelecting == root)
        {
            _documentSelecting = -1;
        }
        // Not focused any more: SyncDocument clears every block's selection.
        int focused = _focused;
        _focused = -1;
        SyncDocument(root);
        _focused = focused;
    }

    // Where the IME's window goes: the composition's start, else the caret, its line across the editor.
    private bool DocumentInputArea(PresentationSnapshot? snapshot, out RectF area, out float caretX)
    {
        area = default;
        caretX = 0;
        int root = _focused;
        if (!_nodes[root].HasSentCaret || _documentCaretNode < 0 || !_nodes[_documentCaretNode].Alive)
        {
            return false;
        }

        ref Node para = ref _nodes[_documentCaretNode];
        RectF rect = snapshot != null && snapshot.TryGetBounds(_documentCaretNode + 1, out RectF presented)
            ? presented
            : para.SentRect;
        Vector3 anchor = _nodes[root].SentInputAnchor;
        area = new RectF(rect.X, rect.Y + anchor.Y, rect.Width, anchor.Z);
        caretX = Math.Clamp(anchor.X, 0, rect.Width);
        return true;
    }

    // The presented offset of root's blocks from where they were laid out (scrolling, a moving window).
    private Vector2 DocumentShift(int root, PresentationSnapshot? snapshot)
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
    private int DocumentIndexAt(int root, float x, float y, PresentationSnapshot? snapshot)
    {
        DocumentState document = DocumentAt(root);
        if (!DocumentIsCurrent(root))
        {
            return document.Caret;
        }

        MapDocument(root);
        Vector2 shift = DocumentShift(root, snapshot);
        x -= shift.X;
        y -= shift.Y;
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int block = 0; block < _documentMapCount; block++)
        {
            int paragraph = _documentMap[block];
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
            return document.Caret;
        }

        return DocumentIndexInBlock(document, best, _documentMap[best], x, y);
    }

    // x and y in layout coordinates (unshifted).
    private int DocumentIndexInBlock(DocumentState document, int block, int paragraph, float x, float y)
    {
        ref Node node = ref _nodes[paragraph];
        TextLayout layout = _texts[paragraph]!;
        Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        float localX = x - node.SentRect.X - box.X;
        float localY = y - node.SentRect.Y - box.Y - dy;
        int line = layout.LineAt(localY);
        int display = layout.HitTestLine(line, localX - layout.AlignOffset(line, box.Z));
        return DocumentFromDisplay(document, block, paragraph, display);
    }

    private bool DocumentPointerDown(
        int hit,
        float x,
        float y,
        int clicks,
        KeyModifiers modifiers,
        PresentationSnapshot? snapshot)
    {
        int root = DocumentAbove(hit);
        if (root < 0)
        {
            return false;
        }

        ClearTextSelection();
        DocumentState document = DocumentAt(root);
        int version = document.Version;
        SetFocus(root);
        int index = DocumentIndexAt(root, x, y, snapshot);
        bool ctrl = (modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        if (clicks >= 3)
        {
            document.SelectBlock(index);
        }
        else if (clicks == 2)
        {
            document.SelectWord(index);
        }
        else
        {
            document.MoveTo(index, extend: (modifiers & KeyModifiers.Shift) != 0);
            bool follows = ctrl && _nodes[root].HasLinkMessage && document.FireFollow(index);
            _documentSelecting = follows ? -1 : root;
            if (follows)
            {
                QueueMessage(_linkMessages[root]);
            }
        }

        _stickyX = float.NaN;
        SyncDocument(root);
        if (document.Version != version)
        {
            QueueMessage(_clicks[root]);
        }

        return true;
    }

    private bool DocumentPointerMove(float x, float y, PresentationSnapshot? snapshot)
    {
        int root = _documentSelecting;
        if (!_nodes[root].Alive || _nodes[root].Part != DocumentPart.Document)
        {
            _documentSelecting = -1;
            return false;
        }

        LastCommands = 0;
        DocumentState document = DocumentAt(root);
        int version = document.Version;
        document.MoveTo(DocumentIndexAt(root, x, y, snapshot), extend: true);
        SyncDocument(root);
        if (document.Version != version)
        {
            QueueMessage(_clicks[root]);
        }

        return true;
    }

    private EditResult DocumentText(in PlatformEvent input)
    {
        DocumentState document = FocusedDocument!;
        int root = _focused;
        _stickyX = float.NaN;
        int version = document.Version;
        long shape = document.ShapeVersion;
        if (input.Kind == PlatformEventKind.TextEditing)
        {
            document.SetPreedit(PlatformEvent.GetText(in input), input.EditCursor);
        }
        else if (input.Kind == PlatformEventKind.TextInput)
        {
            if (!document.Preedit.IsEmpty)
            {
                document.SetPreedit(default, 0);
            }

            document.Insert(PlatformEvent.GetText(in input));
        }
        else
        {
            return EditResult.None;
        }

        if (document.Version != version)
        {
            QueueMessage(_clicks[root]);
        }

        if (document.ShapeVersion != shape)
        {
            return EditResult.TextChanged;
        }

        SyncDocument(root);
        return EditResult.Handled;
    }

    private char[] _clipboardHtml = new char[256];

    private EditResult DocumentKey(in PlatformEvent input, ITextInputHost? host)
    {
        LastCommands = 0;
        DocumentState document = FocusedDocument!;
        int root = _focused;
        bool shift = (input.Modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (input.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        bool alt = (input.Modifiers & KeyModifiers.Alt) != 0;
        int version = document.Version;
        long shape = document.ShapeVersion;
        bool vertical = false;
        if (document.FireKey(input.Key, input.Modifiers, _nodes[root].HasLinkMessage))
        {
            if (document.TakeLinkSent())
            {
                QueueMessage(_linkMessages[root]);
            }

            return DocumentDone(root, document, version, shape, vertical);
        }

        switch (input.Key)
        {
            case Keys.Left:
            case Keys.Right:
                {
                    bool forward = input.Key == Keys.Right;
                    int block = document.BlockOf(document.Caret);
                    int paragraph = DocumentIsCurrent(root) ? BlockParagraph(root, block) : -1;
                    if (paragraph >= 0
                        && _texts[paragraph] is { LineCount: > 0 } bidi
                        && bidi.Lines[bidi.LineOf(DocumentDisplayCaret(document, block, paragraph))].Rtl)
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
                    document.Move(move, shift);
                    break;
                }
            case Keys.Home:
            case Keys.End:
                {
                    bool home = input.Key == Keys.Home;
                    int block = document.BlockOf(document.Caret);
                    int paragraph = ctrl || !DocumentIsCurrent(root) ? -1 : BlockParagraph(root, block);
                    if (paragraph < 0)
                    {
                        if (ctrl)
                        {
                            document.Move(home ? CaretMove.Start : CaretMove.End, shift);
                        }
                        else
                        {
                            document.MoveTo(home ? document.BlockStart(block) : document.BlockEnd(block), shift);
                        }

                        break;
                    }

                    TextLayout layout = _texts[paragraph]!;
                    TextLine line = layout.Lines[layout.LineOf(DocumentDisplayCaret(document, block, paragraph))];
                    int to = DocumentFromDisplay(document, block, paragraph, home ? line.CharStart : line.CharEnd);
                    // A line ending in a line break: End stops before it.
                    if (!home
                        && to > document.BlockStart(block)
                        && to <= document.BlockEnd(block)
                        && document.Text[to - 1] == DocumentState.LineBreak
                        && to - 1 >= DocumentFromDisplay(document, block, paragraph, line.CharStart))
                    {
                        to--;
                    }

                    document.MoveTo(to, shift);
                    break;
                }
            case Keys.Up:
            case Keys.Down:
                DocumentVertical(root, document, input.Key == Keys.Up, shift);
                vertical = true;
                break;
            case Keys.PageUp:
            case Keys.PageDown:
                if (ctrl)
                {
                    return EditResult.None; // Ctrl+PageUp and PageDown are the app's (tabs)
                }

                DocumentPage(root, document, input.Key == Keys.PageUp, shift);
                vertical = true;
                break;
            case Keys.Backspace:
                document.DeleteBackward(word: ctrl);
                break;
            case Keys.Delete:
                document.DeleteForward(word: ctrl);
                break;
            case Keys.Enter:
            case Keys.KeypadEnter:
                if (ctrl || alt)
                {
                    return EditResult.None; // Ctrl+Enter is the app's (send)
                }

                document.Insert("\n");
                break;
            case Keys.Escape:
                if (InDismissible(root))
                {
                    return EditResult.None; // closes the dialog or popup it is in
                }

                SetFocus(-1);
                return EditResult.Handled;
            case Keys.Tab:
                return EditResult.None; // moves the focus
            case 'a' when ctrl:
                document.SelectAll();
                break;
            case 'c' when ctrl:
            case 'x' when ctrl:
                if (document.HasSelection && host != null)
                {
                    host.SetClipboard(document.SelectedText(), document.SelectedHtml());
                    if (input.Key == 'x')
                    {
                        document.DeleteBackward();
                    }
                }

                break;
            case 'v' when ctrl:
                if (host != null)
                {
                    int html = shift ? 0 : host.GetClipboardHtml(ref _clipboardHtml);
                    if (html == 0 || !document.FirePasteHtml(new string(_clipboardHtml, 0, html)))
                    {
                        int length = host.GetClipboardText(ref _clipboard);
                        if (length > 0)
                        {
                            document.Paste(_clipboard.AsSpan(0, length));
                        }
                    }
                }

                break;
            default:
                if (ctrl || alt || (input.Key & (1 << 30)) != 0)
                {
                    return EditResult.None;
                }

                return EditResult.Handled;
        }

        return DocumentDone(root, document, version, shape, vertical);
    }

    // After a key: the app is told, and the caret follows unless a render is to come.
    private EditResult DocumentDone(int root, DocumentState document, int version, long shape, bool vertical)
    {
        if (!vertical)
        {
            _stickyX = float.NaN;
        }

        if (document.Version != version)
        {
            QueueMessage(_clicks[root]);
        }

        if (document.ShapeVersion != shape)
        {
            return EditResult.TextChanged;
        }

        SyncDocument(root);
        return EditResult.Handled;
    }

    // Up and Down: the line above or below at the same x (kept across short lines), into the next block.
    private void DocumentVertical(int root, DocumentState document, bool up, bool extend)
    {
        int block = document.BlockOf(document.Caret);
        int paragraph = DocumentIsCurrent(root) ? BlockParagraph(root, block) : -1;
        if (paragraph < 0)
        {
            // The start of the block above or below, or the start or end of the text from the first or last.
            int to;
            if (up)
            {
                to = block == 0 ? 0 : document.BlockStart(block - 1);
            }
            else
            {
                to = block == document.BlockCount - 1 ? document.Length : document.BlockStart(block + 1);
            }

            document.MoveTo(to, extend);
            return;
        }

        TextLayout layout = _texts[paragraph]!;
        Vector4 box = _nodes[paragraph].SentTextBox;
        int caret = DocumentDisplayCaret(document, block, paragraph);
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
            int shown = layout.HitTestLine(target, targetX);
            document.MoveTo(DocumentFromDisplay(document, block, paragraph, shown), extend);
            return;
        }

        int nextBlock = block + (up ? -1 : 1);
        if (nextBlock < 0)
        {
            document.MoveTo(0, extend);
            return;
        }

        if (nextBlock >= document.BlockCount)
        {
            document.MoveTo(document.Length, extend);
            return;
        }

        int nextParagraph = BlockParagraph(root, nextBlock);
        if (nextParagraph < 0)
        {
            document.MoveTo(document.BlockStart(nextBlock), extend);
            return;
        }

        TextLayout next = _texts[nextParagraph]!;
        Vector4 nextBox = _nodes[nextParagraph].SentTextBox;
        int nextLine = up ? next.LineCount - 1 : 0;
        float nextX = _stickyX - _nodes[nextParagraph].SentRect.X - nextBox.X - next.AlignOffset(nextLine, nextBox.Z);
        int display = next.HitTestLine(nextLine, nextX);
        document.MoveTo(DocumentFromDisplay(document, nextBlock, nextParagraph, display), extend);
    }

    // Page Up and Down: a viewport's height up or down, at the same x.
    private void DocumentPage(int root, DocumentState document, bool up, bool extend)
    {
        int block = document.BlockOf(document.Caret);
        int paragraph = DocumentIsCurrent(root) ? BlockParagraph(root, block) : -1;
        if (paragraph < 0)
        {
            document.MoveTo(up ? 0 : document.Length, extend);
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

        int index = DocumentIndexAt(root, _stickyX, y, null);
        // A page that moves nothing goes to the start or end of the text.
        if (index == document.Caret)
        {
            index = up ? 0 : document.Length;
        }

        document.MoveTo(index, extend);
    }

    // Accessibility ---------------------------------------------------------------------------------------

    /// <summary>The state of a live document, or null.</summary>
    public DocumentState? DocumentOf(int visualId)
    {
        int node = _nodes.OfVisual(visualId);
        bool isDocument = node >= 0
            && _nodes[node].Alive
            && !_nodes[node].Disabled
            && _nodes[node].Part == DocumentPart.Document;
        return isDocument ? _controls[node] as DocumentState : null;
    }

    /// <summary>
    /// After an assistive technology changed a document's text or selection: tell the app, move the caret.
    /// </summary>
    public void DocumentEdited(int visualId, bool changed)
    {
        int node = _nodes.OfVisual(visualId);
        if (node < 0 || _nodes[node].Part != DocumentPart.Document)
        {
            return;
        }

        if (changed)
        {
            QueueMessage(_clicks[node]);
        }

        if (_focused == node)
        {
            SyncDocument(node);
        }
    }

    // What a screen reader reads: the text, a line break as a new line (one character, so offsets are the same).
    private static string DocumentValue(DocumentState document) =>
        document.Text.ToString().Replace(DocumentState.LineBreak, '\n');

    // The runs that have marks, in order.
    private static List<TextAttributeRun> DocumentRuns(DocumentState document)
    {
        var runs = new List<TextAttributeRun>();
        int start = 0;
        int length = document.Length;
        while (start < length)
        {
            RichMark marks = document.MarksAt(start);
            int end = start + 1;
            while (end < length && document.MarksAt(end) == marks)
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
    private void DescribeDocumentLinks(
        int root,
        int self,
        int depth,
        List<SemanticNode> list,
        System.Text.StringBuilder name)
    {
        DocumentState document = DocumentAt(root);
        MapDocument(root);
        for (int i = 0, length = document.Length; i < length; i++)
        {
            if ((document.MarksAt(i) & RichMark.Link) == 0)
            {
                continue;
            }

            (int start, int end) = document.LinkRange(i);
            int span = DocumentSpanAt(root, document, start);
            if (span >= 0)
            {
                list.Add(SemanticOf(span, self, depth, Role.Link, name, list) with
                {
                    Name = document.Text[start..end].ToString().Replace(DocumentState.LineBreak, ' '),
                    LinkStart = start,
                    LinkEnd = end,
                    Uri = document.LinkAt(start),
                });
            }

            i = Math.Max(i, end - 1);
        }
    }

    private int DocumentSpanAt(int root, DocumentState document, int index)
    {
        int block = document.BlockOf(index);
        if ((uint)block >= (uint)_documentMapCount || _documentMap[block] is var paragraph && paragraph < 0)
        {
            return -1;
        }

        int display = DocumentToDisplay(document, block, index);
        for (int child = _nodes[paragraph].FirstChild; child >= 0; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].IsSpan && display >= _nodes[child].SpanStart && display < _nodes[child].SpanEnd)
            {
                return child;
            }
        }

        return -1;
    }

    /// <summary>A screen reader's "jump" on a link in a document: as Ctrl+click on it.</summary>
    private bool TryActivateDocumentLink(int node, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int root = DocumentAbove(node);
        if (root < 0 || !_nodes[node].IsSpan)
        {
            return false;
        }

        DocumentState document = DocumentAt(root);
        MapDocument(root);
        for (int block = 0; block < _documentMapCount; block++)
        {
            if (_documentMap[block] != _nodes[node].Parent)
            {
                continue;
            }

            int index = DocumentFromDisplay(document, block, _documentMap[block], _nodes[node].SpanStart);
            if (!document.FireFollow(index))
            {
                return false;
            }

            deliver = _nodes[root].HasLinkMessage;
            message = _linkMessages[root];
            return true;
        }

        return false;
    }
}
