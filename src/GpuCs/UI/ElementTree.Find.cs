using GpuCs.Compositing;
using GpuCs.Text;

namespace GpuCs.UI;

// Find in a rich editor: each match is a MatchRect behind the text on its block's own visual, beside the selection's
// rects; the one the selection is on is sent twice, so it shows stronger. They show whether the editor has the focus
// or not, so a find bar can keep it. Sent again only when the matches, the blocks or the current match change.
public sealed partial class ElementTree<TMsg>
{
    private int[] _findRoots = new int[4];
    private int _findRootCount;
    private int _findPass;

    private void AddFindRoot(int n)
    {
        if (_findRootCount == _findRoots.Length) Array.Resize(ref _findRoots, _findRootCount * 2);
        _findRoots[_findRootCount++] = n;
    }

    // After each render: every rich editor whose matches, blocks or current match changed sends its highlights again.
    private void SyncFind()
    {
        if (_findRootCount == 0) return;
        _findPass++;
        int w = 0;
        for (int i = 0; i < _findRootCount; i++)
        {
            int n = _findRoots[i];
            ref Node node = ref _nodes[n];
            if (!node.Alive || node.Part != ControlPart.RichText || node.FindPass == _findPass)
            {
                if (node.FindPass != _findPass) node.FindRoot = false;
                continue;
            }
            node.FindPass = _findPass;
            _findRoots[w++] = n;
            SyncFind(n);
        }
        _findRootCount = w;
    }

    private void SyncFind(int root)
    {
        if (_controls[root] is not RichTextState s || !RichCurrent(root)) return;
        ref Node node = ref _nodes[root];
        int key = s.MatchCount == 0 ? 0 : HashCode.Combine(s.FindVersion, s.ShapeVersion, s.CurrentMatch, _richShapes[root], _richGeneration) | 1;
        if (key == node.FindKey) return;
        node.FindKey = key;
        MapRich(root);
        for (int b = 0; b < _richMapCount; b++)
        {
            int p = _richMap[b];
            if (p >= 0 && MatchHashOf(p) != _nodes[p].MatchHash) SendSelectRects(p);
        }
        RevealMatch(root, s);
    }

    // Scrolls a new current match into view, with room around it, as find does in a browser: the find bar keeps the
    // focus, so the caret's own reveal doesn't run.
    private void RevealMatch(int root, RichTextState s)
    {
        int k = s.CurrentMatch;
        if (k < 0) return;
        int start = s.MatchStart(k);
        long shown = (long)s.FindVersion << 32 | (uint)start;
        if (_nodes[root].FindShown == shown) return;
        _nodes[root].FindShown = shown;
        int b = s.BlockOf(start), p = RichParagraph(root, b);
        if (p < 0) return;
        ref Node para = ref _nodes[p];
        TextLayout layout = _texts[p]!;
        int at = RichToDisplay(s, b, start);
        int line = layout.LineOf(at);
        float top = 0, lh = layout.LineHeight;
        if (line < layout.LineCount) { top = layout.Lines[line].Top; lh = layout.Lines[line].Height; }
        float x = para.SentRect.X + para.SentTextBox.X + layout.CaretX(at, line) + layout.AlignOffset(line, para.SentTextBox.Z);
        float y = para.SentRect.Y + para.SentTextBox.Y + layout.PlaceOffsetY(para.SentTextBox.W) + top;
        for (int sc = root; sc >= 0; sc = _nodes[sc].Parent)
        {
            if (_nodes[sc].Layout.Scroll == ScrollMode.None) continue;
            RectF origin = _nodes[sc].Rect;
            const float Room = 48;
            Send(CompositorCommand.Reveal(sc + 1, new RectF(x - origin.X - Room, y - origin.Y - Room, 2 * Room, lh + 2 * Room), _now));
            return;
        }
    }

    /// <summary>
    /// The matches shown on rich block node <paramref name="n"/>: its editor's state, the block's range
    /// [<paramref name="from"/>, <paramref name="to"/>), its first match, and a composition of <paramref name="pre"/>
    /// characters at <paramref name="caret"/>. False if it shows none.
    /// </summary>
    private bool MatchSource(int n, out RichTextState s, out int from, out int to, out int first, out int caret, out int pre)
    {
        s = null!;
        from = to = first = caret = pre = 0;
        ref Node node = ref _nodes[n];
        if (node.Part != ControlPart.RichBlock || node.ShowsPlaceholder) return false;
        int root = RichRootAbove(n);
        if (root < 0 || _controls[root] is not RichTextState st || st.MatchCount == 0 || !RichCurrent(root)) return false;
        int b = node.OptionIndex;
        if ((uint)b >= (uint)st.BlockCount) return false;
        s = st;
        from = st.BlockStart(b);
        to = st.BlockEnd(b);
        first = st.FirstMatchFrom(from);
        if (first >= st.MatchCount || st.MatchStart(first) >= to) return false;
        caret = st.Caret;
        pre = st.BlockOf(st.Caret) == b ? st.Preedit.Length : 0;
        return true;
    }

    private int MatchHashOf(int n)
    {
        if (!MatchSource(n, out RichTextState s, out int from, out int to, out int first, out int caret, out int pre)) return 0;
        int h = 17, current = s.CurrentMatch;
        for (int k = first; k < s.MatchCount && s.MatchStart(k) < to; k++)
        {
            h = unchecked(h * 31 + SpellDisplay(s.MatchStart(k), from, caret, pre, start: true));
            h = unchecked(h * 31 + SpellDisplay(Math.Min(s.MatchEnd(k), to), from, caret, pre, start: false));
            if (k == current) h = unchecked(h * 7 + 1);
        }
        return h | 1;
    }

    /// <summary>Node n's find highlights: each match's glyphs on each line, the current match twice. Counts them, or sends them.</summary>
    private int MatchRects(int n, TextLayout layout, bool send)
    {
        if (!MatchSource(n, out RichTextState s, out int from, out int to, out int first, out int caret, out int pre))
        {
            if (send) _nodes[n].MatchHash = 0;
            return 0;
        }
        ref Node node = ref _nodes[n];
        int length = layout.Text.Length, current = s.CurrentMatch;
        System.Numerics.Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        ReadOnlySpan<LayoutGlyph> glyphs = layout.Glyphs;
        int rects = 0;
        for (int k = first; k < s.MatchCount && s.MatchStart(k) < to; k++)
        {
            int a = Math.Clamp(SpellDisplay(s.MatchStart(k), from, caret, pre, start: true), 0, length);
            int b = Math.Clamp(SpellDisplay(Math.Min(s.MatchEnd(k), to), from, caret, pre, start: false), a, length);
            int times = k == current ? 2 : 1;
            for (int l = 0; l < lines.Length; l++)
            {
                ref readonly TextLine line = ref lines[l];
                if (b <= line.CharStart || a >= line.CharEnd) continue;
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
                    for (int t = 0; t < times; t++)
                    {
                        if (send) Send(CompositorCommand.Rect(n + 1, CommandKind.MatchRect, box.X + align + x0, top, x1 - x0, line.Height, _now));
                        rects++;
                    }
                }
            }
        }
        if (send) node.MatchHash = MatchHashOf(n);
        return rects;
    }
}
