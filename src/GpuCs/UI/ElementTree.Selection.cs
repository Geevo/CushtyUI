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
    private int[] _selShown = new int[16], _selNext = new int[16];
    private int _selShownCount;
    private char[] _copyChars = new char[256];

    /// <summary>A non-empty selection of selectable text.</summary>
    public bool HasTextSelection => _selRoot >= 0 && !(_selAnchorNode == _selFocusNode && _selAnchor == _selFocus);

    /// <summary>
    /// The selected text (labels and paragraphs on separate lines) into <paramref name="buffer"/>; returns its length.
    /// </summary>
    public int GetSelectedText(ref char[] buffer)
    {
        if (!HasTextSelection) return 0;
        Ordered(out int sn, out int si, out int en, out int ei);
        int length = 0;
        for (int t = sn; t >= 0; t = NextText(t, _selRoot))
        {
            ReadOnlySpan<char> text = _texts[t]!.Text;
            int a = t == sn ? Math.Clamp(si, 0, text.Length) : 0, b = t == en ? Math.Clamp(ei, 0, text.Length) : text.Length;
            int need = length + (t == sn ? 0 : 1) + Math.Max(0, b - a);
            if (buffer.Length < need) Array.Resize(ref buffer, Math.Max(need, buffer.Length * 2));
            if (t != sn) buffer[length++] = '\n';
            if (b > a)
            {
                text[a..b].CopyTo(buffer.AsSpan(length));
                length += b - a;
            }
            if (t == en) break;
        }
        return length;
    }

    /// <summary>
    /// The selection as HTML: a paragraph per label or paragraph, with bold and italic from the four default fonts
    /// and underline and strikethrough from spans' decorations. "" when nothing is selected.
    /// </summary>
    public string GetSelectedHtml()
    {
        if (!HasTextSelection) return "";
        Ordered(out int sn, out int si, out int en, out int ei);
        var sb = new System.Text.StringBuilder();
        for (int t = sn; t >= 0; t = NextText(t, _selRoot))
        {
            TextLayout layout = _texts[t]!;
            ReadOnlySpan<char> text = layout.Text;
            int a = t == sn ? Math.Clamp(si, 0, text.Length) : 0, b = t == en ? Math.Clamp(ei, 0, text.Length) : text.Length;
            sb.Append("<p>");
            ReadOnlySpan<TextRun> runs = layout.Runs;
            int span = _nodes[t].FirstChild, from = 0;
            if (runs.IsEmpty) HtmlRun(sb, text[a..b], layout.Style.Font, TextDecoration.None);
            for (int r = 0; r < runs.Length; r++)
            {
                while (span >= 0 && !_nodes[span].IsSpan) span = _nodes[span].NextSibling;
                TextDecoration deco = span >= 0 ? _nodes[span].Decoration : TextDecoration.None;
                int lo = Math.Max(a, from), hi = Math.Min(b, runs[r].End);
                if (hi > lo) HtmlRun(sb, text[lo..hi], runs[r].Font, deco);
                from = runs[r].End;
                if (span >= 0) span = _nodes[span].NextSibling;
            }
            sb.Append("</p>");
            if (t == en) break;
        }
        return sb.ToString();
    }

    private static void HtmlRun(System.Text.StringBuilder sb, ReadOnlySpan<char> text, FontId font, TextDecoration deco)
    {
        bool bold = font == FontId.Bold || font == FontId.BoldItalic, italic = font == FontId.Italic || font == FontId.BoldItalic;
        bool under = (deco & TextDecoration.Underline) != 0, strike = (deco & TextDecoration.Strikethrough) != 0;
        if (bold) sb.Append("<b>");
        if (italic) sb.Append("<i>");
        if (under) sb.Append("<u>");
        if (strike) sb.Append("<s>");
        foreach (char c in text)
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '\n': sb.Append("<br>"); break;
                default: sb.Append(c); break;
            }
        if (strike) sb.Append("</s>");
        if (under) sb.Append("</u>");
        if (italic) sb.Append("</i>");
        if (bold) sb.Append("</b>");
    }

    /// <summary>The selection as (anchor visual, index, focus visual, index); visual ids are 0 when there is none (tests).</summary>
    public (int AnchorVisual, int Anchor, int FocusVisual, int Focus) TextSelection =>
        _selRoot < 0 ? default : (_selAnchorNode + 1, _selAnchor, _selFocusNode + 1, _selFocus);

    /// <summary>The selected range of one text element's characters, empty if none (tests).</summary>
    public (int Start, int End) SelectionOf(int visualId)
    {
        int n = NodeOf(visualId);
        return n < 0 ? default : (_nodes[n].SelA, _nodes[n].SelB);
    }

    private bool IsSelectableText(int n)
    {
        ref Node node = ref _nodes[n];
        return node.Alive && node.HasText && !node.ShowsPlaceholder && _editors[n] == null && node.Part != ControlPart.RichBlock && _texts[n] != null;
    }

    // The nearest Selectable() element at or above n (none inside a text field).
    private int SelectableRoot(int n)
    {
        for (; n >= 0; n = _nodes[n].Parent)
        {
            if (_editors[n] != null || _nodes[n].Part == ControlPart.RichText) return -1;
            if (_nodes[n].Selectable) return n;
        }
        return -1;
    }

    // Pre-order walk of root's subtree, leaving out popups.
    private int NextInSubtree(int n, int root)
    {
        int c = _nodes[n].FirstChild;
        while (c >= 0 && _nodes[c].Overlay) c = _nodes[c].NextSibling;
        if (c >= 0) return c;
        while (n != root && n >= 0)
        {
            int s = _nodes[n].NextSibling;
            while (s >= 0 && _nodes[s].Overlay) s = _nodes[s].NextSibling;
            if (s >= 0) return s;
            n = _nodes[n].Parent;
        }
        return -1;
    }

    // The text node after n (or the first, for n = -1) in root's subtree, or -1.
    private int NextText(int n, int root)
    {
        for (n = n < 0 ? root : NextInSubtree(n, root); n >= 0; n = NextInSubtree(n, root))
            if (IsSelectableText(n)) return n;
        return -1;
    }

    private int PreviousText(int n, int root)
    {
        int previous = -1;
        for (int t = NextText(-1, root); t >= 0 && t != n; t = NextText(t, root)) previous = t;
        return previous;
    }

    private int LastText(int root) => PreviousText(-1, root);

    // Is (a, ai) at or before (b, bi) in document order?
    private bool Before(int a, int ai, int b, int bi)
    {
        if (a == b) return ai <= bi;
        for (int t = NextText(-1, _selRoot); t >= 0; t = NextText(t, _selRoot))
        {
            if (t == a) return true;
            if (t == b) return false;
        }
        return true;
    }

    private void Ordered(out int sn, out int si, out int en, out int ei)
    {
        if (Before(_selAnchorNode, _selAnchor, _selFocusNode, _selFocus))
        {
            (sn, si, en, ei) = (_selAnchorNode, _selAnchor, _selFocusNode, _selFocus);
        }
        else (sn, si, en, ei) = (_selFocusNode, _selFocus, _selAnchorNode, _selAnchor);
    }

    private void ClearTextSelection()
    {
        if (_selRoot < 0 && _selShownCount == 0) return;
        _selRoot = -1;
        _selAnchorNode = _selFocusNode = _selWordNode = -1;
        _selDragging = false;
        SyncSelection();
    }

    /// <summary>After a description: drops a selection whose element or ends went away and redraws the rest.</summary>
    private void ValidateSelection()
    {
        if (_selRoot < 0) return;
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
        if (++_selStamp == 0) _selStamp = 1;
        int count = 0;
        if (HasTextSelection)
        {
            Ordered(out int sn, out int si, out int en, out int ei);
            for (int t = sn; t >= 0; t = NextText(t, _selRoot))
            {
                int length = _texts[t]!.Text.Length;
                int a = t == sn ? Math.Clamp(si, 0, length) : 0, b = t == en ? Math.Clamp(ei, 0, length) : length;
                // A node the selection runs through but that has no characters selected still shows the line break.
                if (b > a || t != en)
                {
                    SetNodeSelection(t, a, b, more: t != en);
                    _nodes[t].SelStamp = _selStamp;
                    if (count == _selNext.Length) Array.Resize(ref _selNext, count * 2);
                    _selNext[count++] = t;
                }
                if (t == en) break;
            }
        }
        for (int i = 0; i < _selShownCount; i++)
        {
            int n = _selShown[i];
            if (_nodes[n].Alive && _nodes[n].SelStamp != _selStamp) SetNodeSelection(n, 0, 0, more: false);
        }
        (_selShown, _selNext) = (_selNext, _selShown);
        _selShownCount = count;
    }

    private void SetNodeSelection(int n, int a, int b, bool more)
    {
        ref Node node = ref _nodes[n];
        bool had = node.SelB > node.SelA || node.SelMore;
        if (node.SelA == a && node.SelB == b && node.SelMore == more) return;
        node.SelA = a;
        node.SelB = b;
        node.SelMore = more;
        _semanticChanges++;
        if (had || b > a || more) SendSelectRects(n);
    }

    /// <summary>
    /// A text node's selection highlight and squiggles: on each line, each stretch of selected glyphs (right-to-left text can
    /// split a range), plus a sliver at the end of a line the selection runs past.
    /// </summary>
    private void SendSelectRects(int n)
    {
        ref Node node = ref _nodes[n];
        TextLayout? layout = _texts[n];
        if (!node.HasSentText || layout == null) return;
        int count = SelectRects(n, layout, send: false) + SpellRects(n, layout, send: false) + MatchRects(n, layout, send: false);
        Send(CompositorCommand.Rects(n + 1, count, _now));
        SelectRects(n, layout, send: true);
        SpellRects(n, layout, send: true);
        MatchRects(n, layout, send: true);
    }

    private int SelectRects(int n, TextLayout layout, bool send)
    {
        ref Node node = ref _nodes[n];
        int length = layout.Text.Length;
        int a = Math.Clamp(node.SelA, 0, length), b = Math.Clamp(node.SelB, a, length);
        if (b <= a && !node.SelMore) return 0;
        Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        ReadOnlySpan<LayoutGlyph> glyphs = layout.Glyphs;
        int rects = 0;
        for (int l = 0; l < lines.Length; l++)
        {
            ref readonly TextLine line = ref lines[l];
            bool last = l == lines.Length - 1;
            // Past this line's end: into the next line, or (from the last) into the next text node.
            bool runsPast = (b > line.CharEnd || (last && node.SelMore)) && a <= line.CharEnd;
            if (!runsPast && (b <= line.CharStart || a >= line.CharEnd)) continue;
            float align = layout.AlignOffset(l, box.Z);
            float top = box.Y + dy + line.Top;
            for (int i = line.Start; i < line.Start + line.Count;)
            {
                if (!Selected(glyphs[i].Cluster, a, b, in line)) { i++; continue; }
                float x0 = glyphs[i].X, x1 = x0 + glyphs[i].Advance;
                for (i++; i < line.Start + line.Count && Selected(glyphs[i].Cluster, a, b, in line); i++)
                {
                    x0 = MathF.Min(x0, glyphs[i].X);
                    x1 = MathF.Max(x1, glyphs[i].X + glyphs[i].Advance);
                }
                if (send) Send(CompositorCommand.Rect(n + 1, CommandKind.SelectRect, box.X + align + x0, top, x1 - x0, line.Height, _now));
                rects++;
            }
            if (runsPast)
            {
                float sliver = MathF.Max(4, line.Height * 0.25f);
                float x = line.Rtl ? align - sliver : align + line.Width;
                if (send) Send(CompositorCommand.Rect(n + 1, CommandKind.SelectRect, box.X + x, top, sliver, line.Height, _now));
                rects++;
            }
        }
        return rects;
    }

    private static bool Selected(int cluster, int a, int b, in TextLine line) =>
        cluster >= a && cluster < b && cluster < line.CharEnd;

    // Where text node t is presented: its laid-out rect moved as root was (scrolling, motion), and by any
    // scroll container between them.
    private RectF PresentedRect(int t, int root, Vector2 delta, PresentationSnapshot? snapshot)
    {
        RectF r = _nodes[t].HasSentRect ? _nodes[t].SentRect : _nodes[t].Rect;
        float x = r.X + delta.X, y = r.Y + delta.Y;
        if (snapshot != null)
            for (int p = _nodes[t].Parent; p >= 0 && p != root; p = _nodes[p].Parent)
                if (_nodes[p].Layout.Scroll != ScrollMode.None && snapshot.TryGetScrollOffset(p + 1, out Vector2 offset))
                {
                    x -= offset.X;
                    y -= offset.Y;
                }
        return new RectF(x, y, r.Width, r.Height);
    }

    private Vector2 RootDelta(int root, PresentationSnapshot? snapshot)
    {
        if (snapshot == null || !snapshot.TryGetBounds(root + 1, out RectF presented)) return default;
        RectF laid = _nodes[root].HasSentRect ? _nodes[root].SentRect : _nodes[root].Rect;
        var delta = new Vector2(presented.X - laid.X, presented.Y - laid.Y);
        if (_nodes[root].Layout.Scroll != ScrollMode.None && snapshot.TryGetScrollOffset(root + 1, out Vector2 offset)) delta -= offset;
        return delta;
    }

    /// <summary>The text node nearest the point (rows first) in root, and the grapheme boundary there.</summary>
    private int SelectionHit(int root, float x, float y, PresentationSnapshot? snapshot, out int index)
    {
        // Through the root's transforms, if it is drawn through any (text inside it moves with it).
        if (snapshot != null && snapshot.TryMapToLocal(root + 1, x, y, out Vector2 at)) (x, y) = (at.X, at.Y);
        Vector2 delta = RootDelta(root, snapshot);
        int best = -1;
        float bestDistance = float.PositiveInfinity;
        RectF bestRect = default;
        for (int t = NextText(-1, root); t >= 0; t = NextText(t, root))
        {
            RectF r = PresentedRect(t, root, delta, snapshot);
            float dx = MathF.Max(0, MathF.Max(r.X - x, x - (r.X + r.Width)));
            float dy = MathF.Max(0, MathF.Max(r.Y - y, y - (r.Y + r.Height)));
            float d = dy * 1000 + dx;
            if (d < bestDistance)
            {
                bestDistance = d;
                best = t;
                bestRect = r;
            }
        }
        index = best < 0 ? 0 : IndexIn(best, x - bestRect.X, y - bestRect.Y);
        return best;
    }

    // The grapheme boundary nearest a point relative to text node t's box.
    private int IndexIn(int t, float x, float y)
    {
        TextLayout layout = _texts[t]!;
        if (layout.LineCount == 0) return 0;
        ref LayoutStyle l = ref _nodes[t].Layout;
        float contentW = MathF.Max(0, _nodes[t].Rect.Width - l.Padding.Horizontal);
        float dy = layout.PlaceOffsetY(MathF.Max(0, _nodes[t].Rect.Height - l.Padding.Vertical));
        int line = layout.LineAt(y - l.Padding.Top - dy);
        float lx = x - l.Padding.Left - layout.AlignOffset(line, contentW);
        return NearestStop(layout, line, layout.HitTestLine(line, lx), lx);
    }

    // A shaped cluster can be part of a grapheme (an emoji sequence the font has no ligature for): the
    // boundary on either side of it that is nearer x.
    private static int NearestStop(TextLayout layout, int line, int index, float x)
    {
        ReadOnlySpan<char> text = layout.Text;
        int before = TextEditor.SnapStop(text, index);
        if (before == index) return index;
        int after = TextEditor.NextStop(text, before);
        return MathF.Abs(layout.CaretX(after, line) - x) < MathF.Abs(layout.CaretX(before, line) - x) ? after : before;
    }

    private bool SelectionPointerDown(int hitVisualId, float x, float y, int clicks, KeyModifiers modifiers, PresentationSnapshot? snapshot)
    {
        int h = NodeOf(hitVisualId);
        int root = h >= 0 ? SelectableRoot(h) : -1;
        // A press on a link or button goes to it; anywhere else outside selectable text clears the selection.
        if (root < 0 || FindUp(h, pressable: true) >= 0 || _nodes[root].Disabled)
        {
            ClearTextSelection();
            return false;
        }
        int t = SelectionHit(root, x, y, snapshot, out int index);
        if (t < 0)
        {
            ClearTextSelection();
            return false;
        }
        if (_focused >= 0) SetFocus(-1);
        bool extend = (modifiers & KeyModifiers.Shift) != 0 && _selRoot == root;
        _selRoot = root;
        _selStickyX = float.NaN;
        _selDragging = true;
        if (extend)
        {
            _selMode = SelectMode.Character;
            _selFocusNode = t;
            _selFocus = index;
        }
        else
        {
            _selMode = clicks >= 3 ? SelectMode.Paragraph : clicks == 2 ? SelectMode.Word : SelectMode.Character;
            ReadOnlySpan<char> text = _texts[t]!.Text;
            (int start, int end) = _selMode switch
            {
                SelectMode.Word => TextEditor.WordAt(text, index),
                SelectMode.Paragraph => (0, text.Length),
                _ => (index, index),
            };
            (_selWordNode, _selWordStart, _selWordEnd) = (t, start, end);
            (_selAnchorNode, _selAnchor, _selFocusNode, _selFocus) = (t, start, t, end);
        }
        SyncSelection();
        return true;
    }

    private bool SelectionPointerMove(float x, float y, PresentationSnapshot? snapshot)
    {
        if (!_selDragging) return false;
        if (_selRoot < 0 || !_nodes[_selRoot].Alive)
        {
            _selDragging = false;
            return false;
        }
        int t = SelectionHit(_selRoot, x, y, snapshot, out int index);
        if (t < 0) return true;
        if (_selMode == SelectMode.Character || _selWordNode < 0 || !IsSelectableText(_selWordNode))
        {
            _selFocusNode = t;
            _selFocus = index;
        }
        else
        {
            // Extends by whole words (or paragraphs) from the one first clicked, keeping it selected.
            ReadOnlySpan<char> text = _texts[t]!.Text;
            (int start, int end) = _selMode == SelectMode.Word ? TextEditor.WordAt(text, index) : (0, text.Length);
            bool backward = !Before(_selWordNode, _selWordStart, t, start);
            _selAnchorNode = _selWordNode;
            _selAnchor = backward ? _selWordEnd : _selWordStart;
            _selFocusNode = t;
            _selFocus = backward ? start : Math.Max(end, t == _selWordNode ? _selWordEnd : end);
        }
        SyncSelection();
        return true;
    }

    private bool SelectionPointerUp()
    {
        if (!_selDragging) return false;
        _selDragging = false;
        return true;
    }

    /// <summary>Ctrl+C and Ctrl+A for selectable text, and Shift with the arrows, Home and End to extend it.</summary>
    /// <summary>Selects all the text inside the first element keyed <paramref name="key"/>, which must be (or be
    /// inside) a <c>Selectable()</c> element: a menu's Select all. False when there is no such text.</summary>
    public bool SelectAllKeyed(string key)
    {
        int n = NodeOfKey(ElementKeys.Of(key));
        if (n < 0 || !_nodes[n].Alive) return false;
        int root = SelectableRoot(n);
        return root >= 0 && SelectAll(root);
    }

    private bool SelectAll(int root)
    {
        int first = NextText(-1, root), last = LastText(root);
        if (first < 0) return false;
        _selRoot = root;
        _selMode = SelectMode.Character;
        (_selAnchorNode, _selAnchor, _selFocusNode, _selFocus) = (first, 0, last, _texts[last]!.Text.Length);
        SyncSelection();
        return true;
    }

    private EditResult SelectionKey(in PlatformEvent ev, ITextInputHost? host)
    {
        bool shift = (ev.Modifiers & KeyModifiers.Shift) != 0;
        bool ctrl = (ev.Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Meta)) != 0;
        if (ctrl && !shift && ev.Key == 'c')
        {
            if (!HasTextSelection) return EditResult.None;
            int length = GetSelectedText(ref _copyChars);
            host?.SetClipboard(_copyChars.AsSpan(0, length), GetSelectedHtml());
            return EditResult.Handled;
        }
        if (ctrl && !shift && ev.Key == 'a')
        {
            int root = _selRoot >= 0 ? _selRoot : _focused >= 0 && _nodes[_focused].Alive ? SelectableRoot(_focused) : -1;
            if (root < 0) return EditResult.None;
            return SelectAll(root) ? EditResult.Handled : EditResult.None;
        }
        if (!shift || _selRoot < 0 || (ev.Modifiers & KeyModifiers.Alt) != 0) return EditResult.None;
        int n = _selFocusNode, at = _selFocus;
        TextLayout layout = _texts[n]!;
        ReadOnlySpan<char> text = layout.Text;
        bool vertical = false;
        switch (ev.Key)
        {
            case Keys.Left:
            case Keys.Right:
            {
                bool forward = ev.Key == Keys.Right;
                if (layout.LineCount > 0 && layout.Lines[layout.LineOf(at)].Rtl) forward = !forward;
                if (forward)
                {
                    if (at < text.Length) at = ctrl ? TextEditor.WordEnd(text, at) : TextEditor.NextStop(text, at);
                    else if (NextText(n, _selRoot) is var next and >= 0) (n, at) = (next, 0);
                }
                else
                {
                    if (at > 0) at = ctrl ? TextEditor.WordStart(text, at) : TextEditor.PreviousStop(text, at);
                    else if (PreviousText(n, _selRoot) is var previous and >= 0) (n, at) = (previous, _texts[previous]!.Text.Length);
                }
                break;
            }
            case Keys.Home:
            case Keys.End:
                if (layout.LineCount > 0)
                {
                    TextLine line = layout.Lines[layout.LineOf(at)];
                    at = ev.Key == Keys.Home ? line.CharStart : line.CharEnd;
                }
                break;
            case Keys.Up:
            case Keys.Down:
            {
                bool up = ev.Key == Keys.Up;
                int line = layout.LineCount == 0 ? 0 : layout.LineOf(at);
                if (float.IsNaN(_selStickyX)) _selStickyX = ContentX(n, layout, at, line);
                int target = line + (up ? -1 : 1);
                if (target < 0 || target >= layout.LineCount)
                {
                    int other = up ? PreviousText(n, _selRoot) : NextText(n, _selRoot);
                    if (other < 0) at = up ? 0 : text.Length;
                    else
                    {
                        n = other;
                        layout = _texts[n]!;
                        target = up ? layout.LineCount - 1 : 0;
                    }
                }
                if (target >= 0 && target < layout.LineCount)
                {
                    float x = _selStickyX - ContentLeft(n) - layout.AlignOffset(target, ContentWidth(n));
                    at = NearestStop(layout, target, layout.HitTestLine(target, x), x);
                }
                vertical = true;
                break;
            }
            default:
                return EditResult.None;
        }
        if (!vertical) _selStickyX = float.NaN;
        _selFocusNode = n;
        _selFocus = at;
        SyncSelection();
        return EditResult.Handled;
    }

    private float ContentLeft(int n) => _nodes[n].Rect.X + _nodes[n].Layout.Padding.Left;
    private float ContentWidth(int n) => MathF.Max(0, _nodes[n].Rect.Width - _nodes[n].Layout.Padding.Horizontal);

    // A caret's x in window coordinates (as laid out), so Up and Down keep it across text nodes.
    private float ContentX(int n, TextLayout layout, int index, int line) =>
        layout.LineCount == 0 ? ContentLeft(n) : ContentLeft(n) + layout.AlignOffset(line, ContentWidth(n)) + layout.CaretX(index, line);
}
