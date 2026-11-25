using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Platform;
using GpuCs.Text;

namespace GpuCs.UI;

// Selectable text: a Selectable() element's labels and paragraphs (in document order) take one selection
// between an anchor and a focus, each a node and a character index. Each text node it covers is sent its
// highlight as SelectRects on its own visual, so changing the selection re-renders nothing.
public sealed partial class ElementTree<TMsg>
{
    private enum SelectMode : byte { Character, Word, Paragraph }

    private int _selRoot = -1;
    private int _selAnchorNode = -1, _selAnchor, _selFocusNode = -1, _selFocus;
    private bool _selDragging;
    private SelectMode _selMode;
    private int _selWordNode = -1, _selWordStart, _selWordEnd; // what a double or triple click selected
    private float _selStickyX = float.NaN;
    private uint _selStamp;
    private int[] _selShown = new int[16];
    private int[] _selNext = new int[16];
    private int _selShownCount;
    private char[] _copyChars = new char[256];

    /// <summary>A non-empty selection of selectable text.</summary>
    public bool HasTextSelection => _selRoot >= 0 && !(_selAnchorNode == _selFocusNode && _selAnchor == _selFocus);

    /// <summary>
    /// The selected text (labels and paragraphs on separate lines) into <paramref name="buffer"/>; returns its length.
    /// </summary>
    public int GetSelectedText(ref char[] buffer)
    {
        if (!HasTextSelection)
        {
            return 0;
        }

        Ordered(out int startNode, out int startIndex, out int endNode, out int endIndex);
        int length = 0;
        for (int textNode = startNode; textNode >= 0; textNode = NextText(textNode, _selRoot))
        {
            ReadOnlySpan<char> text = _texts[textNode]!.Text;
            int start = textNode == startNode ? Math.Clamp(startIndex, 0, text.Length) : 0;
            int end = textNode == endNode ? Math.Clamp(endIndex, 0, text.Length) : text.Length;
            int need = length + (textNode == startNode ? 0 : 1) + Math.Max(0, end - start);
            if (buffer.Length < need)
            {
                Array.Resize(ref buffer, Math.Max(need, buffer.Length * 2));
            }

            if (textNode != startNode)
            {
                buffer[length++] = '\n';
            }

            if (end > start)
            {
                text[start..end].CopyTo(buffer.AsSpan(length));
                length += end - start;
            }

            if (textNode == endNode)
            {
                break;
            }
        }

        return length;
    }

    /// <summary>
    /// The selection as HTML: a paragraph per label or paragraph, with bold and italic from the four default fonts
    /// and underline and strikethrough from spans' decorations. "" when nothing is selected.
    /// </summary>
    public string GetSelectedHtml()
    {
        if (!HasTextSelection)
        {
            return "";
        }

        Ordered(out int startNode, out int startIndex, out int endNode, out int endIndex);
        var html = new System.Text.StringBuilder();
        for (int textNode = startNode; textNode >= 0; textNode = NextText(textNode, _selRoot))
        {
            TextLayout layout = _texts[textNode]!;
            ReadOnlySpan<char> text = layout.Text;
            int start = textNode == startNode ? Math.Clamp(startIndex, 0, text.Length) : 0;
            int end = textNode == endNode ? Math.Clamp(endIndex, 0, text.Length) : text.Length;
            html.Append("<p>");
            ReadOnlySpan<TextRun> runs = layout.Runs;
            int span = _nodes[textNode].FirstChild;
            int from = 0;
            if (runs.IsEmpty)
            {
                HtmlRun(html, text[start..end], layout.Style.Font, TextDecoration.None);
            }

            for (int run = 0; run < runs.Length; run++)
            {
                while (span >= 0 && !_nodes[span].IsSpan)
                {
                    span = _nodes[span].NextSibling;
                }

                TextDecoration deco = span >= 0 ? _nodes[span].Decoration : TextDecoration.None;
                int overlapStart = Math.Max(start, from);
                int overlapEnd = Math.Min(end, runs[run].End);
                if (overlapEnd > overlapStart)
                {
                    HtmlRun(html, text[overlapStart..overlapEnd], runs[run].Font, deco);
                }

                from = runs[run].End;
                if (span >= 0)
                {
                    span = _nodes[span].NextSibling;
                }
            }

            html.Append("</p>");
            if (textNode == endNode)
            {
                break;
            }
        }

        return html.ToString();
    }

    private static void HtmlRun(
        System.Text.StringBuilder html,
        ReadOnlySpan<char> text,
        FontId font,
        TextDecoration deco)
    {
        bool bold = font == FontId.Bold || font == FontId.BoldItalic;
        bool italic = font == FontId.Italic || font == FontId.BoldItalic;
        bool under = (deco & TextDecoration.Underline) != 0;
        bool strike = (deco & TextDecoration.Strikethrough) != 0;
        if (bold)
        {
            html.Append("<b>");
        }

        if (italic)
        {
            html.Append("<i>");
        }

        if (under)
        {
            html.Append("<u>");
        }

        if (strike)
        {
            html.Append("<s>");
        }

        foreach (char character in text)
        {
            switch (character)
            {
                case '&':
                    html.Append("&amp;");
                    break;
                case '<':
                    html.Append("&lt;");
                    break;
                case '>':
                    html.Append("&gt;");
                    break;
                case '\n':
                    html.Append("<br>");
                    break;
                default:
                    html.Append(character);
                    break;
            }
        }

        if (strike)
        {
            html.Append("</s>");
        }

        if (under)
        {
            html.Append("</u>");
        }

        if (italic)
        {
            html.Append("</i>");
        }

        if (bold)
        {
            html.Append("</b>");
        }
    }

    /// <summary>
    /// The selection as (anchor visual, index, focus visual, index); visual ids are 0 when there is none (tests).
    /// </summary>
    public (int AnchorVisual, int Anchor, int FocusVisual, int Focus) TextSelection =>
        _selRoot < 0 ? default : (_selAnchorNode + 1, _selAnchor, _selFocusNode + 1, _selFocus);

    /// <summary>The selected range of one text element's characters, empty if none (tests).</summary>
    public (int Start, int End) SelectionOf(int visualId)
    {
        int node = NodeOf(visualId);
        return node < 0 ? default : (_nodes[node].SelA, _nodes[node].SelB);
    }

    private bool IsSelectableText(int index)
    {
        ref Node node = ref _nodes[index];
        return node.Alive
            && node.HasText
            && !node.ShowsPlaceholder
            && _editors[index] == null
            && node.Part != ControlPart.RichBlock
            && _texts[index] != null;
    }

    // The nearest Selectable() element at or above n (none inside a text field).
    private int SelectableRoot(int node)
    {
        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_editors[node] != null || _nodes[node].Part == ControlPart.RichText)
            {
                return -1;
            }

            if (_nodes[node].Selectable)
            {
                return node;
            }
        }

        return -1;
    }

    // Pre-order walk of root's subtree, leaving out popups.
    private int NextInSubtree(int node, int root)
    {
        int child = _nodes[node].FirstChild;
        while (child >= 0 && _nodes[child].Overlay)
        {
            child = _nodes[child].NextSibling;
        }

        if (child >= 0)
        {
            return child;
        }

        while (node != root && node >= 0)
        {
            int sibling = _nodes[node].NextSibling;
            while (sibling >= 0 && _nodes[sibling].Overlay)
            {
                sibling = _nodes[sibling].NextSibling;
            }

            if (sibling >= 0)
            {
                return sibling;
            }

            node = _nodes[node].Parent;
        }

        return -1;
    }

    // The text node after n (or the first, for n = -1) in root's subtree, or -1.
    private int NextText(int node, int root)
    {
        for (node = node < 0 ? root : NextInSubtree(node, root); node >= 0; node = NextInSubtree(node, root))
        {
            if (IsSelectableText(node))
            {
                return node;
            }
        }

        return -1;
    }

    private int PreviousText(int node, int root)
    {
        int previous = -1;
        for (int textNode = NextText(-1, root); textNode >= 0 && textNode != node; textNode = NextText(textNode, root))
        {
            previous = textNode;
        }

        return previous;
    }

    private int LastText(int root) => PreviousText(-1, root);

    // Is (a, ai) at or before (b, bi) in document order?
    private bool Before(int firstNode, int firstIndex, int secondNode, int secondIndex)
    {
        if (firstNode == secondNode)
        {
            return firstIndex <= secondIndex;
        }

        for (int textNode = NextText(-1, _selRoot); textNode >= 0; textNode = NextText(textNode, _selRoot))
        {
            if (textNode == firstNode)
            {
                return true;
            }

            if (textNode == secondNode)
            {
                return false;
            }
        }

        return true;
    }

    private void Ordered(out int startNode, out int startIndex, out int endNode, out int endIndex)
    {
        if (Before(_selAnchorNode, _selAnchor, _selFocusNode, _selFocus))
        {
            (startNode, startIndex, endNode, endIndex) = (_selAnchorNode, _selAnchor, _selFocusNode, _selFocus);
        }
        else
        {
            (startNode, startIndex, endNode, endIndex) = (_selFocusNode, _selFocus, _selAnchorNode, _selAnchor);
        }
    }

    private void ClearTextSelection()
    {
        if (_selRoot < 0 && _selShownCount == 0)
        {
            return;
        }

        _selRoot = -1;
        _selAnchorNode = _selFocusNode = _selWordNode = -1;
        _selDragging = false;
        SyncSelection();
    }

    /// <summary>After a description: drops a selection whose element or ends went away and redraws the rest.</summary>
    private void ValidateSelection()
    {
        if (_selRoot < 0)
        {
            return;
        }

        bool valid = _nodes[_selRoot].Alive && _nodes[_selRoot].Selectable
            && IsSelectableText(_selAnchorNode) && IsInside(_selAnchorNode, _selRoot)
            && IsSelectableText(_selFocusNode) && IsInside(_selFocusNode, _selRoot);
        if (!valid)
        {
            ClearTextSelection();
            return;
        }

        _selAnchor = Math.Clamp(_selAnchor, 0, _texts[_selAnchorNode]!.Text.Length);
        _selFocus = Math.Clamp(_selFocus, 0, _texts[_selFocusNode]!.Text.Length);
        SyncSelection();
    }

    /// <summary>Gives each text node the part of the selection it holds, sending only the ones that changed.</summary>
    private void SyncSelection()
    {
        if (++_selStamp == 0)
        {
            _selStamp = 1;
        }

        int count = 0;
        if (HasTextSelection)
        {
            Ordered(out int startNode, out int startIndex, out int endNode, out int endIndex);
            for (int textNode = startNode; textNode >= 0; textNode = NextText(textNode, _selRoot))
            {
                int length = _texts[textNode]!.Text.Length;
                int start = textNode == startNode ? Math.Clamp(startIndex, 0, length) : 0;
                int end = textNode == endNode ? Math.Clamp(endIndex, 0, length) : length;
                // A node the selection runs through but that has no characters selected still shows the line break.
                if (end > start || textNode != endNode)
                {
                    SetNodeSelection(textNode, start, end, more: textNode != endNode);
                    _nodes[textNode].SelStamp = _selStamp;
                    if (count == _selNext.Length)
                    {
                        Array.Resize(ref _selNext, count * 2);
                    }

                    _selNext[count++] = textNode;
                }

                if (textNode == endNode)
                {
                    break;
                }
            }
        }

        for (int i = 0; i < _selShownCount; i++)
        {
            int node = _selShown[i];
            if (_nodes[node].Alive && _nodes[node].SelStamp != _selStamp)
            {
                SetNodeSelection(node, 0, 0, more: false);
            }
        }

        (_selShown, _selNext) = (_selNext, _selShown);
        _selShownCount = count;
    }

    private void SetNodeSelection(int index, int from, int to, bool more)
    {
        ref Node node = ref _nodes[index];
        bool had = node.SelB > node.SelA || node.SelMore;
        if (node.SelA == from && node.SelB == to && node.SelMore == more)
        {
            return;
        }

        node.SelA = from;
        node.SelB = to;
        node.SelMore = more;
        _semanticChanges++;
        if (had || to > from || more)
        {
            SendSelectRects(index);
        }
    }

    /// <summary>
    /// A text node's selection highlight and squiggles: on each line, each stretch of selected glyphs (right-to-left
    /// text can split a range), plus a sliver at the end of a line the selection runs past.
    /// </summary>
    private void SendSelectRects(int index)
    {
        ref Node node = ref _nodes[index];
        TextLayout? layout = _texts[index];
        if (!node.HasSentText || layout == null)
        {
            return;
        }

        int count = SelectRects(index, layout, send: false)
            + SpellRects(index, layout, send: false)
            + MatchRects(index, layout, send: false);
        Send(CompositorCommand.Rects(index + 1, count, _now));
        SelectRects(index, layout, send: true);
        SpellRects(index, layout, send: true);
        MatchRects(index, layout, send: true);
    }

    private int SelectRects(int index, TextLayout layout, bool send)
    {
        ref Node node = ref _nodes[index];
        int length = layout.Text.Length;
        int from = Math.Clamp(node.SelA, 0, length);
        int to = Math.Clamp(node.SelB, from, length);
        if (to <= from && !node.SelMore)
        {
            return 0;
        }

        Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        ReadOnlySpan<LayoutGlyph> glyphs = layout.Glyphs;
        int rects = 0;
        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            ref readonly TextLine line = ref lines[lineIndex];
            bool last = lineIndex == lines.Length - 1;
            // Past this line's end: into the next line, or (from the last) into the next text node.
            bool runsPast = (to > line.CharEnd || (last && node.SelMore)) && from <= line.CharEnd;
            if (!runsPast && (to <= line.CharStart || from >= line.CharEnd))
            {
                continue;
            }

            float align = layout.AlignOffset(lineIndex, box.Z);
            float top = box.Y + dy + line.Top;
            for (int i = line.Start; i < line.Start + line.Count;)
            {
                if (!Selected(glyphs[i].Cluster, from, to, in line))
                {
                    i++;
                    continue;
                }

                float x0 = glyphs[i].X;
                float x1 = x0 + glyphs[i].Advance;
                for (i++; i < line.Start + line.Count && Selected(glyphs[i].Cluster, from, to, in line); i++)
                {
                    x0 = MathF.Min(x0, glyphs[i].X);
                    x1 = MathF.Max(x1, glyphs[i].X + glyphs[i].Advance);
                }

                if (send)
                {
                    float left = box.X + align + x0;
                    float width = x1 - x0;
                    float height = line.Height;
                    Send(CompositorCommand.Rect(index + 1, CommandKind.SelectRect, left, top, width, height, _now));
                }

                rects++;
            }

            if (runsPast)
            {
                float sliver = MathF.Max(4, line.Height * 0.25f);
                float x = line.Rtl ? align - sliver : align + line.Width;
                if (send)
                {
                    float left = box.X + x;
                    float height = line.Height;
                    Send(CompositorCommand.Rect(index + 1, CommandKind.SelectRect, left, top, sliver, height, _now));
                }

                rects++;
            }
        }

        return rects;
    }

    private static bool Selected(int cluster, int from, int to, in TextLine line) =>
        cluster >= from && cluster < to && cluster < line.CharEnd;

    // Where text node t is presented: its laid-out rect moved as root was (scrolling, motion), and by any
    // scroll container between them.
    private RectF PresentedRect(int textNode, int root, Vector2 delta, PresentationSnapshot? snapshot)
    {
        RectF rect = _nodes[textNode].HasSentRect ? _nodes[textNode].SentRect : _nodes[textNode].Rect;
        float x = rect.X + delta.X;
        float y = rect.Y + delta.Y;
        if (snapshot != null)
        {
            for (int ancestor = _nodes[textNode].Parent;
                ancestor >= 0 && ancestor != root;
                ancestor = _nodes[ancestor].Parent)
            {
                if (_nodes[ancestor].Layout.Scroll != ScrollMode.None
                    && snapshot.TryGetScrollOffset(ancestor + 1, out Vector2 offset))
                {
                    x -= offset.X;
                    y -= offset.Y;
                }
            }
        }

        return new RectF(x, y, rect.Width, rect.Height);
    }

    private Vector2 RootDelta(int root, PresentationSnapshot? snapshot)
    {
        if (snapshot == null || !snapshot.TryGetBounds(root + 1, out RectF presented))
        {
            return default;
        }

        RectF laid = _nodes[root].HasSentRect ? _nodes[root].SentRect : _nodes[root].Rect;
        var delta = new Vector2(presented.X - laid.X, presented.Y - laid.Y);
        if (_nodes[root].Layout.Scroll != ScrollMode.None && snapshot.TryGetScrollOffset(root + 1, out Vector2 offset))
        {
            delta -= offset;
        }

        return delta;
    }

    /// <summary>The text node nearest the point (rows first) in root, and the grapheme boundary there.</summary>
    private int SelectionHit(int root, float x, float y, PresentationSnapshot? snapshot, out int index)
    {
        // Through the root's transforms, if it is drawn through any (text inside it moves with it).
        if (snapshot != null && snapshot.TryMapToLocal(root + 1, x, y, out Vector2 at))
        {
            (x, y) = (at.X, at.Y);
        }

        Vector2 delta = RootDelta(root, snapshot);
        int best = -1;
        float bestDistance = float.PositiveInfinity;
        RectF bestRect = default;
        for (int textNode = NextText(-1, root); textNode >= 0; textNode = NextText(textNode, root))
        {
            RectF rect = PresentedRect(textNode, root, delta, snapshot);
            float dx = MathF.Max(0, MathF.Max(rect.X - x, x - (rect.X + rect.Width)));
            float dy = MathF.Max(0, MathF.Max(rect.Y - y, y - (rect.Y + rect.Height)));
            float distance = (dy * 1000) + dx;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = textNode;
                bestRect = rect;
            }
        }

        index = best < 0 ? 0 : IndexIn(best, x - bestRect.X, y - bestRect.Y);
        return best;
    }

    // The grapheme boundary nearest a point relative to text node t's box.
    private int IndexIn(int textNode, float x, float y)
    {
        TextLayout layout = _texts[textNode]!;
        if (layout.LineCount == 0)
        {
            return 0;
        }

        ref LayoutStyle layoutStyle = ref _nodes[textNode].Layout;
        float contentW = MathF.Max(0, _nodes[textNode].Rect.Width - layoutStyle.Padding.Horizontal);
        float dy = layout.PlaceOffsetY(MathF.Max(0, _nodes[textNode].Rect.Height - layoutStyle.Padding.Vertical));
        int line = layout.LineAt(y - layoutStyle.Padding.Top - dy);
        float localX = x - layoutStyle.Padding.Left - layout.AlignOffset(line, contentW);
        return NearestStop(layout, line, layout.HitTestLine(line, localX), localX);
    }

    // A shaped cluster can be part of a grapheme (an emoji sequence the font has no ligature for): the
    // boundary on either side of it that is nearer x.
    private static int NearestStop(TextLayout layout, int line, int index, float x)
    {
        ReadOnlySpan<char> text = layout.Text;
        int before = TextEditor.SnapStop(text, index);
        if (before == index)
        {
            return index;
        }

        int after = TextEditor.NextStop(text, before);
        return MathF.Abs(layout.CaretX(after, line) - x) < MathF.Abs(layout.CaretX(before, line) - x) ? after : before;
    }

    private bool SelectionPointerDown(
        int hitVisualId,
        float x,
        float y,
        int clicks,
        KeyModifiers modifiers,
        PresentationSnapshot? snapshot)
    {
        int hit = NodeOf(hitVisualId);
        int root = hit >= 0 ? SelectableRoot(hit) : -1;
        // A press on a link or button goes to it; anywhere else outside selectable text clears the selection.
        if (root < 0 || FindUp(hit, pressable: true) >= 0 || _nodes[root].Disabled)
        {
            ClearTextSelection();
            return false;
        }

        int textNode = SelectionHit(root, x, y, snapshot, out int index);
        if (textNode < 0)
        {
            ClearTextSelection();
            return false;
        }

        if (_focused >= 0)
        {
            SetFocus(-1);
        }

        bool extend = (modifiers & KeyModifiers.Shift) != 0 && _selRoot == root;
        _selRoot = root;
        _selStickyX = float.NaN;
        _selDragging = true;
        if (extend)
        {
            _selMode = SelectMode.Character;
            _selFocusNode = textNode;
            _selFocus = index;
        }
        else
        {
            _selMode = clicks switch
            {
                >= 3 => SelectMode.Paragraph,
                2 => SelectMode.Word,
                _ => SelectMode.Character,
            };
            ReadOnlySpan<char> text = _texts[textNode]!.Text;
            (int start, int end) = _selMode switch
            {
                SelectMode.Word => TextEditor.WordAt(text, index),
                SelectMode.Paragraph => (0, text.Length),
                _ => (index, index),
            };
            (_selWordNode, _selWordStart, _selWordEnd) = (textNode, start, end);
            (_selAnchorNode, _selAnchor, _selFocusNode, _selFocus) = (textNode, start, textNode, end);
        }

        SyncSelection();
        return true;
    }

    private bool SelectionPointerMove(float x, float y, PresentationSnapshot? snapshot)
    {
        if (!_selDragging)
        {
            return false;
        }

        if (_selRoot < 0 || !_nodes[_selRoot].Alive)
        {
            _selDragging = false;
            return false;
        }

        int textNode = SelectionHit(_selRoot, x, y, snapshot, out int index);
        if (textNode < 0)
        {
            return true;
        }

        if (_selMode == SelectMode.Character || _selWordNode < 0 || !IsSelectableText(_selWordNode))
        {
            _selFocusNode = textNode;
            _selFocus = index;
        }
        else
        {
            // Extends by whole words (or paragraphs) from the one first clicked, keeping it selected.
            ReadOnlySpan<char> text = _texts[textNode]!.Text;
            (int start, int end) = _selMode == SelectMode.Word ? TextEditor.WordAt(text, index) : (0, text.Length);
            bool backward = !Before(_selWordNode, _selWordStart, textNode, start);
            _selAnchorNode = _selWordNode;
            _selAnchor = backward ? _selWordEnd : _selWordStart;
            _selFocusNode = textNode;
            int wordEnd = textNode == _selWordNode ? _selWordEnd : end;
            _selFocus = backward ? start : Math.Max(end, wordEnd);
        }

        SyncSelection();
        return true;
    }

    private bool SelectionPointerUp()
    {
        if (!_selDragging)
        {
            return false;
        }

        _selDragging = false;
        return true;
    }

    /// <summary>Ctrl+C and Ctrl+A for selectable text, and Shift with the arrows, Home and End to extend it.</summary>
    /// <summary>Selects all the text inside the first element keyed <paramref name="key"/>, which must be (or be
    /// inside) a <c>Selectable()</c> element: a menu's Select all. False when there is no such text.</summary>
    public bool SelectAllKeyed(string key)
    {
        int node = NodeOfKey(ElementKeys.Of(key));
        if (node < 0 || !_nodes[node].Alive)
        {
            return false;
        }

        // A text field or a rich-text editor, keyed itself or by the field around it: its own text.
        int edited = EditorIn(node);
        if (edited >= 0)
        {
            if (_editors[edited] is { } editor)
            {
                editor.SelectAll();
                SyncEditor(edited);
            }
            else
            {
                Rich(edited).SelectAll();
                _renderRequested = true;
            }

            return true;
        }

        int root = SelectableRoot(node);
        return root >= 0 && SelectAll(root);
    }

    // The text field or rich-text editor at node or the first inside it, or -1.
    private int EditorIn(int node)
    {
        if (_editors[node] != null || (_nodes[node].Part == ControlPart.RichText && _controls[node] is RichTextState))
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

    private bool SelectAll(int root)
    {
        int first = NextText(-1, root);
        int last = LastText(root);
        if (first < 0)
        {
            return false;
        }

        _selRoot = root;
        _selMode = SelectMode.Character;
        (_selAnchorNode, _selAnchor, _selFocusNode, _selFocus) = (first, 0, last, _texts[last]!.Text.Length);
        SyncSelection();
        return true;
    }

    private EditResult SelectionKey(in PlatformEvent input, ITextInputHost? host)
    {
        bool shift = (input.Modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (input.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        if (ctrl && !shift && input.Key == 'c')
        {
            if (!HasTextSelection)
            {
                return EditResult.None;
            }

            int length = GetSelectedText(ref _copyChars);
            host?.SetClipboard(_copyChars.AsSpan(0, length), GetSelectedHtml());
            return EditResult.Handled;
        }

        if (ctrl && !shift && input.Key == 'a')
        {
            int root = -1;
            if (_selRoot >= 0)
            {
                root = _selRoot;
            }
            else if (_focused >= 0 && _nodes[_focused].Alive)
            {
                root = SelectableRoot(_focused);
            }

            if (root < 0)
            {
                return EditResult.None;
            }

            return SelectAll(root) ? EditResult.Handled : EditResult.None;
        }

        if (!shift || _selRoot < 0 || (input.Modifiers & KeyModifiers.Alt) != 0)
        {
            return EditResult.None;
        }

        int node = _selFocusNode;
        int at = _selFocus;
        TextLayout layout = _texts[node]!;
        ReadOnlySpan<char> text = layout.Text;
        bool vertical = false;
        switch (input.Key)
        {
            case Keys.Left:
            case Keys.Right:
                {
                    bool forward = input.Key == Keys.Right;
                    if (layout.LineCount > 0 && layout.Lines[layout.LineOf(at)].Rtl)
                    {
                        forward = !forward;
                    }

                    if (forward)
                    {
                        if (at < text.Length)
                        {
                            at = ctrl ? TextEditor.WordEnd(text, at) : TextEditor.NextStop(text, at);
                        }
                        else if (NextText(node, _selRoot) is var next and >= 0)
                        {
                            (node, at) = (next, 0);
                        }
                    }
                    else
                    {
                        if (at > 0)
                        {
                            at = ctrl ? TextEditor.WordStart(text, at) : TextEditor.PreviousStop(text, at);
                        }
                        else if (PreviousText(node, _selRoot) is var previous and >= 0)
                        {
                            (node, at) = (previous, _texts[previous]!.Text.Length);
                        }
                    }

                    break;
                }
            case Keys.Home:
            case Keys.End:
                if (layout.LineCount > 0)
                {
                    TextLine line = layout.Lines[layout.LineOf(at)];
                    at = input.Key == Keys.Home ? line.CharStart : line.CharEnd;
                }

                break;
            case Keys.Up:
            case Keys.Down:
                {
                    bool up = input.Key == Keys.Up;
                    int line = layout.LineCount == 0 ? 0 : layout.LineOf(at);
                    if (float.IsNaN(_selStickyX))
                    {
                        _selStickyX = ContentX(node, layout, at, line);
                    }

                    int target = line + (up ? -1 : 1);
                    if (target < 0 || target >= layout.LineCount)
                    {
                        int other = up ? PreviousText(node, _selRoot) : NextText(node, _selRoot);
                        if (other < 0)
                        {
                            at = up ? 0 : text.Length;
                        }
                        else
                        {
                            node = other;
                            layout = _texts[node]!;
                            target = up ? layout.LineCount - 1 : 0;
                        }
                    }

                    if (target >= 0 && target < layout.LineCount)
                    {
                        float x = _selStickyX - ContentLeft(node) - layout.AlignOffset(target, ContentWidth(node));
                        at = NearestStop(layout, target, layout.HitTestLine(target, x), x);
                    }

                    vertical = true;
                    break;
                }
            default:
                return EditResult.None;
        }

        if (!vertical)
        {
            _selStickyX = float.NaN;
        }

        _selFocusNode = node;
        _selFocus = at;
        SyncSelection();
        return EditResult.Handled;
    }

    private float ContentLeft(int node) => _nodes[node].Rect.X + _nodes[node].Layout.Padding.Left;
    private float ContentWidth(int node) =>
        MathF.Max(0, _nodes[node].Rect.Width - _nodes[node].Layout.Padding.Horizontal);

    // A caret's x in window coordinates (as laid out), so Up and Down keep it across text nodes.
    private float ContentX(int node, TextLayout layout, int index, int line) =>
        layout.LineCount == 0
            ? ContentLeft(node)
            : ContentLeft(node) + layout.AlignOffset(line, ContentWidth(node)) + layout.CaretX(index, line);
}
