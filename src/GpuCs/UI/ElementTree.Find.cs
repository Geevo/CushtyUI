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

    private void AddFindRoot(int node)
    {
        if (_findRootCount == _findRoots.Length)
        {
            Array.Resize(ref _findRoots, _findRootCount * 2);
        }

        _findRoots[_findRootCount++] = node;
    }

    // After each render: every rich editor whose matches, blocks or current match changed sends its highlights again.
    private void SyncFind()
    {
        if (_findRootCount == 0)
        {
            return;
        }

        _findPass++;
        int kept = 0;
        for (int i = 0; i < _findRootCount; i++)
        {
            int root = _findRoots[i];
            ref Node node = ref _nodes[root];
            if (!node.Alive || node.Part != ControlPart.RichText || node.FindPass == _findPass)
            {
                if (node.FindPass != _findPass)
                {
                    node.FindRoot = false;
                }

                continue;
            }

            node.FindPass = _findPass;
            _findRoots[kept++] = root;
            SyncFind(root);
        }

        _findRootCount = kept;
    }

    private void SyncFind(int root)
    {
        if (_controls[root] is not RichTextState rich || !RichCurrent(root))
        {
            return;
        }

        ref Node node = ref _nodes[root];
        int key = 0;
        if (rich.MatchCount > 0)
        {
            int shape = HashCode.Combine(
                rich.FindVersion, rich.ShapeVersion, rich.CurrentMatch, _richShapes[root], _richGeneration);
            key = shape | 1;
        }

        if (key == node.FindKey)
        {
            return;
        }

        node.FindKey = key;
        MapRich(root);
        for (int block = 0; block < _richMapCount; block++)
        {
            int paragraph = _richMap[block];
            if (paragraph >= 0 && MatchHashOf(paragraph) != _nodes[paragraph].MatchHash)
            {
                SendSelectRects(paragraph);
            }
        }

        RevealMatch(root, rich);
    }

    // Scrolls a new current match into view, with room around it, as find does in a browser: the find bar keeps the
    // focus, so the caret's own reveal doesn't run.
    private void RevealMatch(int root, RichTextState rich)
    {
        int match = rich.CurrentMatch;
        if (match < 0)
        {
            return;
        }

        int start = rich.MatchStart(match);
        long shown = ((long)rich.FindVersion << 32) | (uint)start;
        if (_nodes[root].FindShown == shown)
        {
            return;
        }

        _nodes[root].FindShown = shown;
        int block = rich.BlockOf(start);
        int paragraph = RichParagraph(root, block);
        if (paragraph < 0)
        {
            return;
        }

        ref Node para = ref _nodes[paragraph];
        TextLayout layout = _texts[paragraph]!;
        int at = RichToDisplay(rich, block, start);
        int line = layout.LineOf(at);
        float top = 0;
        float lineHeight = layout.LineHeight;
        if (line < layout.LineCount)
        {
            top = layout.Lines[line].Top;
            lineHeight = layout.Lines[line].Height;
        }

        System.Numerics.Vector4 textBox = para.SentTextBox;
        float x = para.SentRect.X + textBox.X + layout.CaretX(at, line) + layout.AlignOffset(line, textBox.Z);
        float y = para.SentRect.Y + textBox.Y + layout.PlaceOffsetY(textBox.W) + top;
        for (int scroller = root; scroller >= 0; scroller = _nodes[scroller].Parent)
        {
            if (_nodes[scroller].Layout.Scroll == ScrollMode.None)
            {
                continue;
            }

            RectF origin = _nodes[scroller].Rect;
            const float Room = 48;
            var around = new RectF(x - origin.X - Room, y - origin.Y - Room, 2 * Room, lineHeight + (2 * Room));
            Send(CompositorCommand.Reveal(scroller + 1, around, _now));
            return;
        }
    }

    /// <summary>
    /// The matches shown on rich block node <paramref name="blockNode"/>: its editor's state, the block's range
    /// [<paramref name="from"/>, <paramref name="to"/>), its first match, and a composition of <paramref name="pre"/>
    /// characters at <paramref name="caret"/>. False if it shows none.
    /// </summary>
    private bool MatchSource(
        int blockNode,
        out RichTextState rich,
        out int from,
        out int to,
        out int first,
        out int caret,
        out int pre)
    {
        rich = null!;
        from = to = first = caret = pre = 0;
        ref Node node = ref _nodes[blockNode];
        if (node.Part != ControlPart.RichBlock || node.ShowsPlaceholder)
        {
            return false;
        }

        int root = RichRootAbove(blockNode);
        if (root < 0 || _controls[root] is not RichTextState st || st.MatchCount == 0 || !RichCurrent(root))
        {
            return false;
        }

        int block = node.OptionIndex;
        if ((uint)block >= (uint)st.BlockCount)
        {
            return false;
        }

        rich = st;
        from = st.BlockStart(block);
        to = st.BlockEnd(block);
        first = st.FirstMatchFrom(from);
        if (first >= st.MatchCount || st.MatchStart(first) >= to)
        {
            return false;
        }

        caret = st.Caret;
        pre = st.BlockOf(st.Caret) == block ? st.Preedit.Length : 0;
        return true;
    }

    private int MatchHashOf(int blockNode)
    {
        if (!MatchSource(
            blockNode, out RichTextState rich, out int from, out int to, out int first, out int caret, out int pre))
        {
            return 0;
        }

        int hash = 17;
        int current = rich.CurrentMatch;
        for (int match = first; match < rich.MatchCount && rich.MatchStart(match) < to; match++)
        {
            int matchEnd = Math.Min(rich.MatchEnd(match), to);
            hash = unchecked((hash * 31) + SpellDisplay(rich.MatchStart(match), from, caret, pre, start: true));
            hash = unchecked((hash * 31) + SpellDisplay(matchEnd, from, caret, pre, start: false));
            if (match == current)
            {
                hash = unchecked((hash * 7) + 1);
            }
        }

        return hash | 1;
    }

    /// <summary>
    /// Node n's find highlights: each match's glyphs on each line, the current match twice. Counts them, or sends them.
    /// </summary>
    private int MatchRects(int blockNode, TextLayout layout, bool send)
    {
        if (!MatchSource(
            blockNode, out RichTextState rich, out int from, out int to, out int first, out int caret, out int pre))
        {
            if (send)
            {
                _nodes[blockNode].MatchHash = 0;
            }

            return 0;
        }

        ref Node node = ref _nodes[blockNode];
        int length = layout.Text.Length;
        int current = rich.CurrentMatch;
        System.Numerics.Vector4 box = node.SentTextBox;
        float dy = layout.PlaceOffsetY(box.W);
        ReadOnlySpan<TextLine> lines = layout.Lines;
        ReadOnlySpan<LayoutGlyph> glyphs = layout.Glyphs;
        int rects = 0;
        for (int match = first; match < rich.MatchCount && rich.MatchStart(match) < to; match++)
        {
            int shownStart = SpellDisplay(rich.MatchStart(match), from, caret, pre, start: true);
            int shownEnd = SpellDisplay(Math.Min(rich.MatchEnd(match), to), from, caret, pre, start: false);
            int matchStart = Math.Clamp(shownStart, 0, length);
            int matchEnd = Math.Clamp(shownEnd, matchStart, length);
            int times = match == current ? 2 : 1;
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                ref readonly TextLine line = ref lines[lineIndex];
                if (matchEnd <= line.CharStart || matchStart >= line.CharEnd)
                {
                    continue;
                }

                float align = layout.AlignOffset(lineIndex, box.Z);
                float top = box.Y + dy + line.Top;
                for (int i = line.Start; i < line.Start + line.Count;)
                {
                    if (!Selected(glyphs[i].Cluster, matchStart, matchEnd, in line))
                    {
                        i++;
                        continue;
                    }

                    float x0 = glyphs[i].X;
                    float x1 = x0 + glyphs[i].Advance;
                    int lineEnd = line.Start + line.Count;
                    for (i++; i < lineEnd && Selected(glyphs[i].Cluster, matchStart, matchEnd, in line); i++)
                    {
                        x0 = MathF.Min(x0, glyphs[i].X);
                        x1 = MathF.Max(x1, glyphs[i].X + glyphs[i].Advance);
                    }

                    for (int copy = 0; copy < times; copy++)
                    {
                        if (send)
                        {
                            Send(CompositorCommand.Rect(
                                blockNode + 1,
                                CommandKind.MatchRect,
                                box.X + align + x0,
                                top,
                                x1 - x0,
                                line.Height,
                                _now));
                        }

                        rects++;
                    }
                }
            }
        }

        if (send)
        {
            node.MatchHash = MatchHashOf(blockNode);
        }

        return rects;
    }
}
