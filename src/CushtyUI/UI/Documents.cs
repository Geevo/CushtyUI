using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>What a press or a key came to in a document, for the tree to act on.</summary>
[Flags]
internal enum DocumentNews : byte
{
    None = 0,

    /// <summary>Its text, caret or selection changed: the app is told.</summary>
    Changed = 1,

    /// <summary>A link was followed, or is asked for: the app is sent its link message.</summary>
    Linked = 2,

    /// <summary>Escape: the focus leaves it, or what it's in closes.</summary>
    Left = 4,
}

/// <summary>What input to a document came to: the answer to its sender, and what the app is told.</summary>
internal readonly record struct DocumentAnswer(EditResult Result, DocumentNews News);

/// <summary>
/// Texts of several paragraphs edited as one (<see cref="DocumentState"/>): their blocks are paragraphs the app's
/// description laid out, one per block, so the caret, selection, pointer and keys work across them. The caret and the
/// composition's underline go on the caret block's paragraph; each block shows its own part of the selection. It is
/// told which document has the focus, and says what came of a press or a key for the tree to act on.
/// <para>
/// Of a long document only the blocks near the view are described, as rows of a section (<see cref="Sections"/>): one
/// that isn't has no paragraph, and its place is asked of the section.
/// </para>
/// </summary>
internal sealed class Documents(Nodes nodes, Sender sender, Marks marks, Scrollers scrollers, Sections sections)
{
    private readonly Dictionary<int, Document> _documents = new(2);
    private int _generation;
    private int _caretParagraph = -1;    // the paragraph holding the caret
    private float _stickyX = float.NaN;  // Up and Down keep the caret's first x across short lines
    private char[] _clipboard = new char[256];
    private char[] _clipboardHtml = new char[256];

    private sealed class Document(DocumentState state)
    {
        public DocumentState State = state;
        public long Shape;               // the ShapeVersion its blocks were described from
        public int[] Paragraphs = [];    // the paragraph of each block, -1 where there is none
        public int BlockCount;
        public int MappedAt = -1;        // the generation they were found in
        public SentCaret Sent;
        public bool CaretLeft;           // the view was scrolled away from the caret, whose block isn't described
        public RectF? Sought;            // where the caret's block, not described yet, was scrolled to
    }

    /// <summary>The document whose selection a held pointer is extending, or -1.</summary>
    public int Dragged { get; private set; } = -1;

    /// <summary>Goes up with each update: the blocks may be other elements.</summary>
    public int Generation => _generation;

    /// <summary>An update laid the elements out: the blocks are looked up again.</summary>
    public void Updated() => _generation++;

    /// <summary>
    /// Element <paramref name="root"/> is a document, its blocks described from <paramref name="shape"/> of it.
    /// </summary>
    public void Take(int root, DocumentState state, long shape)
    {
        if (!_documents.TryGetValue(root, out Document? document))
        {
            document = new Document(state);
            _documents.Add(root, document);
        }

        if (!ReferenceEquals(document.State, state) || document.Shape != shape)
        {
            document.MappedAt = -1;
        }

        document.State = state;
        document.Shape = shape;
    }

    /// <summary>Element <paramref name="root"/> is no document any more.</summary>
    public void Drop(int root) => _documents.Remove(root);

    /// <summary>The state of document <paramref name="root"/>, or null if it's none.</summary>
    public DocumentState? At(int root) => _documents.TryGetValue(root, out Document? document) ? document.State : null;

    /// <summary>The document <paramref name="node"/> is or is in, or -1.</summary>
    public int Above(int node)
    {
        for (; node >= 0; node = nodes[node].Parent)
        {
            if (nodes[node].Part == DocumentPart.Document)
            {
                return nodes[node].Disabled ? -1 : node;
            }
        }

        return -1;
    }

    /// <summary>What version of its text the blocks of <paramref name="root"/> were described from.</summary>
    public long ShapeOf(int root) => _documents[root].Shape;

    /// <summary>
    /// Whether <paramref name="root"/>'s blocks on screen were described from the document as it is now: a key handled
    /// before the render that follows an edit sees the old ones.
    /// </summary>
    public bool IsCurrent(int root) =>
        _documents.TryGetValue(root, out Document? document) && document.Shape == document.State.ShapeVersion;

    /// <summary>The paragraph of each block of <paramref name="root"/>, -1 where there is none.</summary>
    public ReadOnlySpan<int> Paragraphs(int root)
    {
        Document document = _documents[root];
        if (document.MappedAt != _generation)
        {
            FindParagraphs(root, document);
        }

        return document.Paragraphs.AsSpan(0, document.BlockCount);
    }

    /// <summary>
    /// Where a block is in the window: its paragraph, or where the section has it if it isn't described. False if it's
    /// in neither.
    /// </summary>
    public bool TryPlaceOf(int root, int block, out RectF place)
    {
        ReadOnlySpan<int> paragraphs = Paragraphs(root);
        place = default;
        if ((uint)block >= (uint)paragraphs.Length)
        {
            return false;
        }

        if (paragraphs[block] >= 0)
        {
            place = nodes[paragraphs[block]].Rect;
            return true;
        }

        return sections.RowCount(root) == paragraphs.Length && sections.TryPlaceOf(root, block, out place);
    }

    private void FindParagraphs(int root, Document document)
    {
        int count = document.State.BlockCount;
        if (document.Paragraphs.Length < count)
        {
            document.Paragraphs = new int[Math.Max(count, document.Paragraphs.Length * 2)];
        }

        document.Paragraphs.AsSpan(0, count).Fill(-1);
        for (int index = nodes.NextInPage(root, root); index >= 0; index = nodes.NextInPage(index, root))
        {
            ref Node node = ref nodes[index];
            if (node.Part == DocumentPart.Block && (uint)node.OptionIndex < (uint)count)
            {
                document.Paragraphs[node.OptionIndex] = index;
            }
        }

        document.BlockCount = count;
        document.MappedAt = _generation;
    }

    /// <summary>The paragraph of a block if its text is laid out, or -1.</summary>
    public int Paragraph(int root, int block)
    {
        ReadOnlySpan<int> paragraphs = Paragraphs(root);
        if ((uint)block >= (uint)paragraphs.Length)
        {
            return -1;
        }

        int paragraph = paragraphs[block];
        return paragraph >= 0 && nodes[paragraph].HasSentText && nodes[paragraph].TextLayout != null ? paragraph : -1;
    }

    /// <summary>
    /// Scrolls the document <paramref name="root"/> (or the scroller around it) so block <paramref name="block"/> sits
    /// at the top, as far as the scroll goes: for an outline that jumps to a heading. False if there is no such block.
    /// </summary>
    public bool ScrollToBlock(int root, int block)
    {
        if (!TryPlaceOf(root, block, out RectF bounds))
        {
            return false;
        }

        int scroller = scrollers.Above(root);
        if (scroller < 0)
        {
            return false;
        }

        float y = MathF.Max(0, bounds.Y - nodes[scroller].Rect.Y - nodes[scroller].Layout.Padding.Top);
        sender.Send(CompositorCommand.ScrollTo(scroller + 1, float.NaN, y, ScrollToMode.Animate, sender.Now));
        return true;
    }

    /// <summary>
    /// An index of the text, in <paramref name="block"/>, as one of what its paragraph shows: the composition sits at
    /// the caret.
    /// </summary>
    public static int ToDisplay(DocumentState document, int block, int index)
    {
        int local = index - document.BlockStart(block);
        return index > document.Caret ? local + Composing(document, block) : local;
    }

    /// <summary>
    /// How many characters an input method composes in <paramref name="block"/>: its paragraph shows them at the caret.
    /// </summary>
    public static int Composing(DocumentState document, int block) =>
        !document.Preedit.IsEmpty && document.BlockOf(document.Caret) == block ? document.Preedit.Length : 0;

    private int FromDisplay(DocumentState document, int block, int paragraph, int display)
    {
        int start = document.BlockStart(block);
        if (nodes[paragraph].ShowsPlaceholder)
        {
            return start;
        }

        int pre = Composing(document, block);
        int caret = document.Caret - start;
        if (pre == 0 || display <= caret)
        {
            return Math.Min(start + display, document.BlockEnd(block));
        }

        return display <= caret + pre ? document.Caret : Math.Min(start + display - pre, document.BlockEnd(block));
    }

    private int DisplayCaret(DocumentState document, int block, int paragraph)
    {
        if (nodes[paragraph].ShowsPlaceholder)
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
    public void Sync(int root, bool focused)
    {
        if (!nodes[root].Alive || !IsCurrent(root))
        {
            return;
        }

        DocumentState document = _documents[root].State;
        int selectionStart = document.SelectionStart;
        int selectionEnd = document.SelectionEnd;
        bool selecting = focused && selectionEnd > selectionStart && document.Preedit.IsEmpty;
        ReadOnlySpan<int> paragraphs = Paragraphs(root);
        for (int block = 0; block < paragraphs.Length; block++)
        {
            int paragraph = paragraphs[block];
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
                marks.Select(paragraph, from, to, runsOn: selectionEnd > end); // into the next block
            }
            else
            {
                marks.Select(paragraph, 0, 0, runsOn: false);
            }
        }

        if (!focused)
        {
            return;
        }

        int caretBlock = document.BlockOf(document.Caret);
        int caretParagraph = Paragraph(root, caretBlock);
        if (caretParagraph < 0)
        {
            SeekCaret(root, document, caretBlock);
            return;
        }

        ref Node para = ref nodes[caretParagraph];
        TextLayout layout = nodes[caretParagraph].TextLayout!;
        Vector4 box = para.SentTextBox;
        int caret = DisplayCaret(document, caretBlock, caretParagraph);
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
        Document known = _documents[root];
        ref SentCaret sent = ref known.Sent;
        // Scrolled back to a caret that was left where it is: it's drawn again, and the view isn't moved.
        bool cameBack = known.CaretLeft && sent.Version == document.Version;
        known.CaretLeft = false;
        known.Sought = null;
        if (sent.Shown
            && _caretParagraph == caretParagraph
            && sent.Version == document.Version
            && sent.TextVersion == para.TextVersion
            && sent.Place == caretRect
            && sent.Box == box)
        {
            return;
        }

        // Also restarts the blink.
        sender.Send(CompositorCommand.Caret(caretParagraph + 1, caretRect.X, caretRect.Y, caretRect.Z, sender.Now));
        sender.Send(CompositorCommand.ClearDecorations(caretParagraph + 1, sender.Now));
        if (!document.Preedit.IsEmpty)
        {
            int at = document.Caret - document.BlockStart(caretBlock);
            marks.Decorate(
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
        if (!cameBack && (!sent.Shown || sent.Place != caretRect || _caretParagraph != caretParagraph))
        {
            float x = para.SentRect.X + caretRect.X;
            float y = para.SentRect.Y + caretRect.Y;
            scrollers.Show(root, new RectF(x - 4, y - 4, 8, lineHeight + 8));
        }

        sent.Shown = true;
        sent.Place = caretRect;
        sent.InputAnchor = caretRect;
        if (!document.Preedit.IsEmpty)
        {
            int start = document.Caret - document.BlockStart(caretBlock);
            sent.InputAnchor = Marks.CaretPlace(layout, start, box.X, box.Y + offsetY, box.Z);
        }

        sent.Version = document.Version;
        sent.TextVersion = para.TextVersion;
        sent.Box = box;
        _caretParagraph = caretParagraph;
    }

    // The caret is in a block that isn't described. Moved there, the view goes to where the block is, near enough to
    // have it described; scrolled away from, the view stays.
    private void SeekCaret(int root, DocumentState document, int block)
    {
        if (!TryPlaceOf(root, block, out RectF place))
        {
            return;
        }

        Document known = _documents[root];
        bool moved = !known.Sent.Shown || known.Sent.Version != document.Version;
        _caretParagraph = -1;
        if (!moved && known.Sought == null)
        {
            known.CaretLeft = true;
            return;
        }

        // Again as the rows on the way are laid out and it turns out to be elsewhere.
        if (moved || known.Sought != place)
        {
            scrollers.JumpTo(root, place);
        }

        known.CaretLeft = false;
        known.Sought = place;
        known.Sent.Shown = true;
        known.Sent.Version = document.Version;
    }

    /// <summary>The focus went from <paramref name="root"/> into a menu: its caret goes, its selection stays.</summary>
    public void Parked(int root)
    {
        HideCaret(root, decorations: false);
    }

    /// <summary>The focus left <paramref name="root"/>: its caret, its underline and its selection go.</summary>
    public void Blurred(int root)
    {
        HideCaret(root, decorations: true);
        Sync(root, focused: false);
    }

    private void HideCaret(int root, bool decorations)
    {
        if (_caretParagraph >= 0 && nodes[_caretParagraph].Alive)
        {
            sender.Send(CompositorCommand.Caret(_caretParagraph + 1, 0, 0, 0, sender.Now));
            if (decorations)
            {
                sender.Send(CompositorCommand.ClearDecorations(_caretParagraph + 1, sender.Now));
            }
        }

        Document known = _documents[root];
        known.Sent.Shown = false; // all of it is sent again if the focus comes back
        known.CaretLeft = false;
        known.Sought = null;
        _caretParagraph = -1;
        _stickyX = float.NaN;
        if (Dragged == root)
        {
            Dragged = -1;
        }
    }

    /// <summary>
    /// Where the input method's window goes for <paramref name="root"/>, which has the focus: the composition's start,
    /// else the caret, its line across the editor.
    /// </summary>
    public bool InputArea(int root, PresentationSnapshot? snapshot, out RectF area, out float caretX)
    {
        area = default;
        caretX = 0;
        if (!_documents[root].Sent.Shown || _caretParagraph < 0 || !nodes[_caretParagraph].Alive)
        {
            return false;
        }

        ref Node para = ref nodes[_caretParagraph];
        RectF rect = snapshot != null && snapshot.TryGetBounds(_caretParagraph + 1, out RectF presented)
            ? presented
            : para.SentRect;
        (area, caretX) = _documents[root].Sent.InputArea(rect);
        return true;
    }

    /// <summary>
    /// The line of the caret of document <paramref name="root"/>, <paramref name="back"/> characters before it in the
    /// caret's block, where it is laid out; false while that block isn't described.
    /// </summary>
    public bool CaretLine(int root, int back, out RectF line)
    {
        line = default;
        if (!IsCurrent(root))
        {
            return false;
        }

        DocumentState document = _documents[root].State;
        int block = document.BlockOf(document.Caret);
        int paragraph = Paragraph(root, block);
        if (paragraph < 0 || nodes[paragraph].TextLayout is not { } layout)
        {
            return false;
        }

        ref Node para = ref nodes[paragraph];
        Vector4 box = para.SentTextBox;
        int at = para.ShowsPlaceholder ? 0 : Math.Max(0, document.Caret - document.BlockStart(block) - back);
        Vector3 place = Marks.CaretPlace(layout, at, box.X, box.Y + layout.PlaceOffsetY(box.W), box.Z);
        line = new RectF(para.SentRect.X + place.X, para.SentRect.Y + place.Y, 0, place.Z);
        return true;
    }

    // The presented offset of root's blocks from where they were laid out (scrolling, a moving window).
    private Vector2 Shift(int root, PresentationSnapshot? snapshot)
    {
        if (snapshot == null || !snapshot.TryGetBounds(root + 1, out RectF presented))
        {
            return default;
        }

        Vector2 shift = new(presented.X - nodes[root].SentRect.X, presented.Y - nodes[root].SentRect.Y);
        if (nodes[root].Layout.Scroll != ScrollMode.None && snapshot.TryGetScrollOffset(root + 1, out Vector2 scroll))
        {
            shift -= scroll;
        }

        return shift;
    }

    /// <summary>
    /// The index of the text nearest a window point: the block whose paragraph is nearest it up and down, then the
    /// nearest place in that block's line.
    /// </summary>
    public int IndexAt(int root, float x, float y, PresentationSnapshot? snapshot)
    {
        DocumentState document = _documents[root].State;
        if (!IsCurrent(root))
        {
            return document.Caret;
        }

        ReadOnlySpan<int> paragraphs = Paragraphs(root);
        Vector2 shift = Shift(root, snapshot);
        x -= shift.X;
        y -= shift.Y;
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int block = 0; block < paragraphs.Length; block++)
        {
            int paragraph = paragraphs[block];
            if (paragraph < 0 || !nodes[paragraph].HasSentText)
            {
                continue;
            }

            RectF bounds = nodes[paragraph].SentRect;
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

        return IndexInBlock(document, best, paragraphs[best], x, y);
    }

    // x and y in layout coordinates (unshifted).
    private int IndexInBlock(DocumentState document, int block, int paragraph, float x, float y)
    {
        ref Node node = ref nodes[paragraph];
        TextLayout layout = nodes[paragraph].TextLayout!;
        Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        float localX = x - node.SentRect.X - box.X;
        float localY = y - node.SentRect.Y - box.Y - dy;
        int line = layout.LineAt(localY);
        int display = layout.HitTestLine(line, localX - layout.AlignOffset(line, box.Z));
        return FromDisplay(document, block, paragraph, display);
    }

    /// <summary>
    /// A press in <paramref name="root"/>, which has the focus: puts the caret there, or selects a word or a block for
    /// the second and third. Holding it goes on in <see cref="Drag"/>.
    /// </summary>
    public DocumentNews Press(
        int root,
        float x,
        float y,
        int clicks,
        KeyModifiers modifiers,
        PresentationSnapshot? snapshot)
    {
        DocumentState document = _documents[root].State;
        int version = document.Version;
        var news = DocumentNews.None;
        int index = IndexAt(root, x, y, snapshot);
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
            bool follows = ctrl && nodes[root].HasLinkMessage && document.FireFollow(index);
            Dragged = follows ? -1 : root;
            if (follows)
            {
                news = DocumentNews.Linked;
            }
        }

        return news | Moved(root, document, version, focused: true);
    }

    /// <summary>
    /// The pointer held since a press moved: the selection of <see cref="Dragged"/> goes to it. False if that document
    /// has gone.
    /// </summary>
    public bool Drag(float x, float y, PresentationSnapshot? snapshot, bool focused, out DocumentNews news)
    {
        news = DocumentNews.None;
        int root = Dragged;
        if (!nodes[root].Alive || At(root) is not { } document)
        {
            Dragged = -1;
            return false;
        }

        int version = document.Version;
        document.MoveTo(IndexAt(root, x, y, snapshot), extend: true);
        news = Moved(root, document, version, focused);
        return true;
    }

    /// <summary>The pointer was let go.</summary>
    public void Release() => Dragged = -1;

    /// <summary>Puts the caret at <paramref name="index"/> of <paramref name="root"/>, which has the focus.</summary>
    public DocumentNews MoveCaret(int root, int index)
    {
        DocumentState document = _documents[root].State;
        int version = document.Version;
        document.MoveTo(index);
        return Moved(root, document, version, focused: true);
    }

    /// <summary>
    /// Pastes <paramref name="text"/> at a window point in <paramref name="root"/>, which has the focus.
    /// </summary>
    public DocumentAnswer PasteAt(
        int root,
        float x,
        float y,
        PresentationSnapshot? snapshot,
        ReadOnlySpan<char> text)
    {
        DocumentState document = _documents[root].State;
        int version = document.Version;
        long shape = document.ShapeVersion;
        document.MoveTo(IndexAt(root, x, y, snapshot), extend: false);
        document.Paste(text);
        return Done(root, document, version, shape, vertical: false);
    }

    // After the caret moved and nothing else: it is shown there.
    private DocumentNews Moved(int root, DocumentState document, int version, bool focused)
    {
        _stickyX = float.NaN;
        Sync(root, focused);
        return document.Version != version ? DocumentNews.Changed : DocumentNews.None;
    }

    /// <summary>Text typed or composed in <paramref name="root"/>, which has the focus.</summary>
    public DocumentAnswer Type(int root, in PlatformEvent input)
    {
        DocumentState document = _documents[root].State;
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
            return default;
        }

        return Done(root, document, version, shape, vertical: false);
    }

    /// <summary>A key in <paramref name="root"/>, which has the focus.</summary>
    public DocumentAnswer Key(int root, in PlatformEvent input, ITextInputHost? host)
    {
        DocumentState document = _documents[root].State;
        bool shift = (input.Modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (input.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        bool alt = (input.Modifiers & KeyModifiers.Alt) != 0;
        int version = document.Version;
        long shape = document.ShapeVersion;
        bool vertical = false;
        if (document.FireKey(input.Key, input.Modifiers, nodes[root].HasLinkMessage))
        {
            DocumentNews linked = document.TakeLinkSent() ? DocumentNews.Linked : DocumentNews.None;
            DocumentAnswer done = Done(root, document, version, shape, vertical);
            return done with { News = done.News | linked };
        }

        switch (input.Key)
        {
            case Keys.Left:
            case Keys.Right:
                MoveAcross(root, document, input.Key == Keys.Right, ctrl, shift);
                break;
            case Keys.Home:
            case Keys.End:
                MoveToLineEdge(root, document, input.Key == Keys.Home, ctrl, shift);
                break;
            case Keys.Up:
            case Keys.Down:
                Vertical(root, document, input.Key == Keys.Up, shift);
                vertical = true;
                break;
            case Keys.PageUp:
            case Keys.PageDown:
                if (ctrl)
                {
                    return default; // Ctrl+PageUp and PageDown are the app's (tabs)
                }

                Page(root, document, input.Key == Keys.PageUp, shift);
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
                    return default; // Ctrl+Enter is the app's (send)
                }

                document.Insert("\n");
                break;
            case Keys.Escape:
                return new DocumentAnswer(EditResult.None, DocumentNews.Left);
            case Keys.Tab:
                return default; // moves the focus
            case 'a' when ctrl:
                document.SelectAll();
                break;
            case 'c' when ctrl:
            case 'x' when ctrl:
                CopyOrCut(document, host, cut: input.Key == 'x');
                break;
            case 'v' when ctrl:
                if (!PasteFrom(document, host, plain: shift))
                {
                    return default; // files or a picture, say: the page's own paste may take them
                }

                break;
            default:
                if (ctrl || alt || (input.Key & (1 << 30)) != 0)
                {
                    return default;
                }

                return new DocumentAnswer(EditResult.Handled, DocumentNews.None);
        }

        return Done(root, document, version, shape, vertical);
    }

    // Left and Right move the caret back and on in reading order, so the other way on a right-to-left line; with Ctrl
    // a word at a time.
    private void MoveAcross(int root, DocumentState document, bool right, bool ctrl, bool shift)
    {
        bool forward = right;
        int block = document.BlockOf(document.Caret);
        int paragraph = IsCurrent(root) ? Paragraph(root, block) : -1;
        if (paragraph >= 0
            && nodes[paragraph].TextLayout is { LineCount: > 0 } bidi
            && bidi.Lines[bidi.LineOf(DisplayCaret(document, block, paragraph))].Rtl)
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
    }

    // Home and End go to the start or end of the line on screen, the block's when it isn't laid out, and with Ctrl
    // the document's.
    private void MoveToLineEdge(int root, DocumentState document, bool home, bool ctrl, bool shift)
    {
        int block = document.BlockOf(document.Caret);
        int paragraph = ctrl || !IsCurrent(root) ? -1 : Paragraph(root, block);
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

            return;
        }

        TextLayout layout = nodes[paragraph].TextLayout!;
        TextLine line = layout.Lines[layout.LineOf(DisplayCaret(document, block, paragraph))];
        int to = FromDisplay(document, block, paragraph, home ? line.CharStart : line.CharEnd);
        // A line ending in a line break: End stops before it.
        if (!home
            && to > document.BlockStart(block)
            && to <= document.BlockEnd(block)
            && document.Text[to - 1] == DocumentState.LineBreak
            && to - 1 >= FromDisplay(document, block, paragraph, line.CharStart))
        {
            to--;
        }

        document.MoveTo(to, shift);
    }

    // The selection on the clipboard as text and as HTML, and taken out of the document for a cut, once the clipboard
    // has it: a cut it refused would lose the text.
    private static void CopyOrCut(DocumentState document, ITextInputHost? host, bool cut)
    {
        if (!document.HasSelection || host == null)
        {
            return;
        }

        bool copied = host.SetClipboard(document.SelectedText(), document.SelectedHtml());
        if (cut && copied)
        {
            document.DeleteBackward();
        }
    }

    // The clipboard's HTML if the document takes it, else its text; Shift pastes the text alone. False with neither.
    private bool PasteFrom(DocumentState document, ITextInputHost? host, bool plain)
    {
        if (host == null)
        {
            return false;
        }

        int html = plain ? 0 : host.GetClipboardHtml(ref _clipboardHtml);
        if (html > 0 && document.FirePasteHtml(new string(_clipboardHtml, 0, html)))
        {
            return true;
        }

        int length = host.GetClipboardText(ref _clipboard);
        if (length > 0)
        {
            document.Paste(_clipboard.AsSpan(0, length));
        }

        return length > 0;
    }

    // After an edit or a key: the caret is shown where it is now, unless a render is to come.
    private DocumentAnswer Done(int root, DocumentState document, int version, long shape, bool vertical)
    {
        if (!vertical)
        {
            _stickyX = float.NaN;
        }

        DocumentNews news = document.Version != version ? DocumentNews.Changed : DocumentNews.None;
        if (document.ShapeVersion != shape)
        {
            return new DocumentAnswer(EditResult.TextChanged, news);
        }

        Sync(root, focused: true);
        return new DocumentAnswer(EditResult.Handled, news);
    }

    // Up and Down: the line above or below at the same x (kept across short lines), into the next block.
    private void Vertical(int root, DocumentState document, bool up, bool extend)
    {
        int block = document.BlockOf(document.Caret);
        int paragraph = IsCurrent(root) ? Paragraph(root, block) : -1;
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

        TextLayout layout = nodes[paragraph].TextLayout!;
        Vector4 box = nodes[paragraph].SentTextBox;
        int caret = DisplayCaret(document, block, paragraph);
        int line = layout.LineOf(caret);
        if (float.IsNaN(_stickyX))
        {
            float left = nodes[paragraph].SentRect.X + box.X;
            _stickyX = left + layout.CaretX(caret, line) + layout.AlignOffset(line, box.Z);
        }

        int target = line + (up ? -1 : 1);
        if (target >= 0 && target < layout.LineCount)
        {
            float targetX = _stickyX - nodes[paragraph].SentRect.X - box.X - layout.AlignOffset(target, box.Z);
            int shown = layout.HitTestLine(target, targetX);
            document.MoveTo(FromDisplay(document, block, paragraph, shown), extend);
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

        int nextParagraph = Paragraph(root, nextBlock);
        if (nextParagraph < 0)
        {
            document.MoveTo(document.BlockStart(nextBlock), extend);
            return;
        }

        TextLayout next = nodes[nextParagraph].TextLayout!;
        Vector4 nextBox = nodes[nextParagraph].SentTextBox;
        int nextLine = up ? next.LineCount - 1 : 0;
        float nextX = _stickyX - nodes[nextParagraph].SentRect.X - nextBox.X - next.AlignOffset(nextLine, nextBox.Z);
        int display = next.HitTestLine(nextLine, nextX);
        document.MoveTo(FromDisplay(document, nextBlock, nextParagraph, display), extend);
    }

    // Page Up and Down: a viewport's height up or down, at the same x.
    private void Page(int root, DocumentState document, bool up, bool extend)
    {
        int block = document.BlockOf(document.Caret);
        int paragraph = IsCurrent(root) ? Paragraph(root, block) : -1;
        float page = MathF.Max(40, nodes[root].Rect.Height - 40);
        if (paragraph < 0)
        {
            int to = up ? 0 : document.Length;
            if (IsCurrent(root) && TryPlaceOf(root, block, out RectF place))
            {
                // Scrolled away from: a page from the caret's block, to the start of the one there.
                int there = sections.RowAt(root, place.Y + (up ? -page : page));
                to = there == block ? to : document.BlockStart(there);
            }

            document.MoveTo(to, extend);
            return;
        }

        Vector3 caret = _documents[root].Sent is { Shown: true } sent ? sent.Place : default;
        float x = nodes[paragraph].SentRect.X + caret.X;
        float y = nodes[paragraph].SentRect.Y + caret.Y + (caret.Z / 2) + (up ? -page : page);
        if (float.IsNaN(_stickyX))
        {
            _stickyX = x;
        }

        int index = IndexAt(root, _stickyX, y, null);
        // A page that moves nothing goes to the start or end of the text.
        if (index == document.Caret)
        {
            index = up ? 0 : document.Length;
        }

        document.MoveTo(index, extend);
    }

    /// <summary>
    /// What a screen reader reads: the text, a line break as a new line (one character, so offsets are the same).
    /// </summary>
    public static string Value(DocumentState document) =>
        document.Text.ToString().Replace(DocumentState.LineBreak, '\n');

    /// <summary>The runs that have marks, in order.</summary>
    public static List<TextAttributeRun> Runs(DocumentState document)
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

    /// <summary>The span that shows the character at <paramref name="index"/>, or -1.</summary>
    public int SpanAt(int root, int index)
    {
        DocumentState document = _documents[root].State;
        int block = document.BlockOf(index);
        ReadOnlySpan<int> paragraphs = Paragraphs(root);
        if ((uint)block >= (uint)paragraphs.Length || paragraphs[block] < 0)
        {
            return -1;
        }

        int paragraph = paragraphs[block];

        int display = ToDisplay(document, block, index);
        for (int child = nodes[paragraph].FirstChild; child >= 0; child = nodes[child].NextSibling)
        {
            if (nodes[child].IsSpan && display >= nodes[child].SpanStart && display < nodes[child].SpanEnd)
            {
                return child;
            }
        }

        return -1;
    }

    /// <summary>
    /// Follows the link that <paramref name="span"/> of <paramref name="root"/> shows, as Ctrl+click on it does. False
    /// if it shows none.
    /// </summary>
    public bool FollowSpan(int root, int span)
    {
        int block = Paragraphs(root).IndexOf(nodes[span].Parent);
        if (block < 0)
        {
            return false;
        }

        DocumentState document = _documents[root].State;
        return document.FireFollow(FromDisplay(document, block, nodes[span].Parent, nodes[span].SpanStart));
    }
}
