using System.Numerics;
using System.Text;
using CushtyUI.Compositing;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

/// <summary>
/// Where an end of the selection whose text left the tree stands to the text still in it: a row scrolled off the top is
/// before the rows still shown. Unknown when nothing it was next to stayed, as after a jump of a screen or more.
/// </summary>
internal enum EndSide : byte
{
    Unknown,
    Before,
    After,
}

/// <summary>
/// The selection of a page's own text: the labels and paragraphs of a Selectable() element, in the page's order, take
/// one selection between an anchor and a focus, each a text and an index in it. Each text it covers has its part marked
/// on its own visual, so changing the selection re-renders nothing. An end whose text left the tree, a reader's row
/// scrolled away, is kept, and taken up again when its text is back.
/// </summary>
internal sealed class PageSelection(Nodes nodes, Marks marks)
{
    private enum By : byte
    {
        Character,
        Word,
        Paragraph,
    }

    // One end of it. Away is its text gone from the tree: it's kept then as the keys from its text up to the
    // selection's root, the text's own first.
    private sealed class End
    {
        public int Node = -1;
        public int Index;
        public long[] Keys = new long[8];
        public int Depth;
        public EndSide Side;

        public bool Away => Node < 0;
    }

    private readonly End _anchor = new();
    private readonly End _focus = new();

    // Whether the anchor came first when both ends were last in the tree: which side of what's shown an end that
    // leaves lies on while the other stays, as a jump of a screen leaves no row in between to say.
    private bool _anchorFirst = true;
    private By _by;

    // What a double or triple click selected: a word, or a text from its first piece to its last. -1 for nothing.
    private ((int Node, int Index) Start, (int Node, int Index) End) _clicked = ((-1, 0), (-1, 0));
    private float _stickyX = float.NaN; // Up and Down keep the caret's first x across short lines
    private HashSet<int> _marked = [];  // the texts that have a part of it
    private HashSet<int> _covered = [];

    /// <summary>The Selectable() element it's in, or -1 for no selection.</summary>
    public int Root { get; private set; } = -1;

    /// <summary>It is being dragged out with the pointer,</summary>
    public bool Dragging { get; private set; }

    /// <summary>which was last here, in the window.</summary>
    public Vector2 Pointer { get; private set; }

    /// <summary>Where it began, and where it goes to: a text, -1 for one not in the tree, and an index in it.</summary>
    public (int Node, int Index) Anchor => (_anchor.Node, _anchor.Index);

    /// <inheritdoc cref="Anchor"/>
    public (int Node, int Index) Focus => (_focus.Node, _focus.Index);

    /// <summary>Some text is selected.</summary>
    public bool HasText => Ends(out (int, int) start, out (int, int) end) && start != end;

    /// <summary>Where what is being removed from the tree stood to what is kept, for an end inside it.</summary>
    public EndSide GoneSide { get; set; }

    // Which texts ------------------------------------------------------------------------------------------

    private bool IsText(int index)
    {
        ref Node node = ref nodes[index];
        return node.Alive
            && node.HasText
            && !node.ShowsPlaceholder
            && node.Field == null
            && node.Part != DocumentPart.Block
            && node.Role != Role.Decoration // drawn, not text: a list's number, as a browser's ::marker
            && node.TextLayout != null;
    }

    private ReadOnlySpan<char> TextOf(int node) => nodes[node].TextLayout!.Text;

    /// <summary>
    /// The outermost Selectable() element at or above <paramref name="node"/>, so a paragraph marked Selectable() in a
    /// Selectable() reader selects on into the next as the reader does, wherever the press lands; -1 for none, as
    /// inside a text field.
    /// </summary>
    public int RootOf(int node)
    {
        int root = -1;
        for (; node >= 0; node = nodes[node].Parent)
        {
            if (nodes[node].Field != null || nodes[node].Part == DocumentPart.Document)
            {
                return root;
            }

            if (nodes[node].Selectable)
            {
                root = node;
            }

            // A popup isn't part of the text it's described in (a menu inside a Selectable() view).
            if (nodes[node].Overlay)
            {
                return root;
            }
        }

        return root;
    }

    // The text after node in root, or the first for -1; -1 for none.
    private int NextText(int node, int root)
    {
        for (node = node < 0 ? root : nodes.NextInPage(node, root); node >= 0; node = nodes.NextInPage(node, root))
        {
            if (IsText(node))
            {
                return node;
            }
        }

        return -1;
    }

    // The text before node in root, or the last for -1; -1 for none.
    private int PreviousText(int node, int root)
    {
        int previous = -1;
        for (int text = NextText(-1, root); text >= 0 && text != node; text = NextText(text, root))
        {
            previous = text;
        }

        return previous;
    }

    // Is the first of two places at or before the second in the page's order?
    private bool Before((int Node, int Index) first, (int Node, int Index) second)
    {
        if (first.Node == second.Node)
        {
            return first.Index <= second.Index;
        }

        for (int text = NextText(-1, Root); text >= 0; text = NextText(text, Root))
        {
            if (text == first.Node || text == second.Node)
            {
                return text == first.Node;
            }
        }

        return true;
    }

    // Its ends in the page's order, as far as its text is in the tree: an end whose text left stands at the first or
    // last text on its side, and two that left to either side take all of it. False when none of it is in the tree.
    private bool Ends(out (int Node, int Index) start, out (int Node, int Index) end)
    {
        (start, end) = ((-1, 0), (-1, 0));
        if (Root < 0)
        {
            return false;
        }

        if (!_anchor.Away && !_focus.Away)
        {
            _anchorFirst = Before(Anchor, Focus);
            (start, end) = _anchorFirst ? (Anchor, Focus) : (Focus, Anchor);
            return true;
        }

        bool across = (_anchor.Side, _focus.Side)
            is (EndSide.Before, EndSide.After) or (EndSide.After, EndSide.Before);
        if (_anchor.Away && _focus.Away && !across)
        {
            return false;
        }

        int first = NextText(-1, Root);
        if (first < 0)
        {
            return false;
        }

        int last = PreviousText(-1, Root);
        (start, end) = ((first, 0), (last, TextOf(last).Length));
        // An end that's gone lies past what's shown on its side of one that's here, as they last stood.
        if (!_anchor.Away)
        {
            (start, end) = _anchorFirst ? (Anchor, end) : (start, Anchor);
        }
        else if (!_focus.Away)
        {
            (start, end) = _anchorFirst ? (start, Focus) : (Focus, end);
        }

        return true;
    }

    // What of text is selected, given where the selection starts and ends.
    private (int From, int To) PartOf(int text, (int Node, int Index) start, (int Node, int Index) end)
    {
        int length = TextOf(text).Length;
        return (
            text == start.Node ? Math.Clamp(start.Index, 0, length) : 0,
            text == end.Node ? Math.Clamp(end.Index, 0, length) : length);
    }

    /// <summary>
    /// Whether the focus is at the start of what text <paramref name="index"/> has selected, which is from
    /// <paramref name="from"/>: it was selected backwards.
    /// </summary>
    public bool FocusIsFirstIn(int index, int from) =>
        index == _focus.Node
        && _focus.Index <= from
        && !(index == _anchor.Node && _anchor.Index < _focus.Index);

    // What is selected -------------------------------------------------------------------------------------

    /// <summary>
    /// What is selected into <paramref name="buffer"/>, labels and paragraphs on separate lines; returns its length.
    /// </summary>
    public int Copy(ref char[] buffer)
    {
        if (!Ends(out (int Node, int Index) start, out (int Node, int Index) end) || start == end)
        {
            return 0;
        }

        int length = 0;
        for (int text = start.Node; text >= 0; text = text == end.Node ? -1 : NextText(text, Root))
        {
            (int from, int to) = PartOf(text, start, end);
            int need = length + 1 + Math.Max(0, to - from);
            if (buffer.Length < need)
            {
                Array.Resize(ref buffer, Math.Max(need, buffer.Length * 2));
            }

            if (text != start.Node)
            {
                buffer[length++] = '\n';
            }

            if (to > from)
            {
                TextOf(text)[from..to].CopyTo(buffer.AsSpan(length));
                length += to - from;
            }
        }

        return length;
    }

    /// <summary>
    /// What is selected as HTML: a paragraph for each label or paragraph, or for all the pieces of one text, with bold
    /// and italic from the four default fonts, and underline and strikethrough from spans' decorations. "" when nothing
    /// is selected.
    /// </summary>
    public string Html()
    {
        if (!Ends(out (int Node, int Index) start, out (int Node, int Index) end) || start == end)
        {
            return "";
        }

        var html = new StringBuilder("<p>");
        for (int text = start.Node; text >= 0;)
        {
            (int from, int to) = PartOf(text, start, end);
            AppendRuns(html, text, from, to);
            int next = text == end.Node ? -1 : NextText(text, Root);
            if (next >= 0)
            {
                html.Append(nodes.NextPiece(text) == next ? "<br>" : "</p><p>");
            }

            text = next;
        }

        return html.Append("</p>").ToString();
    }

    private void AppendRuns(StringBuilder html, int text, int from, int to)
    {
        TextLayout layout = nodes[text].TextLayout!;
        ReadOnlySpan<char> characters = layout.Text;
        ReadOnlySpan<TextRun> runs = layout.Runs;
        if (runs.IsEmpty)
        {
            TextHtml.Append(html, characters[from..to], layout.Style.Font, TextDecoration.None);
            return;
        }

        int span = nodes[text].FirstChild;
        int runStart = 0;
        foreach (TextRun run in runs)
        {
            while (span >= 0 && !nodes[span].IsSpan)
            {
                span = nodes[span].NextSibling;
            }

            TextDecoration decoration = span >= 0 ? nodes[span].Decoration : TextDecoration.None;
            int start = Math.Max(from, runStart);
            int end = Math.Min(to, run.End);
            if (end > start)
            {
                TextHtml.Append(html, characters[start..end], run.Font, decoration);
            }

            runStart = run.End;
            span = span >= 0 ? nodes[span].NextSibling : -1;
        }
    }

    // As the page changes ----------------------------------------------------------------------------------

    /// <summary>Nothing is selected any more.</summary>
    public void Clear()
    {
        if (Root < 0 && _marked.Count == 0)
        {
            return;
        }

        Root = _anchor.Node = _focus.Node = _clicked.Start.Node = -1;
        Dragging = false;
        Show();
    }

    /// <summary>Whether an end of it is <paramref name="node"/> or inside it.</summary>
    public bool HasEndIn(int node) => Root >= 0 && (IsIn(_anchor, node) || IsIn(_focus, node));

    private bool IsIn(End end, int node) => !end.Away && nodes.IsInside(end.Node, node);

    /// <summary>
    /// Element <paramref name="node"/> is going, its parents still in their places: an end in it is kept, to come back
    /// to.
    /// </summary>
    public void Leave(int node)
    {
        if (Root < 0)
        {
            return;
        }

        if (node == _clicked.Start.Node || node == _clicked.End.Node)
        {
            _clicked.Start.Node = -1;
        }

        if (node == _anchor.Node)
        {
            PutAway(_anchor, other: _focus, isFirst: _anchorFirst);
        }

        if (node == _focus.Node)
        {
            PutAway(_focus, other: _anchor, isFirst: !_anchorFirst);
        }
    }

    private void PutAway(End end, End other, bool isFirst)
    {
        bool otherStays = !other.Away && other.Node != end.Node;
        EndSide byOrder = isFirst ? EndSide.Before : EndSide.After;
        end.Side = otherStays ? byOrder : GoneSide;
        end.Depth = KeysUpToRoot(end.Node, ref end.Keys);
        end.Node = -1;
    }

    // The keys from node up to the selection's root, node's first; -1 when it isn't inside the root.
    private int KeysUpToRoot(int node, ref long[] keys)
    {
        int depth = 0;
        for (; node >= 0 && node != Root; node = nodes[node].Parent)
        {
            if (depth == keys.Length)
            {
                Array.Resize(ref keys, depth * 2);
            }

            keys[depth++] = nodes[node].Key;
        }

        return node == Root ? depth : -1;
    }

    /// <summary>
    /// After an update: it goes if its element or its ends did, an end whose text came back is taken up again, and
    /// what changed is drawn.
    /// </summary>
    public void Refresh()
    {
        if (Root < 0)
        {
            return;
        }

        bool stays = nodes[Root].Alive && nodes[Root].Selectable && TakeUp(_anchor) && TakeUp(_focus);
        if (stays)
        {
            Show();
        }
        else
        {
            Clear();
        }
    }

    // Finds an end's text if it's back. False when there's nothing left of the end to find.
    private bool TakeUp(End end)
    {
        if (end.Away)
        {
            end.Node = TextByKeys(end.Keys, end.Depth);
        }

        if (end.Away)
        {
            return end.Depth > 0;
        }

        if (!IsText(end.Node) || !nodes.IsInside(end.Node, Root))
        {
            return false;
        }

        end.Index = Math.Clamp(end.Index, 0, TextOf(end.Node).Length);
        return true;
    }

    // The text the keys lead to from the selection's root, or -1 while it isn't in the tree.
    private int TextByKeys(long[] keys, int depth)
    {
        if (depth <= 0)
        {
            return -1;
        }

        int node = Root;
        for (int level = depth - 1; level >= 0; level--)
        {
            node = nodes.Find(node, keys[level]);
            if (node < 0 || !nodes[node].Alive)
            {
                return -1;
            }
        }

        return IsText(node) ? node : -1;
    }

    // Marks each text with the part it has of the selection; only those whose part changed are sent.
    private void Show()
    {
        _covered.Clear();
        if (Ends(out (int Node, int Index) start, out (int Node, int Index) end))
        {
            for (int text = start.Node; text >= 0; text = text == end.Node ? -1 : NextText(text, Root))
            {
                (int from, int to) = PartOf(text, start, end);
                bool runsOn = text != end.Node;
                // A text the selection runs through with no characters selected still shows the line break.
                if (to > from || runsOn)
                {
                    marks.Select(text, from, to, runsOn);
                    _covered.Add(text);
                }
            }
        }

        foreach (int text in _marked)
        {
            if (nodes[text].Alive && !_covered.Contains(text))
            {
                marks.Select(text, 0, 0, runsOn: false);
            }
        }

        (_marked, _covered) = (_covered, _marked);
    }

    // The pointer ------------------------------------------------------------------------------------------

    /// <summary>
    /// A press in <paramref name="root"/>, a Selectable() element, places the selection in the nearest text: a double
    /// click selects a word, a triple click a paragraph, and <paramref name="extend"/> extends what is selected there.
    /// Dragging then extends it. False, with nothing selected, when there's no text.
    /// </summary>
    public bool Press(int root, float x, float y, int clicks, bool extend, PresentationSnapshot? snapshot)
    {
        (int Node, int Index) hit = TextAt(root, x, y, snapshot);
        if (hit.Node < 0)
        {
            Clear();
            return false;
        }

        extend &= Root == root;
        Root = root;
        _stickyX = float.NaN;
        Dragging = true;
        Pointer = new Vector2(x, y);
        if (extend)
        {
            _by = By.Character;
            (_focus.Node, _focus.Index) = hit;
        }
        else
        {
            _by = clicks switch
            {
                >= 3 => By.Paragraph,
                2 => By.Word,
                _ => By.Character,
            };
            _clicked = Around(hit);
            Select(_clicked.Start, _clicked.End);
        }

        Show();
        return true;
    }

    /// <summary>The held pointer moved: the selection it's dragging out, if any, extends to it.</summary>
    public bool Drag(float x, float y, PresentationSnapshot? snapshot)
    {
        if (!Dragging)
        {
            return false;
        }

        if (Root < 0 || !nodes[Root].Alive)
        {
            Dragging = false;
            return false;
        }

        Pointer = new Vector2(x, y);
        (int Node, int Index) hit = TextAt(Root, x, y, snapshot);
        if (hit.Node < 0)
        {
            return true;
        }

        if (_by == By.Character || _clicked.Start.Node < 0 || !IsText(_clicked.Start.Node))
        {
            (_focus.Node, _focus.Index) = hit;
        }
        else
        {
            // Extends by whole words (or paragraphs) from the one first clicked, keeping it selected.
            ((int Node, int Index) start, (int Node, int Index) end) = Around(hit);
            if (Before(_clicked.Start, start))
            {
                end.Index = end.Node == _clicked.End.Node ? Math.Max(end.Index, _clicked.End.Index) : end.Index;
                Select(_clicked.Start, end);
            }
            else
            {
                Select(_clicked.End, start);
            }
        }

        Show();
        return true;
    }

    /// <summary>
    /// The pointer was let go. What scrolled under it while it was still is taken in. False when nothing was being
    /// dragged out.
    /// </summary>
    public bool Release(PresentationSnapshot? snapshot)
    {
        if (!Dragging)
        {
            return false;
        }

        if (snapshot != null)
        {
            Drag(Pointer.X, Pointer.Y, snapshot);
        }

        Dragging = false;
        return true;
    }

    /// <summary>Selects all the text in <paramref name="root"/>. False when there is none.</summary>
    public bool SelectAll(int root)
    {
        int first = NextText(-1, root);
        if (first < 0)
        {
            return false;
        }

        int last = PreviousText(-1, root);
        Root = root;
        _by = By.Character;
        Select((first, 0), (last, TextOf(last).Length));
        Show();
        return true;
    }

    private void Select((int Node, int Index) anchor, (int Node, int Index) focus)
    {
        (_anchor.Node, _anchor.Index) = anchor;
        (_focus.Node, _focus.Index) = focus;
    }

    // What a click at a place selects: a word, a paragraph, or nothing yet.
    private ((int Node, int Index) Start, (int Node, int Index) End) Around((int Node, int Index) place)
    {
        switch (_by)
        {
            case By.Word:
                (int start, int end) = TextEditor.WordAt(TextOf(place.Node), place.Index);
                return ((place.Node, start), (place.Node, end));
            case By.Paragraph:
                return WholeText(place.Node);
            default:
                return (place, place);
        }
    }

    // The text a node is a piece of, from the start of its first piece to the end of its last. A paragraph that is
    // the root itself has the pieces beside it outside the selection.
    private ((int Node, int Index) Start, (int Node, int Index) End) WholeText(int node)
    {
        int first = node == Root ? node : nodes.FirstPiece(node);
        int last = node;
        while (node != Root && nodes.NextPiece(last) is >= 0 and int next)
        {
            last = next;
        }

        return ((first, 0), (last, TextOf(last).Length));
    }

    // The text nearest the point in root, rows first, and the grapheme boundary there.
    private (int Node, int Index) TextAt(int root, float x, float y, PresentationSnapshot? snapshot)
    {
        // Through the root's transforms, if it is drawn through any (text inside it moves with it).
        if (snapshot != null && snapshot.TryMapToLocal(root + 1, x, y, out Vector2 at))
        {
            (x, y) = (at.X, at.Y);
        }

        Vector2 moved = MovedSinceLaidOut(root, snapshot);
        int best = -1;
        float bestDistance = float.PositiveInfinity;
        RectF bestRect = default;
        for (int text = NextText(-1, root); text >= 0; text = NextText(text, root))
        {
            RectF rect = PresentedRect(text, root, moved, snapshot);
            float across = MathF.Max(0, MathF.Max(rect.X - x, x - rect.Right));
            float down = MathF.Max(0, MathF.Max(rect.Y - y, y - rect.Bottom));
            float distance = (down * 1000) + across;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = text;
                bestRect = rect;
            }
        }

        return (best, best < 0 ? 0 : IndexIn(best, x - bestRect.X, y - bestRect.Y));
    }

    private static RectF LaidOut(in Node node) => node.HasSentRect ? node.SentRect : node.Rect;

    // How far what is in root is from where it was laid out, by scrolling or motion.
    private Vector2 MovedSinceLaidOut(int root, PresentationSnapshot? snapshot)
    {
        if (snapshot == null || !snapshot.TryGetBounds(root + 1, out RectF presented))
        {
            return default;
        }

        RectF laid = LaidOut(in nodes[root]);
        var moved = new Vector2(presented.X - laid.X, presented.Y - laid.Y);
        if (nodes[root].Layout.Scroll != ScrollMode.None && snapshot.TryGetScrollOffset(root + 1, out Vector2 offset))
        {
            moved -= offset;
        }

        return moved;
    }

    // Where a text is presented: where it was laid out, moved as root was and by any scroller between them. Text that
    // is the root itself (a selectable paragraph) has none between: those above it moved it already, in root's
    // presented rect.
    private RectF PresentedRect(int text, int root, Vector2 moved, PresentationSnapshot? snapshot)
    {
        RectF rect = LaidOut(in nodes[text]);
        var at = new Vector2(rect.X + moved.X, rect.Y + moved.Y);
        if (snapshot != null && text != root)
        {
            for (int above = nodes[text].Parent; above >= 0 && above != root; above = nodes[above].Parent)
            {
                if (nodes[above].Layout.Scroll != ScrollMode.None
                    && snapshot.TryGetScrollOffset(above + 1, out Vector2 offset))
                {
                    at -= offset;
                }
            }
        }

        return new RectF(at.X, at.Y, rect.Width, rect.Height);
    }

    // The grapheme boundary nearest a point relative to a text's box.
    private int IndexIn(int text, float x, float y)
    {
        ref Node node = ref nodes[text];
        TextLayout layout = node.TextLayout!;
        if (layout.LineCount == 0)
        {
            return 0;
        }

        Edges padding = node.Layout.Padding;
        float top = padding.Top + layout.PlaceOffsetY(MathF.Max(0, node.Rect.Height - padding.Vertical));
        int line = layout.LineAt(y - top);
        float left = padding.LeftOnScreen(node.Mirrors);
        return StopAt(layout, line, x - left - layout.AlignOffset(line, ContentWidth(in node)));
    }

    // The grapheme boundary on a line nearest x. A shaped cluster can be part of a grapheme (an emoji sequence the
    // font has no ligature for): then it's the boundary on either side of the cluster that is nearer.
    private static int StopAt(TextLayout layout, int line, float x)
    {
        int index = layout.HitTestLine(line, x);
        int before = TextEditor.SnapStop(layout.Text, index);
        if (before == index)
        {
            return index;
        }

        int after = TextEditor.NextStop(layout.Text, before);
        return MathF.Abs(layout.CaretX(after, line) - x) < MathF.Abs(layout.CaretX(before, line) - x) ? after : before;
    }

    // Keys -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Shift with a key that moves a caret: the focus moves, by words with <paramref name="byWord"/>, on into the next
    /// text past the end of one. False for any other key, or when the focus isn't in the tree.
    /// </summary>
    public bool Extend(int key, bool byWord)
    {
        if (Root < 0 || _focus.Away)
        {
            return false;
        }

        switch (key)
        {
            case Keys.Left:
            case Keys.Right:
                Across(forward: key == Keys.Right, byWord);
                break;
            case Keys.Home:
            case Keys.End:
                LineEnd(home: key == Keys.Home);
                break;
            case Keys.Up:
            case Keys.Down:
                Vertical(up: key == Keys.Up);
                break;
            default:
                return false;
        }

        Show();
        return true;
    }

    // In a right-to-left line Left moves forward through the text.
    private void Across(bool forward, bool byWord)
    {
        _stickyX = float.NaN;
        TextLayout layout = nodes[_focus.Node].TextLayout!;
        ReadOnlySpan<char> text = layout.Text;
        int at = _focus.Index;
        if (layout.LineCount > 0 && layout.Lines[layout.LineOf(at)].Rtl)
        {
            forward = !forward;
        }

        if (forward && at < text.Length)
        {
            _focus.Index = byWord ? TextEditor.WordRight(text, at) : TextEditor.NextStop(text, at);
        }
        else if (!forward && at > 0)
        {
            _focus.Index = byWord ? TextEditor.WordStart(text, at) : TextEditor.PreviousStop(text, at);
        }
        else if ((forward ? NextText(_focus.Node, Root) : PreviousText(_focus.Node, Root)) is >= 0 and int other)
        {
            (_focus.Node, _focus.Index) = (other, forward ? 0 : TextOf(other).Length);
        }
    }

    private void LineEnd(bool home)
    {
        _stickyX = float.NaN;
        TextLayout layout = nodes[_focus.Node].TextLayout!;
        if (layout.LineCount > 0)
        {
            TextLine line = layout.Lines[layout.LineOf(_focus.Index)];
            _focus.Index = home ? line.CharStart : line.CharEnd;
        }
    }

    // A line up or down, into the text before or after from the first or last, or to the end of the only one.
    private void Vertical(bool up)
    {
        TextLayout layout = nodes[_focus.Node].TextLayout!;
        int line = layout.LineCount == 0 ? 0 : layout.LineOf(_focus.Index);
        if (float.IsNaN(_stickyX))
        {
            _stickyX = LineLeft(_focus.Node, line) + (layout.LineCount == 0 ? 0 : layout.CaretX(_focus.Index, line));
        }

        int target = line + (up ? -1 : 1);
        if (target < 0 || target >= layout.LineCount)
        {
            int other = up ? PreviousText(_focus.Node, Root) : NextText(_focus.Node, Root);
            if (other < 0)
            {
                _focus.Index = up ? 0 : layout.Text.Length;
                return;
            }

            layout = nodes[other].TextLayout!;
            target = up ? layout.LineCount - 1 : 0;
            (_focus.Node, _focus.Index) = (other, 0);
        }

        if (layout.LineCount > 0)
        {
            _focus.Index = StopAt(layout, target, _stickyX - LineLeft(_focus.Node, target));
        }
    }

    private static float ContentWidth(in Node node) =>
        MathF.Max(0, node.Rect.Width - node.Layout.Padding.Horizontal);

    // Where a line starts across the window, as laid out, so Up and Down keep their x from one text to another.
    private float LineLeft(int text, int line)
    {
        ref Node node = ref nodes[text];
        TextLayout layout = node.TextLayout!;
        float aligned = layout.LineCount == 0 ? 0 : layout.AlignOffset(line, ContentWidth(in node));
        return node.Rect.X + node.Layout.Padding.LeftOnScreen(node.Mirrors) + aligned;
    }
}
